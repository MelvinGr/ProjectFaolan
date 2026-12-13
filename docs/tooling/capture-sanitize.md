# Sanitizing a capture for the data repo

Every capture in the data repo is sanitized, so that the repo can be shared with contributors. A new capture goes
through `tools/capture/sanitize_capture.py` before it is committed there, and a contributor's capture is checked the
same way before it is accepted:

```zsh
python3 tools/capture/sanitize_capture.py <raw>.pcapng <data-repo>/Captures/<name>.pcapng \
  --funcom-net 37.18.192.0/23 --redact <account> --redact <machine-name> --summary <name>.summary.json
tools/capture/tshark_dump.sh <data-repo>/Captures/<name>.pcapng
```

## What it changes

- **Only Funcom traffic is kept**, on any port: the game, chat and CS connections, the patch CDN, the bug server, the
  item shop, the launcher notes, and the DNS lookups of their names. A connection counts as Funcom's when the Faolan
  dissector claims it, when its server is in a `--funcom-net` block (37.18.192.0/23 holds every game host in the
  corpus, including connections the dissector does not follow), or when a captured DNS answer, TLS SNI or HTTP `Host`
  names an `ageofconan.com` / `funcom.com` host. Everything else (LAN chatter, a local CDN mirror, browsers, other
  apps) is dropped, but its frame stays as a placeholder: an Ethernet header with zeroed addresses and the IEEE
  local-experimental EtherType `0x88B5`, nothing after it, at the original timestamp, and in a pcapng a packet comment
  naming the tool. The dissector claims a connection by port, so an inbound connection to the capturing machine on a
  Conan port (an internet scanner probing a local server's 7003) dumps as chat; a dissected connection whose server
  side is the capturing machine (a client address of a `--funcom-net` connection, or any private address) is not
  Funcom traffic and is dropped like the rest. Every frame keeps its number, so a frame cited from the raw capture is
  the same frame in the sanitized one, and Wireshark shows the placeholders as empty `0x88b5` frames
  (`eth.type != 0x88b5` hides them). A TCP keep-alive probe (one junk byte just below what was already sent) is not
  part of its connection's stream and is left as captured.
- **The login secrets are blanked**: `InitiateAuthentication`'s account name becomes `x`s and `AnswerChallenge`'s
  encrypted answer becomes `0`s, and the Conan frame CRC is recomputed.
- **Other players' chat text is blanked** to `x`s: a `CharacterChat`, `ChannelChat` or `Whisper` whose sender a
  `ChatSenderInfo` announces and that is not a character the capture logs in. The capture's own lines (the `/say`
  annotations) and NPC lines are kept, so `NpcChatterModule` and the timelines still read them. An own line that
  names a `--redact` term (a handle, an invite link) is blanked whole instead: the c2s `ChatVicinity` on the game
  connection, with its frame CRC recomputed, and the chat server's echo of it.
- **An own line can be blanked by its text.** `--blank-line "<the exact line>"` (repeatable, or
  `--blank-lines-file` with one line per row) blanks that line whole with `*`s wherever the capture carries it: the
  c2s `ChatVicinity`, the c2s `Whisper` and `ChannelChat` on the chat connection, and the chat server's echo. It is
  for what the contributor said about themselves in a capture they share. A line given but never found as one of the
  capture's own lines fails the run, so a typo cannot pass silently.
- **Every `--redact` term and every blanked account name is blanked everywhere else**, in either case, as ASCII or
  UTF-16, and inside base64 CDATA blocks: the bug server's uploads attach the client log (which names the account)
  and `dxdiag` (which names the machine). A term inside a game or chat connection outside the fields above is an
  error, never a blind overwrite, because those frames are dissected.
- **A character spelled like an account.** Matching ignores case, so an account `wolfsbane` also stops a capture
  whose character is `Wolfsbane`: the character name is in every spawn, team and chat record. `--exact-case` matches
  each term and account name only as written. Where the player types the character in the account's spelling (a team
  invite to `wolfsbane`), `--keep-name wolfsbane` keeps that name in the game and chat connections; the login and every
  other connection are still blanked.

- **The account's character ids are replaced by stand-ins.** Every character the capture logs in, and every one on
  the login character list, gets a stand-in id wherever the id appears on a game or chat connection: as a big-endian
  u32 (entity handles, chat senders, roster entries) and as a protobuf varint (the RPC header's sender and receiver
  instance). Each Conan frame that changes has its CRC recomputed. The stand-in is derived from the real id with a
  private key (`--id-key`, default `~/.faolan/capture-id.key`, or `FAOLAN_CAPTURE_ID_KEY`; created on first use), so
  one character reads as the same stand-in in every capture sanitized with that key, and the corpus can still follow a
  character from capture to capture by its id, while the capture alone does not give the real id back. Keep the key
  private: with it, a stand-in can be traced back by trying every id. A stand-in has the same varint length as the id
  it replaces (`0x0Fxxxxxx` for an id below 2^28, `0x7Fxxxxxx` above), so no length field moves, and it never
  collides with a value already in the capture. `--keep-character-ids` turns this off. Other players' ids stay, like
  their names.
- **The server's compressed stream is rebuilt** when it carries a character id, which it always does: the zlib stream
  after the transition header is inflated, the ids are replaced, and it is deflated again with a sync flush at every
  original TCP segment edge, so each segment still completes exactly the messages it completed before. The segments'
  payloads grow or shrink with the new stream: their sequence numbers, the other direction's acknowledgements and
  SACK edges, the IP lengths and the checksums follow. A stream whose zlib data is corrupt is rebuilt up to the
  failing byte and zeroed from there on, keeping its length: nothing past that byte inflates in any reader, and
  nothing of the original is left to recover by hand.

Every blank keeps its length, so outside a rebuilt compressed stream no length field, offset or TCP sequence number
moves. Character names stay: they are in every spawn, roster and chat sender, and the code reads them.

## How a run proves itself

The tool re-dumps its output and compares it with a dump of the input. Every Conan and chat packet must be present, in
order, in the same frame and identical except for its stream number and the fields blanked above. No term may remain in
the output's bytes, in any decompressed HTTP body, or in any packet body of the inflated GameServer stream (a
`--keep-name` excepted there), and no `--blank-line` may remain in the bytes or in any packet body. With the character
ids replaced, each packet must match its input with the same stand-ins applied, and no packet body or RPC instance may
still carry a replaced id. Any difference fails the run and deletes the output.

A capture already in the data repo can be run through the tool again to replace its character ids: its blanked
account names (`x`s) are recognised and not taken for terms.

## Capture file names

A capture's file name carries no account name, nor a character name that resembles one. The maintainer's characters
are named by the pseudonyms the fixtures use (`NecroL80`, `DemoL80`, `AssassinL23`, see `Faolan.Tests/AGENTS.md`),
and an account appears as `faolan`. Other characters' names, mostly throwaway test characters, stay: they are how the
code and docs cite those captures.
