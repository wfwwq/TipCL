import sys, os, gzip, json, collections

def lines(path):
    op = gzip.open if path.endswith(".gz") else open
    with op(path, "rt", encoding="utf-8") as f:
        for line in f:
            if line.strip():
                yield line

def main(directory):
    files = sorted(f for f in os.listdir(directory) if f.endswith(".tjl") or f.endswith(".tjl.gz"))
    strings, players, recs = {}, {}, []
    disk = 0
    raw = 0
    for name in files:
        path = os.path.join(directory, name)
        disk += os.path.getsize(path)
        n = 0
        for line in lines(path):
            raw += len(line.encode("utf-8")) + 1
            n += 1
            try:
                o = json.loads(line)
            except Exception:
                continue
            t = o.get("t")
            if t == "str":
                strings[o["i"]] = o["s"]
            elif t == "plr":
                players[o["i"]] = (o["uuid"], o["name"])
            elif t in ("blk", "be"):
                recs.append(o)
        print("%-36s %9d bytes %8d lines" % (name, os.path.getsize(path), n))
    print("segments=%d disk_bytes=%d raw_bytes=%d blk/be=%d" % (len(files), disk, raw, len(recs)))
    print("types:", dict(collections.Counter(r["t"] for r in recs)))
    print("causes:", dict(collections.Counter(strings.get(r["c"]) for r in recs)))
    qs = sorted(r["q"] for r in recs if "q" in r)
    if qs:
        gaps = sum(1 for a, b in zip(qs, qs[1:]) if b != a + 1)
        print("q: count=%d max=%d gaps=%d (gaps 只来自预期内的跳过，例如未记录的自然变化)" % (len(qs), qs[-1], gaps))
    blk = [r for r in recs if r["t"] == "blk"]
    if blk:
        print("avg blk record bytes = %.1f" % (sum(len(json.dumps(r, separators=(',', ':'))) + 1 for r in blk) / len(blk)))

main(sys.argv[1])
