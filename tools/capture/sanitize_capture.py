#!/usr/bin/env python3
"""Sanitize a retail capture for sharing, and prove the game traffic survives it.

    sanitize_capture.py <in.pcapng|in.pcap> <out> [--redact TERM ...] [--funcom-net CIDR ...] [--summary out.json]

What it does, in this order:

1. **Keeps only Funcom traffic.** A packet is kept when it belongs to a connection with a Funcom host, on any port
   (game, chat, patch CDN, bug server, shop): a host the Faolan dissector claims a frame for, a host in a
   ``--funcom-net`` block (the game servers, whether or not the dissector follows their connection), a host a captured
   DNS answer names for an ``ageofconan.com`` / ``funcom.com`` name, or a host a TLS SNI or HTTP Host header names so.
   DNS lookups of those names are kept frame by frame. A dissected connection whose server side is the capturing
   machine itself (an internet scanner probing a local server's Conan port) is not Funcom traffic. Everything else
   (LAN chatter, browsers, other apps) is dropped: its frame stays as a placeholder (an Ethernet header of the IEEE local-experimental EtherType 0x88B5 with zeroed
   addresses and nothing after it, at the original timestamp, and in a pcapng a packet comment saying so), so every
   frame keeps its number and a frame cited before sanitizing is the same frame after.
2. **Blanks the login secrets.** ``InitiateAuthentication``'s account name becomes ``x`` and ``AnswerChallenge``'s
   encrypted answer becomes ``0`` (both keep their length), and the frame CRC is recomputed so the frame still parses.
3. **Blanks other players' chat.** The text of a ``CharacterChat``, ``ChannelChat`` or ``Whisper`` whose sender is
   another player (one a ``ChatSenderInfo`` announces, and not a character this capture logs in) becomes ``x``. The
   capture's own lines (the ``/say`` annotations) and NPC lines are kept, except an own line that names a redact term
   (a handle, an invite link): that one is blanked whole, in the c2s ``ChatVicinity`` (its frame CRC recomputed) and in
   the chat server's echo.
4. **Blanks every ``--redact`` term and every account name step 2 found, everywhere else.** In plain bytes (ASCII,
   either case, and UTF-16) and inside base64 CDATA blocks (the bug server's uploads attach the client log, which
   names the account, and ``dxdiag``, which names the machine), on every kept non-game connection. A term inside a
   game or chat connection outside the fields above is an error: those frames are dissected, and a blind overwrite
   there would hide an unknown field.
5. **Verifies.** Re-dumps the output with ``tshark_dump.sh`` and compares it with a dump of the input: every Conan
   and chat packet must be present, in order, in the same frame, identical except for its stream number and the fields
   blanked above. The output must contain no term in any form, HTTP bodies decompressed included. Any difference
   fails the run and the output is deleted.

Every blank keeps its length, so no length field, offset or TCP sequence number moves. TCP checksums are recomputed
on patched segments whose checksum was valid in the capture (outbound segments carry offloaded, invalid ones; they
are left as they were).

Needs tshark with the Faolan plugin installed (see Faolan.Wireshark/README.md).
"""

import argparse
import base64
import bisect
import ipaddress
import json
import os
import re
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

DUMP_SCRIPT = Path(__file__).resolve().parent / "tshark_dump.sh"
FUNCOM_NAME = re.compile(r"(^|\.)(ageofconan|funcom)\.com\.?$", re.IGNORECASE)
TSHARK_PREFS = ["-o", "tcp.analyze_sequence_numbers:FALSE"]

# Chat opcodes (ChatServerInterfaceOpcodes) whose body carries a sender and a free-text string.
CHARACTER_CHAT = 0x0022
CHANNEL_CHAT = 0x0041
WHISPER = 0x001E
CHAT_SENDER_INFO = 0x0014
# ChatVicinity (c2s, the /say line): [u32 dimension][u32 character][u32][u32][u16 length][text].
CHAT_VICINITY_TEXT = 16


class SanitizeError(Exception):
    pass


# The packet comment a dropped frame's placeholder carries in a pcapng.
PlaceholderComment = b"sanitize_capture.py: not Funcom traffic, removed"
# A dropped frame's bytes: an Ethernet header with zeroed addresses and the IEEE 802 local-experimental EtherType
# 0x88B5, and no payload. Wireshark shows it as an empty frame of that type rather than a malformed one.
PlaceholderFrame = bytes(12) + b"\x88\xb5"
EthernetLinkType = 1


# --- capture files -------------------------------------------------------------------------------------------------

class Packet:
    """One packet record: its bytes live in ``block`` at ``data_off`` for ``caplen`` bytes."""

    def __init__(self, block, data_off, caplen, endian, link_type):
        self.block = block
        self.data_off = data_off
        self.caplen = caplen
        self.endian = endian
        self.link_type = link_type

    def placeholder(self):
        """The record a dropped packet leaves behind: same timestamp (and pcapng interface), placeholder bytes."""
        if self.link_type != EthernetLinkType:
            raise SanitizeError(f"a dropped frame on link type {self.link_type}: only Ethernet has a placeholder")
        size = len(PlaceholderFrame)
        if self.data_off == 16:  # classic pcap record header: ts_sec, ts_usec, incl_len, orig_len
            return bytes(self.block[:8]) + struct.pack(self.endian + "II", size, size) + PlaceholderFrame
        data = PlaceholderFrame + b"\0" * (-size % 4)
        comment = PlaceholderComment + b"\0" * (-len(PlaceholderComment) % 4)
        options = struct.pack(self.endian + "HH", 1, len(PlaceholderComment)) + comment + b"\0\0\0\0"
        length = 28 + len(data) + len(options) + 4
        return (struct.pack(self.endian + "II", 6, length) + bytes(self.block[8:20])
                + struct.pack(self.endian + "II", size, size) + data + options + struct.pack(self.endian + "I", length))

    def data(self):
        return bytes(self.block[self.data_off:self.data_off + self.caplen])

    def write(self, offset, payload):
        start = self.data_off + offset
        self.block[start:start + len(payload)] = payload


def read_capture(path):
    """Returns (kind, header_blocks_and_packets, packets). Items are bytearrays or Packets, in file order."""
    raw = Path(path).read_bytes()
    magic = raw[:4]
    if magic == b"\x0a\x0d\x0d\x0a":
        return "pcapng", *read_pcapng(raw)
    if magic in (b"\xd4\xc3\xb2\xa1", b"\x4d\x3c\xb2\xa1", b"\xa1\xb2\xc3\xd4", b"\xa1\xb2\x3c\x4d"):
        return "pcap", *read_pcap(raw)
    raise SanitizeError(f"{path}: not a pcap or pcapng file")


def read_pcapng(raw):
    items, packets, off, endian, link_types = [], [], 0, "<", []
    while off < len(raw):
        if raw[off:off + 4] == b"\x0a\x0d\x0d\x0a":
            endian = "<" if raw[off + 8:off + 12] == b"\x4d\x3c\x2b\x1a" else ">"
            link_types = []  # interface ids are per section
        block_type, length = struct.unpack_from(endian + "II", raw, off)
        block = bytearray(raw[off:off + length])
        if block_type == 1:  # Interface Description Block
            link_types.append(struct.unpack_from(endian + "H", block, 8)[0])
        if block_type == 6:  # Enhanced Packet Block
            interface, = struct.unpack_from(endian + "I", block, 8)
            caplen = struct.unpack_from(endian + "I", block, 20)[0]
            packet = Packet(block, 28, caplen, endian, link_types[interface])
            items.append(packet)
            packets.append(packet)
        elif block_type in (2, 3):  # obsolete Packet Block / Simple Packet Block: never written by dumpcap
            raise SanitizeError(f"pcapng block type {block_type} is not supported")
        else:
            items.append(block)
        off += length
    return items, packets


def read_pcap(raw):
    endian = "<" if raw[:4] in (b"\xd4\xc3\xb2\xa1", b"\x4d\x3c\xb2\xa1") else ">"
    items, packets, off = [bytearray(raw[:24])], [], 24
    link_type = struct.unpack_from(endian + "I", raw, 20)[0] & 0x0FFFFFFF  # the upper bits are FCS/reserved flags
    while off < len(raw):
        caplen = struct.unpack_from(endian + "I", raw, off + 8)[0]
        block = bytearray(raw[off:off + 16 + caplen])
        packet = Packet(block, 16, caplen, endian, link_type)
        items.append(packet)
        packets.append(packet)
        off += 16 + caplen
    return items, packets


def write_capture(path, items, keep):
    with open(path, "wb") as out:
        for item in items:
            if isinstance(item, Packet):
                out.write(item.block if id(item) in keep else item.placeholder())
            else:
                out.write(item)


# --- IPv4 / TCP ----------------------------------------------------------------------------------------------------

class Segment:
    """A TCP segment's place in its packet and in its connection's byte stream."""

    def __init__(self, index, packet, ip_off, tcp_off, payload_off, payload_len, seq):
        self.index = index  # 0-based position in the input file
        self.packet = packet
        self.ip_off = ip_off
        self.tcp_off = tcp_off
        self.payload_off = payload_off
        self.payload_len = payload_len
        self.seq = seq
        self.rel = None  # offset of the first payload byte in the direction's stream
        self.keep_alive = False  # a TCP keep-alive probe: one junk byte, not part of the stream


def parse_tcp(index, packet):
    """Returns (src, dst, sport, dport, Segment) for a TCP packet over IPv4 or IPv6, else None."""
    data = packet.data()
    off = 12
    ethertype = struct.unpack_from(">H", data, off)[0]
    while ethertype == 0x8100:
        off += 4
        ethertype = struct.unpack_from(">H", data, off)[0]
    ip_off = off + 2
    if ethertype == 0x0800 and len(data) >= ip_off + 20 and data[ip_off + 9] == 6:
        tcp_off = ip_off + (data[ip_off] & 0x0F) * 4
        end = ip_off + struct.unpack_from(">H", data, ip_off + 2)[0]
        if end < tcp_off + 20:
            end = len(data)  # total length 0: a segmentation-offloaded send, captured before the NIC split it
        src = ipaddress.ip_address(data[ip_off + 12:ip_off + 16])
        dst = ipaddress.ip_address(data[ip_off + 16:ip_off + 20])
    elif ethertype == 0x86DD and len(data) >= ip_off + 40 and data[ip_off + 6] == 6:
        tcp_off = ip_off + 40
        end = tcp_off + struct.unpack_from(">H", data, ip_off + 4)[0]
        src = ipaddress.ip_address(data[ip_off + 8:ip_off + 24])
        dst = ipaddress.ip_address(data[ip_off + 24:ip_off + 40])
    else:
        return None
    sport, dport, seq = struct.unpack_from(">HHI", data, tcp_off)
    payload_off = tcp_off + (data[tcp_off + 12] >> 4) * 4
    end = min(end, len(data))
    seg = Segment(index, packet, ip_off, tcp_off, payload_off, max(0, end - payload_off), seq)
    seg.tcp_len = end - tcp_off
    seg.pseudo = (data[ip_off + 12:ip_off + 20] if src.version == 4 else data[ip_off + 8:ip_off + 40]) + \
        (struct.pack(">BBH", 0, 6, seg.tcp_len) if src.version == 4 else struct.pack(">IxxxB", seg.tcp_len, 6))
    return str(src), str(dst), sport, dport, seg


def tcp_checksum(data, seg):
    tcp_off, tcp_len, pseudo = seg.tcp_off, seg.tcp_len, seg.pseudo
    segment = bytearray(data[tcp_off:tcp_off + tcp_len])
    segment[16:18] = b"\x00\x00"
    blob = pseudo + segment + (b"\x00" if tcp_len % 2 else b"")
    acc = sum(struct.unpack(f">{len(blob) // 2}H", blob))
    while acc >> 16:
        acc = (acc & 0xFFFF) + (acc >> 16)
    return (~acc) & 0xFFFF


class Direction:
    """One direction of one TCP connection, rebuilt into a byte stream so a field can be patched across segments and
    retransmissions alike."""

    def __init__(self, key):
        self.key = key
        self.segments = []
        self.buffer = bytearray()
        self.patched = {}  # stream offset -> new byte

    def build(self):
        with_data = [s for s in self.segments if s.payload_len]
        if not with_data:
            return
        # Offsets relative to the first segment seen, signed across the 32-bit wrap: a retransmission of earlier data
        # can appear after it, so the stream starts at the lowest offset, not at the first segment.
        first = with_data[0].seq
        for seg in with_data:
            rel = (seg.seq - first) & 0xFFFFFFFF
            seg.rel = rel - 0x100000000 if rel >= 0x80000000 else rel
        low = min(seg.rel for seg in with_data)
        for seg in with_data:
            seg.rel -= low
        span = max(seg.rel + seg.payload_len for seg in with_data)
        carried = sum(seg.payload_len for seg in with_data)
        if span > 2 * carried + 0x100000:
            raise SanitizeError(f"{self.key}: {carried} payload bytes span {span} stream bytes; the segments are not "
                                f"one connection's")
        # A TCP keep-alive probe is one byte at the sequence number just below what was already sent (RFC 9293
        # 3.8.4), and that byte is junk, not a resend of the stream. It is not part of the stream: leave it out of the
        # buffer and out of patching.
        high = None
        for seg in with_data:
            end = seg.rel + seg.payload_len
            if seg.payload_len == 1 and high is not None and end == high:
                seg.keep_alive = True
                seg.rel = None
            high = end if high is None else max(high, end)
        with_data = [s for s in with_data if not s.keep_alive]
        size = max(s.rel + s.payload_len for s in with_data)
        self.buffer = bytearray(size)
        filled = bytearray(size)
        for seg in with_data:
            data = seg.packet.data()[seg.payload_off:seg.payload_off + seg.payload_len]
            lo, hi = seg.rel, seg.rel + seg.payload_len
            seen = filled[lo:hi].count(1)
            if seen and any(filled[pos] and self.buffer[pos] != data[pos - lo] for pos in range(lo, hi)):
                raise SanitizeError(f"{self.key}: a retransmission in frame {seg.index + 1} disagrees with the "
                                    f"original")
            if seen != hi - lo:
                self.buffer[lo:hi] = data
                filled[lo:hi] = b"\x01" * (hi - lo)

    def segment_ending_at(self, frame_index):
        return [s for s in self.segments if s.index == frame_index and s.payload_len and s.rel is not None]

    def patch(self, pos, payload):
        for i, byte in enumerate(payload):
            self.patched[pos + i] = byte
        self.buffer[pos:pos + len(payload)] = payload

    def apply(self):
        """Writes the patched bytes into every segment covering them, and fixes those segments' checksums."""
        positions = sorted(self.patched)
        touched = 0
        for seg in self.segments:
            if not seg.payload_len or seg.rel is None:
                continue
            first = bisect.bisect_left(positions, seg.rel)
            last = bisect.bisect_left(positions, seg.rel + seg.payload_len)
            for pos in positions[first:last]:
                seg.packet.write(seg.payload_off + pos - seg.rel, bytes([self.patched[pos]]))
            if last > first:
                seg_fix_checksum(seg)
                touched += 1
        return touched


def seg_fix_checksum(seg):
    data = seg.packet.data()
    if seg.checksum_valid:
        seg.packet.write(seg.tcp_off + 16, struct.pack(">H", tcp_checksum(data, seg)))


# --- the Conan frame CRC -------------------------------------------------------------------------------------------

def conan_crc(frame):
    """Faolan.Core/Crypt/Crc32: the standard reflected CRC-32 over everything after [u32 length][u32 crc]."""
    return zlib.crc32(frame[8:]) & 0xFFFFFFFF


# --- tshark --------------------------------------------------------------------------------------------------------

def tshark_fields(path, fields, display_filter=None):
    cmd = ["tshark", "-r", str(path), *TSHARK_PREFS, "-T", "fields", "-E", "separator=\t", "-E", "occurrence=a",
           "-E", "aggregator=,"]
    if display_filter:
        cmd += ["-Y", display_filter]
    for field in fields:
        cmd += ["-e", field]
    out = subprocess.run(cmd, capture_output=True, text=True, check=True).stdout
    rows = []
    for line in out.splitlines():
        cols = line.split("\t")
        rows.append([c.split(",") if c else [] for c in cols] + [[]] * (len(fields) - len(cols)))
    return rows


def dump(path, out_json):
    subprocess.run(["bash", str(DUMP_SCRIPT), str(path), str(out_json)], check=True, capture_output=True, text=True)
    with open(out_json) as fh:
        return json.load(fh)["Packets"]


# --- the steps -----------------------------------------------------------------------------------------------------

def in_nets(address, nets):
    try:
        ip = ipaddress.ip_address(address)
    except ValueError:
        return False
    return any(ip in net for net in nets)


def classify(path, dump_packets, nets):
    """Returns the 1-based frame numbers to keep, the per-reason drop counts, the Funcom hosts and each TCP frame's
    tshark connection index (which, unlike the address 4-tuple, tells apart two connections that reuse a port)."""
    # Server sides only: the client's own address is in every connection.
    hosts = {p["Destination" if p["Direction"] == "c2s" else "Source"]["IpAddress"] for p in dump_packets}
    fields = ["frame.number", "ip.src", "ip.dst", "ipv6.src", "ipv6.dst", "tcp.stream", "udp.stream", "udp.port",
              "dns.qry.name", "dns.a", "dns.aaaa", "tls.handshake.extensions_server_name", "http.host"]
    rows = tshark_fields(path, fields)
    for r in rows:
        names = r[8] + r[11] + r[12]
        if any(FUNCOM_NAME.search(n.split(":")[0]) for n in names):
            if r[8]:
                hosts.update(r[9] + r[10])  # a DNS answer for a Funcom name
            else:
                hosts.update(r[2] + r[4])  # the server a TLS ClientHello or an HTTP request names
    for r in rows:
        hosts.update(a for a in r[1] + r[2] + r[3] + r[4] if in_nets(a, nets))
    tcp_streams, udp_streams = set(), set()
    for r in rows:
        if set(r[1] + r[2] + r[3] + r[4]) & hosts:
            tcp_streams.update(r[5])
            if "53" not in r[7]:  # DNS goes frame by frame: one resolver socket may carry other lookups too
                udp_streams.update(r[6])
    keep, dropped = set(), {"non-ip": 0, "other-host": 0}
    streams = {int(r[0][0]): int(r[5][0]) for r in rows if r[5]}
    for r in rows:
        frame = int(r[0][0])
        addrs = set(r[1] + r[2] + r[3] + r[4])
        funcom_dns = r[8] and all(FUNCOM_NAME.search(n) for n in r[8])
        if addrs & hosts or set(r[5]) & tcp_streams or set(r[6]) & udp_streams or funcom_dns:
            keep.add(frame)
        else:
            dropped["non-ip" if not addrs else "other-host"] += 1
    return keep, dropped, hosts, streams


def find_in_direction(direction, needle, frame_index, what):
    """The stream offset of the one occurrence of needle that ends in the segment the dump says completed it."""
    ends = [(s.rel, s.rel + s.payload_len) for s in direction.segment_ending_at(frame_index)]
    if not ends:
        raise SanitizeError(f"{what}: frame {frame_index + 1} carries no payload in {direction.key}")
    hits, start = [], 0
    while (pos := direction.buffer.find(needle, start)) >= 0:
        end = pos + len(needle)
        if any(lo < end <= hi for lo, hi in ends):
            hits.append(pos)
        start = pos + 1
    if len(hits) != 1:
        raise SanitizeError(f"{what}: {len(hits)} matches of the dumped bytes end in frame {frame_index + 1}")
    return hits[0]


def blank_conan_string(direction, packet, frame_index, fill, offset=0):
    """Blanks the u16-prefixed string at ``offset`` in a Conan body (its start by default) and recomputes the frame CRC.

    Returns the blanked string.
    """
    body = bytes.fromhex(packet["BodyHex"])
    body_pos = find_in_direction(direction, body, frame_index, packet["Method"])
    frame_end = body_pos + len(body)
    for start in range(body_pos - 12, max(-1, body_pos - 512), -1):
        if struct.unpack_from(">I", direction.buffer, start)[0] == frame_end - start - 4:
            break
    else:
        raise SanitizeError(f"{packet['Method']} in frame {frame_index + 1}: no Conan frame header found")
    frame = bytearray(direction.buffer[start:frame_end])
    if struct.unpack_from(">I", frame, 4)[0] != conan_crc(frame):
        raise SanitizeError(f"{packet['Method']} in frame {frame_index + 1}: the captured CRC does not verify")
    length = struct.unpack_from(">H", body, offset)[0]
    old = body[offset + 2:offset + 2 + length]
    field = frame_end - len(body) - start + offset + 2
    frame[field:field + length] = fill * length
    struct.pack_into(">I", frame, 4, conan_crc(frame))
    direction.patch(start, frame)
    return old


def own_characters(dump_packets):
    own = set()
    for p in dump_packets:
        if p["Direction"] == "c2s" and p.get("Method") in ("LoginCharacter", "Authenticate2"):
            own.add(bytes.fromhex(p["BodyHex"])[:4])
    return own


def chat_text_span(opcode, body):
    """(sender, text offset, text length) of a chat message that carries free text, else None."""
    if opcode in (CHARACTER_CHAT, WHISPER):
        return body[:4], 6, struct.unpack_from(">H", body, 4)[0]
    if opcode == CHANNEL_CHAT:
        return body[5:9], 11, struct.unpack_from(">H", body, 9)[0]
    return None


def term_forms(term):
    forms = set()
    for variant in {term, term.lower(), term.upper(), term.capitalize()}:
        forms.update({variant.encode("latin-1"), variant.encode("utf-16-le"), variant.encode("utf-16-be")})
    return forms


def find_terms(buffer, terms):
    """Yields (pos, length, fill) for every occurrence of a term, case-insensitive, in ASCII or UTF-16."""
    lowered = bytes(buffer).lower()
    for term in terms:
        low = term.lower()
        for encoded, fill in ((low.encode("latin-1"), b"x"), (low.encode("utf-16-le"), b"x\x00"),
                              (low.encode("utf-16-be"), b"\x00x")):
            start = 0
            while (pos := lowered.find(encoded, start)) >= 0:
                yield pos, len(encoded), fill * (len(encoded) // len(fill))
                start = pos + 1


CDATA = re.compile(rb"<!\[CDATA\[([A-Za-z0-9+/=\r\n]+)\]\]>")


def blank_base64_blocks(direction, terms):
    """Blanks terms inside base64 CDATA blocks (the bug server's attachments) without changing their length."""
    count = 0
    for match in CDATA.finditer(bytes(direction.buffer)):
        text = match.group(1)
        compact = re.sub(rb"[\r\n]", b"", text)
        try:
            raw = bytearray(base64.b64decode(compact, validate=True))
        except ValueError:
            continue  # not base64: the plain-byte pass covers it
        hits = list(find_terms(raw, terms))
        if not hits:
            continue
        for pos, length, fill in hits:
            raw[pos:pos + length] = fill
        encoded = base64.b64encode(bytes(raw))
        if len(encoded) != len(compact):
            raise SanitizeError(f"{direction.key}: re-encoding a CDATA block changed its length")
        rebuilt, i = bytearray(), 0
        for byte in text:
            if byte in (0x0D, 0x0A):
                rebuilt.append(byte)
            else:
                rebuilt.append(encoded[i])
                i += 1
        direction.patch(match.start(1), bytes(rebuilt))
        count += len(hits)
    return count


def sanitize(src, out, terms, nets, summary_path, workdir):
    original = dump(src, workdir / "original.tshark.json")
    if not original:
        raise SanitizeError(f"{src}: the Faolan dissector finds no packets in it")
    # The dissector claims a connection by port, so an inbound connection to the capturing machine on a Conan port
    # (an internet scanner probing a local server's 7003) dumps as game or chat traffic with the machine itself as its
    # "server". Funcom's servers are never this machine: the client's own addresses are those that talk to a
    # --funcom-net host, and a private address is never a Funcom server. Such packets are not Funcom traffic, and taking
    # their server side for a Funcom host would keep every frame of the capture.
    def server(p):
        return p["Destination" if p["Direction"] == "c2s" else "Source"]["IpAddress"]

    def client(p):
        return p["Source" if p["Direction"] == "c2s" else "Destination"]["IpAddress"]

    local = {client(p) for p in original if in_nets(server(p), nets)}
    foreign = [p for p in original
               if server(p) in local or ipaddress.ip_address(server(p)).is_private]
    if foreign:
        print(f"{src}: {len(foreign)} dissected packet(s) in frames {foreign[0]['Frame']}..{foreign[-1]['Frame']} "
              f"are inbound connections to this machine, not Funcom traffic; dropped", file=sys.stderr)
        foreign_ids = {id(p) for p in foreign}
        original = [p for p in original if id(p) not in foreign_ids]
    kind, items, packets = read_capture(src)
    keep_frames, dropped, hosts, frame_streams = classify(src, original, nets)

    # Rebuild every kept TCP connection, per direction.
    directions = {}
    for index, packet in enumerate(packets):
        if index + 1 not in keep_frames:
            continue
        parsed = parse_tcp(index, packet)
        if parsed is None:
            continue
        s, d, sport, dport, seg = parsed
        data = packet.data()
        seg.checksum_valid = struct.unpack_from(">H", data, seg.tcp_off + 16)[0] == tcp_checksum(data, seg)
        key = (frame_streams[index + 1], s, sport, d, dport)
        directions.setdefault(key, Direction(key)).segments.append(seg)
    for direction in directions.values():
        direction.build()

    def direction_of(p):
        return directions[(p["Stream"], p["Source"]["IpAddress"], p["Source"]["Port"], p["Destination"]["IpAddress"],
                           p["Destination"]["Port"])]

    # Connections whose frames are (or may be) dissected game or chat traffic: there a redact term must be blanked by
    # its grammar, never blindly. The rest (CDN, bug server, launcher notes) is HTTP.
    dump_hosts = {p["Destination" if p["Direction"] == "c2s" else "Source"]["IpAddress"] for p in original}
    game_keys = {k for k in directions if {k[1], k[3]} & dump_hosts or in_nets(k[1], nets) or in_nets(k[3], nets)}

    stats = {"dropped": dropped, "accounts": 0, "answers": 0, "chat": 0, "terms": 0, "base64": 0}
    expected = {}  # dump index -> the body the sanitized dump must show
    accounts = set()
    for i, p in enumerate(original):
        if p["Protocol"] == "Conan" and p["Direction"] == "c2s" and p.get("Method") == "InitiateAuthentication":
            accounts.add(blank_conan_string(direction_of(p), p, p["Frame"] - 1, b"x").decode("latin-1"))
            stats["accounts"] += 1
            expected[i] = None
        elif p["Protocol"] == "Conan" and p["Direction"] == "c2s" and p.get("Method") == "AnswerChallenge":
            blank_conan_string(direction_of(p), p, p["Frame"] - 1, b"0")
            stats["answers"] += 1
            expected[i] = None

    all_terms = sorted(set(terms) | accounts)

    def names_a_term(text):
        low = text.lower()
        return any(t.lower().encode("latin-1") in low for t in all_terms)

    # The capture's own /say lines are kept as annotations, but one that names a redact term (a handle, a link) is
    # blanked whole: in the c2s ChatVicinity on the game connection (a u16-prefixed string at body offset 16, under the
    # frame CRC) and in the chat server's echo of it below.
    stats["own_lines"] = 0
    for i, p in enumerate(original):
        if p["Protocol"] == "Conan" and p["Direction"] == "c2s" and p.get("Method") == "ChatVicinity":
            body = bytearray(bytes.fromhex(p["BodyHex"]))
            length = struct.unpack_from(">H", body, CHAT_VICINITY_TEXT)[0]
            if names_a_term(bytes(body[CHAT_VICINITY_TEXT + 2:CHAT_VICINITY_TEXT + 2 + length])):
                blank_conan_string(direction_of(p), p, p["Frame"] - 1, b"x", CHAT_VICINITY_TEXT)
                body[CHAT_VICINITY_TEXT + 2:CHAT_VICINITY_TEXT + 2 + length] = b"x" * length
                expected[i] = bytes(body).hex()
                stats["own_lines"] += 1

    own = own_characters(original)
    announced = {bytes.fromhex(p["BodyHex"])[:4] for p in original
                 if p["Protocol"] == "ChatServer" and p["Direction"] == "s2c"
                 and int(p["Opcode"], 16) == CHAT_SENDER_INFO}
    for i, p in enumerate(original):
        if p["Protocol"] != "ChatServer" or p["Direction"] != "s2c":
            continue
        opcode = int(p["Opcode"], 16)
        body = bytes.fromhex(p["BodyHex"])
        span = chat_text_span(opcode, body)
        if span is None:
            continue
        sender, text_off, text_len = span
        if sender in own and not names_a_term(body[text_off:text_off + text_len]):
            continue
        if sender not in announced:
            text = body[text_off:text_off + text_len]
            if opcode == CHARACTER_CHAT and text.startswith(b"<remoteformat"):
                continue  # an NPC line
            raise SanitizeError(f"chat 0x{opcode:04x} in frame {p['Frame']}: sender {sender.hex()} is neither this "
                                f"capture's character, nor an announced player, nor an NPC line")
        if not own:
            raise SanitizeError("the capture logs in no character, so its own chat cannot be told from others'")
        needle = struct.pack(">HH", opcode, len(body)) + body
        pos = find_in_direction(direction_of(p), needle, p["Frame"] - 1, f"chat 0x{opcode:04x}")
        direction_of(p).patch(pos + 4 + text_off, b"x" * text_len)
        new_body = bytearray(body)
        new_body[text_off:text_off + text_len] = b"x" * text_len
        expected[i] = bytes(new_body).hex()
        stats["chat"] += 1

    for key, direction in directions.items():
        if key in game_keys:
            continue
        stats["base64"] += blank_base64_blocks(direction, all_terms)
        for pos, length, fill in find_terms(direction.buffer, all_terms):
            direction.patch(pos, fill)
            stats["terms"] += 1
    for key, direction in directions.items():
        if key in game_keys:
            hits = list(find_terms(direction.buffer, all_terms))
            if hits:
                raise SanitizeError(f"{key}: a redact term remains in a game connection at stream byte {hits[0][0]}; "
                                    f"blank that field by its grammar")
    for direction in directions.values():
        direction.apply()

    keep_ids = {id(packets[f - 1]) for f in keep_frames}
    write_capture(out, items, keep_ids)

    # Every login body the dump showed must now read blanked; record what the sanitized dump has to show.
    for i in list(expected):
        if expected[i] is None:
            body = bytearray(bytes.fromhex(original[i]["BodyHex"]))
            length = struct.unpack_from(">H", body, 0)[0]
            fill = b"x" if original[i]["Method"] == "InitiateAuthentication" else b"0"
            body[2:2 + length] = fill * length
            expected[i] = bytes(body).hex()

    verify(out, original, expected, len(packets), all_terms, workdir)
    stats["frames"] = len(packets)
    stats["frames_kept"] = len(keep_frames)
    if summary_path:
        with open(summary_path, "w", encoding="utf-8", newline="\n") as fh:
            json.dump(stats, fh, indent=2)
            fh.write("\n")
    return stats


def verify(out, original, expected, frame_count, terms, workdir):
    if (count := len(tshark_fields(out, ["frame.number"]))) != frame_count:
        raise SanitizeError(f"verify: {frame_count} frames in, {count} out")
    sanitized = dump(out, workdir / "sanitized.tshark.json")
    if len(sanitized) != len(original):
        raise SanitizeError(f"verify: {len(original)} game packets in, {len(sanitized)} out")
    streams = {}
    for i, (a, b) in enumerate(zip(original, sanitized)):
        if a["Frame"] != b["Frame"]:
            raise SanitizeError(f"verify: packet {i} moved from frame {a['Frame']} to {b['Frame']}")
        if streams.setdefault(a["Stream"], b["Stream"]) != b["Stream"]:
            raise SanitizeError(f"verify: stream {a['Stream']} split across sanitized streams")
        for key in a:
            if key in ("Frame", "Stream", "Crc32"):
                continue
            want = expected.get(i, a["BodyHex"]) if key == "BodyHex" else a[key]
            if b.get(key) != want:
                raise SanitizeError(f"verify: packet {i} (frame {a['Frame']}) differs in {key}")
        if i not in expected and a["Crc32"] != b["Crc32"]:
            raise SanitizeError(f"verify: packet {i} (frame {a['Frame']}) changed its CRC")
    raw = Path(out).read_bytes()
    if any(True for _ in find_terms(raw, terms)):
        raise SanitizeError("verify: a redact term remains in the output's bytes")
    for row in tshark_fields(out, ["http.file_data"], "http.file_data"):
        for value in row[0]:
            data = bytes.fromhex(value.replace(":", "")) if re.fullmatch(r"[0-9a-f:]+", value) else value.encode()
            if any(True for _ in find_terms(data, terms)):
                raise SanitizeError("verify: a redact term remains in a decompressed HTTP body")


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("input")
    parser.add_argument("output")
    parser.add_argument("--redact", action="append", default=[], help="a term to blank everywhere (repeatable)")
    parser.add_argument("--funcom-net", action="append", default=[], type=ipaddress.ip_network,
                        help="a Funcom address block whose traffic is kept whether or not the dissector claims it "
                             "(repeatable)")
    parser.add_argument("--summary", help="write what was dropped and blanked here, as JSON")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="faolan-sanitize-", dir=os.environ.get("TMPDIR")) as tmp:
        try:
            stats = sanitize(args.input, args.output, args.redact, args.funcom_net, args.summary,
                             Path(tmp))
        except (SanitizeError, subprocess.CalledProcessError) as error:
            Path(args.output).unlink(missing_ok=True)
            sys.exit(f"{args.input}: {error}")
        except BaseException:
            Path(args.output).unlink(missing_ok=True)
            raise
    print(json.dumps(stats))


if __name__ == "__main__":
    main()
