#!/usr/bin/env python3
"""Fills a Faolan.Web.Content store from Funcom's live CDN, from a list of "<size> <tag>/<path>" lines.

Resumable: a file already present with the listed size is skipped. A gameupdate resource's path is its content md5
(res/<h[0:2]>/<h[2:3]>/<h[3:]>), so those are verified by hash too; a mismatch is discarded and counted as failed.
"""
import gzip, hashlib, os, sys, time, urllib.request, zlib
from concurrent.futures import ThreadPoolExecutor, as_completed

HOSTS = {
    "gameupdate": "http://aoc-eu-gameupdate.live.ageofconan.com",
    "update": "http://aoc-eu-update.live.ageofconan.com",
    "control": "http://aoc-eu-control.live.ageofconan.com",
}
list_path, store = sys.argv[1], sys.argv[2]
workers = int(sys.argv[3]) if len(sys.argv) > 3 else 32

todo, skipped = [], 0
with gzip.open(list_path, "rt", encoding="utf-8") as f:
    for line in f:
        size, rel = line.rstrip("\n").split(" ", 1)
        dest = os.path.join(store, rel)
        try:
            if os.path.getsize(dest) == int(size):
                skipped += 1
                continue
        except OSError:
            pass
        todo.append((int(size), rel))
print(f"{skipped} already present, {len(todo)} to fetch ({sum(s for s, _ in todo) / 2**30:.2f} GiB)", flush=True)


def expected_md5(rel):
    parts = rel.split("/")
    if len(parts) == 7 and parts[:4] == ["gameupdate", "upm", "rdb", "res"]:
        return parts[4] + parts[5] + parts[6]
    return None


def fetch(size, rel):
    tag, path = rel.split("/", 1)
    url = f"{HOSTS[tag]}/{path}"
    dest = os.path.join(store, rel)
    tmp = dest + ".part"
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=60) as r:
                data = r.read()
            if len(data) != size:
                raise ValueError(f"size {len(data)} != {size}")
            want = expected_md5(rel)
            # Served blobs are either raw or "IOz1" + u32 size + zlib; the path hash is of the uncompressed bytes.
            body = zlib.decompress(data[8:]) if want and data[:4] == b"IOz1" else data
            if want and hashlib.md5(body).hexdigest() != want:
                raise ValueError("md5 mismatch")
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            with open(tmp, "wb") as out:
                out.write(data)
            os.replace(tmp, dest)
            return None
        except Exception as e:  # retried, then reported
            err = f"{rel}: {e}"
            time.sleep(2 * (attempt + 1))
    return err


done = failed = 0
nbytes = 0
start = time.time()
with ThreadPoolExecutor(workers) as pool:
    futures = {pool.submit(fetch, s, r): s for s, r in todo}
    for fut in as_completed(futures):
        err = fut.result()
        if err:
            failed += 1
            print("FAIL", err, flush=True)
        else:
            done += 1
            nbytes += futures[fut]
        if (done + failed) % 5000 == 0:
            rate = nbytes / max(time.time() - start, 1) / 2**20
            print(f"{done + failed}/{len(todo)} fetched, {failed} failed, {nbytes / 2**30:.2f} GiB, {rate:.1f} MiB/s", flush=True)
print(f"finished: {done} fetched, {failed} failed, {skipped} were already present", flush=True)
sys.exit(1 if failed else 0)
