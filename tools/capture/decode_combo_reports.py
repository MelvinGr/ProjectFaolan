#!/usr/bin/env python3
"""Check the combo-finisher report rule: abort before the finisher's activation_time, completion after.

After a combo finisher (or Slam) the client sends a c2s BehaviorControlCenterIIR (0x642CD3D6) Combat:Melee
(behaviour 0x0F) record at form 0x0002: the finisher's ack handed back with anim_random (field 4) added. Retail
answers it with the seq-0x0007 abort or the seq-0x000F completion. This pairs every report with the player's own
finisher request (form 0x0003, same commandqueue_client_id, field 2), its ack and the answer, and tests:

    report arrives earlier than the request's activation_time (field 12, centiseconds) after the request -> 0x0007
    otherwise                                                                                          -> 0x000F

Record layout: [u32 subop][u32 C350][u32 actor][u16 form/seq][u32 behaviorId][u32 argsLen][args][tail].
Times are the capture's, so both legs of the difference are measured at the same point.

Usage: decode_combo_reports.py [capture.tshark.json ...]   (defaults to every capture in the corpus)
"""
import collections
import datetime
import json
import os
import pathlib
import struct
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from captures import capture_files  # noqa: E402

RECORD = bytes.fromhex("642cd3d6") + bytes.fromhex("0000c350")
COMMAND_FORMS = (0x02, 0x03, 0x04, 0x05, 0x07, 0x0A, 0x0F, 0x10, 0x12)
MELEE = 0x0F
ABORT, COMPLETION, REPORT, REQUEST = 0x0007, 0x000F, 0x0002, 0x0003


def varint(b, p):
    s = v = 0
    while True:
        c = b[p]; p += 1; v |= (c & 0x7F) << s
        if not c & 0x80:
            return v, p
        s += 7


def fields(b):
    """The CommandMessage's varint fields; length-delimited ones (field 10, target) are skipped."""
    out = {}; p = 0
    while p < len(b):
        tag, p = varint(b, p)
        if tag & 7 == 2:
            n, p = varint(b, p); p += n
            continue
        if tag & 7 != 0:
            break
        out[tag >> 3], p = varint(b, p)
    return out


def melee_records(path):
    with open(path, encoding="utf-8") as fh:
        packets = json.load(fh)["Packets"]
    for pk in packets:
        h = pk.get("BodyHex")
        if not h or "642cd3d6" not in h:
            continue
        body = bytes.fromhex(h)
        i = body.find(RECORD)
        while i >= 4:
            n = struct.unpack(">I", body[i - 4:i])[0]
            rec = body[i:i + n] if 14 <= n <= len(body) - i else body[i:]
            form = struct.unpack(">H", rec[12:14])[0]
            if (form & 0xFF) in COMMAND_FORMS and len(rec) >= 22:
                behavior, args_len = struct.unpack(">II", rec[14:22])
                if behavior == MELEE and 22 + args_len <= len(rec):
                    yield dict(frame=pk["Frame"], dir=pk["Direction"], actor=struct.unpack(">I", rec[8:12])[0], form=form,
                               t=datetime.datetime.fromisoformat(pk["TimeUtc"].replace("Z", "")[:26]),
                               args=fields(rec[22:22 + args_len]))
            i = body.find(RECORD, i + 1)


def main():
    paths = sys.argv[1:] or capture_files()
    per_combo = collections.defaultdict(list)
    misses = unpaired = 0
    for path in paths:
        recs = list(melee_records(path))
        players = {r["actor"] for r in recs if r["dir"] == "c2s"}
        own = [r for r in recs if r["actor"] in players]
        name = os.path.basename(path)
        for k, r in enumerate(own):
            if r["dir"] != "c2s" or r["form"] != REPORT:
                continue
            cid = r["args"].get(2)
            req = next((x for x in reversed(own[:k]) if x["dir"] == "c2s" and x["form"] == REQUEST and x["args"].get(2) == cid), None)
            ans = next((x for x in own[k + 1:] if x["dir"] == "s2c" and x["form"] in (ABORT, COMPLETION) and x["args"].get(2) == cid), None)
            if req is None or ans is None or 12 not in req["args"]:
                unpaired += 1
                print(f"  unpaired: {name} frame {r['frame']} (request {req and req['frame']}, answer {ans and ans['frame']})")
                continue
            elapsed = (r["t"] - req["t"]).total_seconds()
            activation = req["args"][12] / 100
            predicted = ABORT if elapsed < activation else COMPLETION
            per_combo[(r["args"].get(7), activation)].append((elapsed, ans["form"]))
            if predicted != ans["form"]:
                misses += 1
                print(f"  MISS: {name} frame {r['frame']} answered 0x{ans['form']:04X} at {elapsed:.3f}s, activation {activation:.2f}s")

    print("combo, activation_time: report time after the request -> answer")
    for (combo, activation), rows in sorted(per_combo.items(), key=lambda kv: str(kv[0])):
        rows.sort()
        print(f"  {combo} {activation:.2f}s: " + ", ".join(f"{e:.3f}->{'abort' if f == ABORT else 'done'}" for e, f in rows))
    total = sum(len(v) for v in per_combo.values())
    print(f"{total} reports, {misses} against the rule, {unpaired} unpaired")


if __name__ == "__main__":
    main()
