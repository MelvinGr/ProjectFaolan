#!/usr/bin/env python3
"""Rebuilds a client RDB folder's NN.rdbdata packs from Funcom's live CDN, given only its le.idx.

Every record le.idx places in a local pack (file byte != 0xFF) is also served on the CDN's content-addressed
rdb/res/<md5> path, either byte-identical to the pack's copy or IOz1-wrapped where the pack stores it raw. Each is
fetched, unwrapped when the pack's size says it is stored raw, checked against le.idx's size and against its md5 (of the
uncompressed bytes, so a record the pack stores wrapped is hashed unwrapped), and written at its offset. The packs are
sparse: only the bytes le.idx points at are written, which is all RdbReader reads. On-demand
records (file 0xFF) are not packed at all; the reader fetches them through the CDN mirror.

Resumable: indices already written are listed in <rdb>/rebuild.done and skipped on a rerun. Exits non-zero if any
record failed.

    rdb-rebuild.py <rdb-dir> [workers]
"""
import hashlib, os, struct, sys, threading, time, urllib.request, zlib
from concurrent.futures import ThreadPoolExecutor, as_completed

CDN = "http://aoc-eu-gameupdate.live.ageofconan.com/upm/rdb/res"
rdb = sys.argv[1]
workers = int(sys.argv[2]) if len(sys.argv) > 2 else 32

b = open(os.path.join(rdb, "le.idx"), "rb").read()
if b[:4] != b"IBDR":
    sys.exit("le.idx magic mismatch")
version, n = struct.unpack_from("<I", b, 4)[0], struct.unpack_from("<I", b, 24)[0]
stride = 44 if version == 5 else 28
detail = 28 + n * 8

entries, ends = [], {}
for i in range(n):
    o = detail + i * stride
    f = b[o]
    if f == 0xFF:
        continue
    off, size = struct.unpack_from("<II", b, o + 4)
    entries.append((i, f, off, size, b[o + 28:o + 44].hex()))
    ends[f] = max(ends.get(f, 0), off + size)

done_path = os.path.join(rdb, "rebuild.done")
done = set()
if os.path.exists(done_path):
    with open(done_path) as fh:
        done = {int(x) for x in fh if x.strip()}

fds = {}
for f, end in ends.items():
    path = os.path.join(rdb, f"{f:02d}.rdbdata")
    fd = os.open(path, os.O_RDWR | os.O_CREAT, 0o644)
    if os.fstat(fd).st_size < end:
        os.ftruncate(fd, end)
    fds[f] = fd

todo = [e for e in entries if e[0] not in done]
print(f"le.idx v{version}: {n} entries, {len(entries)} packed in {len(fds)} files, "
      f"{len(done)} already written, {len(todo)} to fetch ({sum(e[3] for e in todo) / 2**30:.2f} GiB)", flush=True)

lock = threading.Lock()
done_fh = open(done_path, "a")


def rebuild(i, f, off, size, h):
    url = f"{CDN}/{h[:2]}/{h[2]}/{h[3:]}"
    err = None
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=60) as r:
                data = r.read()
            if len(data) != size and data[:4] == b"IOz1":
                data = zlib.decompress(data[8:])
            if len(data) != size:
                raise ValueError(f"size {len(data)} != {size}")
            # The path is the md5 of the record's uncompressed bytes, also where the pack stores it IOz1-wrapped:
            # hash the unwrapped body and write data as it is. A copy that does not match is a failure, never written.
            body = zlib.decompress(data[8:]) if data[:4] == b"IOz1" else data
            if hashlib.md5(body).hexdigest() != h:
                raise ValueError("md5 mismatch")
            os.pwrite(fds[f], data, off)
            with lock:
                done_fh.write(f"{i}\n")
            return None
        except Exception as e:  # retried, then reported
            err = f"entry {i} file {f:02d} @{off} ({h}): {e}"
            time.sleep(2 * (attempt + 1))
    return err


ok = failed = nbytes = 0
start = time.time()
with ThreadPoolExecutor(workers) as pool:
    futures = {pool.submit(rebuild, *e): e[3] for e in todo}
    for fut in as_completed(futures):
        err = fut.result()
        if err:
            failed += 1
            print("FAIL", err, flush=True)
        else:
            ok += 1
            nbytes += futures[fut]
        if (ok + failed) % 10000 == 0:
            done_fh.flush()
            rate = nbytes / max(time.time() - start, 1) / 2**20
            print(f"{ok + failed}/{len(todo)} written, {failed} failed, {nbytes / 2**30:.2f} GiB, {rate:.1f} MiB/s", flush=True)

done_fh.close()
for fd in fds.values():
    os.fsync(fd)
    os.close(fd)
print(f"finished: {ok} written, {failed} failed, {len(done)} were already present", flush=True)
sys.exit(1 if failed else 0)
