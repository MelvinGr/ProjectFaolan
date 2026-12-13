# 00 — Transport

How bytes become packets. Everything above this layer (RPC, IIR, message bodies) assumes a framed, decompressed
packet; this page is how you get one.

Every fact is tagged. See [`methodology.md`](methodology.md#1-the-verification-ladder) for what the tags mean.

---

## Framing

One TCP connection carries a stream of length-prefixed packets. The frame is:

```
[u32 BE length][payload]        length = byte count of payload (it does NOT count itself)
```

The reader (`ConanMessageFramer.PushBytes`) is a pure incremental parser: it accumulates the 4-byte header, then
the payload, and yields whole packets. It must be, because TCP splits and coalesces arbitrarily — a packet, a
compression marker, and the next packet routinely arrive in one `recv`.
[V3: NetworkHardeningTests.Framer_CompressionMarkerCoalescedWithPacket_KeepsThePacket]

A hostile or corrupt length prefix is rejected rather than used to size an allocation.
[V3: NetworkHardeningTests.ReadArrayUInt32Length_HostileLengthPrefix_ThrowsInsteadOfAllocating]

## Packet layout

Inside the frame, every Conan service packet has the same head:

```
[u32 BE length][u32 crc32][u32 BE hdrlen][RpcHeader][body]
```

- `length` is written as `Length - 4` and `crc32` is computed over the whole stream, both back-patched once the
  body is complete (`PacketStream.WriteLengthHash`). This is why builders write two zero words first.
- `hdrlen` counts the `RpcHeader` bytes only, not the body.
- `RpcHeader` is decoded in [`02-rpc.md`](02-rpc.md).

The ChatServer (chat) service is the exception: its packets carry a raw u16 opcode and **no RpcHeader**.
[V1: tools/ghidra/DumpRpcTables.java]

## Control frames and compression

At a packet boundary either side may emit a 9-byte control frame, which is just an ordinary
`[u32 length BE][u32 crc32 BE][body]` packet:

```
[80 00 00 05][crc32][flag]
```

The length `0x80000005` has the **high bit** (`0x80000000`) set to mark a control frame; its low bits (`5`) are the
byte count that follows the length field — 4 (crc32) + 1 (body) — exactly as in normal framing. The flag says what
the frame is:

| Flag | Meaning | Sent by |
| --- | --- | --- |
| `00` | everything after it in that direction is one zlib deflate stream | the GameServer, once, as its first bytes |
| `01` | heartbeat request | the server every 66 s on each long-lived Conan connection; the client every 60 s on its own |
| `02` | heartbeat reply | the client only, at once, to each server `01` |

[V2: Barbarian-login.tshark.json]

**Heartbeat.** Across 19,481 control frames in 128 retail captures, the server sends `01` every 66.0 s (median)
on every Conan connection, on a fixed timer that runs whether or not the connection is busy, and the client answers
each with `02` within a millisecond. On the GameServer the server's `01` travels inside the zlib stream, so only the
client's `02` shows in the raw bytes. The client also sends its own `01` every 60.0 s (game and CS tiers), and the
server never answers it: no server-to-client `02` appears anywhere in the corpus, coalesced or alone.
[V2: NecroL80_mage-necromancer_login_longload.pcapng]

No retail server closed a connection for being quiet. The longest client silences that connections survived were
about 1,200 s on chat, and 940 s with no game messages on the GameServer (a long loading screen, during which only
heartbeat replies went out). So the heartbeat keeps the connection visibly alive, but no server-side idle timeout
can be read off the corpus. The one idle timer known is the client's own on chat: it drops the chat connection after
300 s with no bytes from the server.

`Server:HeartbeatSeconds` (default `0`, off; retail's value is `66`) has every Conan connection here send the `01`
frame on that fixed period (`NetworkClient.HeartbeatInterval`). Inbound control frames of every flag are skipped:
the client's `02` answers ours and needs nothing, and retail never answers the client's `01`.
[V3: NetworkClientHeartbeatTests.Heartbeat_SendsTheRetailRequestFrameOnItsPeriod]

Once the GameServer's zlib stream is open, the **inflated** bytes carry further control frames between packets, with
flag `01` or `02` (never `00`): they neither end nor restart the zlib stream, so a reader steps over them and keeps
framing.
[V2: Hoxxling_mage-heraldofxotli_login_gameplay.tshark.json frame 103]
They can share a TCP segment with the next packet.
[V2: NecroL80_mage-necromancer_login_conans-castle-enter.pcapng frame 123]
A 9-byte frame can also straddle two segments' inflated output, so the reader carries the skip across pushes.

Two consequences for any reader:

1. **Inbound is never compressed.** The client emits a standalone marker with no compressed
   payload behind it, so the framer *skips the marker and keeps parsing*. The marker can straddle a `recv`
   boundary, so the skip count is carried across pushes.
   [V3: NetworkHardeningTests.Framer_CompressionMarkerSplitAcrossPushes_IsSkipped]

   A reader that treats the marker as "decompress from here" and drops the rest of the receive buffer silently
   eats every packet TCP coalesced behind it (the symptom is the post-ready `0x205f` grant-arm packet
   intermittently arriving with an empty spellbar).

2. **Inflating attacker-controlled input is bounded.** A deflate stream that expands without limit is dropped
   rather than inflated. [V3: NetworkHardeningTests.Framer_DecompressionBomb_IsDroppedNotInflatedToOom]

### Sending a compressed stream

Retail's GameServer sends the marker (flag `0`) as the **first** server-to-client bytes of the connection, and
the zlib header `78 01` (fastest level) right behind it; the login, PlayerAgent, CS and chat tiers send raw. Retail
does not flush per packet: a world-entry burst goes out as back-to-back full TCP segments, so the client inflates
the direction as one stream and frames the inflated bytes, and a packet split across segments is fine there.

With `Server:CompressGameStream` on (default off) this server does the same on the GameServer only
(`NetworkClient.CompressOutbound`): the marker, then every queued frame deflated into one stream at the fastest
level, flushed whenever the send queue runs empty. A burst therefore leaves as full segments behind one flush,
and a lone frame is flushed at once. The stream is never finished.
[V3: NetworkClientCompressionTests.CompressedStream_OpensWithTheRetailMarkerAndZlibHeader_AndInflatesToTheFramesInOrder]

The four bytes between the tag and the flag are the standard **CRC32 header field** — `crc32(body)`, in the exact
position every packet carries its crc — not a compression or heartbeat parameter. Confirmed across 1310 control frames in the
raw pcaps (`crc32(0x00)=0xd202ef8d`, `crc32(0x01)=0xa505df1b`, `crc32(0x02)=0x3c0c8ea1`, all matching).
[V1: Faolan.Tests/ListFrameTests.cs]

## Inbound gates

Every client-to-server Conan frame passes three gates after `Rpc.Parse` and before the listener sees it, in gonan's
order: checksum, then body length, then rate (`RpcNetworkClient.DispatchFrame`). A frame that fails one is dropped
unanswered. The rate gate comes last, so a corrupt or malformed frame never spends a real client's tokens.

- **Checksum** (`InboundFrameChecks`). The crc32 field must match the frame (`Rpc.IsCrcValid`). Across the corpus,
  every client-to-server frame matches except two: the first two UniverseAgent frames of one login, whose crc32
  matches no checksum of any part of the frame. Retail answered both, so the UniverseAgent is not checked.
  [V2: 1.pcap frame 1] [V3: InboundFrameGateTests.Crc_IsCheckedEverywhereButTheUniverseAgent]
- **Body length** (`InboundBodyLengths`). A method whose parameters are all fixed-width takes exactly the sum of their
  widths (`ID32` and `uint64` 8, `int`/`uint32`/`float`/`ID32::InstanceType` 4, `bool` 1), read from the client's own
  signatures. Every one of the 77 such methods the corpus captures has that exact length on every frame. Methods with
  a string, stream or container, and the PassBlob IIR carrier, have no bound here.
  [V1: docs/re/aoc-client-rpc-methods.json] [V3: InboundFrameGateTests.ExactLengths_AreTheClientSignatureWidths]
- **Rate** (`InboundRateLimiter`, `Server:InboundRateLimits`, off by default). Each connection has one token bucket
  per class; a frame over its class's limit is dropped, and five drops in a row disconnect the client. Any admitted
  frame resets that count. Unclassified frames always pass.

  | Class | Frames | Rate | Burst |
  |---|---|---|---|
  | Movement | `CharDCMoveIIR`, `SetPosIIR` | 60/s | 120 |
  | Combat | `LookAtIIR`, `BehaviorControlCenterIIR`, `CharacterActionIIR` | 30/s | 120 |
  | Chat | `GameAgent.ChatVicinity` | 5/s | 10 |
  | Economy | vendor buy/sell, looting, player trade, guild-bank money, `MoveInventoryItemIIR`, `DeleteItemIIR`, mail and tradepost changes | 10/s | 20 |

  Replaying every client-to-server frame of the corpus through these buckets, per connection, drops none. Retail's
  busiest second holds 81 movement frames and 76 `LookAtIIR`s, so combat needs a burst of at least 90; at half these
  rates the movement bucket would drop retail frames. Some unclassified methods run far faster than any bucket:
  `RequestAggroStatus` peaks at about 2,000 a second and `UpdateQuestMarkerNPC` at 350, as a crowd comes into view.
  [V3: InboundFrameGateTests.Bucket_SpendsTheBurst_RefillsAtItsRate_AndDisconnectsAfterFiveDropsInARow]
  [V3: InboundFrameGateTests.ReceivePath_DispatchesOnlyFramesThatPassTheGates]

## Reading captures

`tools/capture/tshark_dump.sh` produces the canonical `*.tshark.json`: TCP-reassembled, one record per packet,
**including the compressed download packets** (the Wireshark plugin follows the deflate stream). Without
reassembly roughly two thirds of the GameServer download traffic is missing — do not dissect raw.

On lossy captures pass `-o tcp.analyze_sequence_numbers:FALSE` (the script does).

## See also

- [`01-crypto.md`](01-crypto.md) — the login block is encrypted *inside* this framing, not around it.
- [`02-rpc.md`](02-rpc.md) — the `RpcHeader` this page skips over.
- [`gaps.md`](gaps.md) — what we don't know here.
