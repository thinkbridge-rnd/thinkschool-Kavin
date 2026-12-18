import json, re, statistics, sys, urllib.request
results, applog = sys.argv[1], sys.argv[2]
rows = [l.rstrip("\n").split("\t") for l in open(results, encoding="utf-8")][1:]
order, counts = [], {}
for line in open(applog, encoding="utf-8", errors="replace"):
    if '"@tr"' in line and "Executed DbCommand" in line:
        m = re.search(r'"@tr":"([0-9a-f]{32})"', line)
        if m:
            if m.group(1) not in counts:
                order.append(m.group(1))
            counts[m.group(1)] = counts.get(m.group(1), 0) + 1
out = []
for phase, run, status, ms, items, tid in rows:
    if tid == "none":
        # server-generated trace id: the last trace with DB commands in the log is the control request
        tid = order[-1]
    d = json.load(urllib.request.urlopen(f"http://127.0.0.1:16686/api/v3/traces/{tid}"))
    spans = [s for rs in d["result"]["resourceSpans"] for ss in rs["scopeSpans"] for s in
             [dict(x, _scope=ss["scope"]["name"]) for x in ss["spans"]]]
    ids = {s["spanId"] for s in spans}
    dur = lambda s: (int(s["endTimeUnixNano"]) - int(s["startTimeUnixNano"])) / 1e6
    root = next(s for s in spans if s["kind"] == 2)
    db = [s for s in spans if "EntityFrameworkCore" in s["_scope"]]
    out.append(dict(phase=phase, run=int(run), status=status, client=float(ms), items=int(items), trace=tid,
                    server=dur(root), spans=len(spans), db=len(db), dbsum=sum(dur(s) for s in db),
                    dbmax=max((dur(s) for s in db), default=0), log=counts.get(tid, 0),
                    root_parent=root.get("parentSpanId") or "", parent_in_trace=root.get("parentSpanId") in ids))
for o in out:
    print("{phase:8} {run:>2} {status} client={client:6.1f} server={server:6.2f} spans={spans:>3} db={db:>3} log={log:>3} "
          "dbSum={dbsum:5.2f} dbMax={dbmax:5.2f} rootParent={root_parent!r:20} parentInTrace={parent_in_trace} {trace}".format(**o))
m = [o for o in out if o["phase"] == "measured"]
for k in ("client", "server", "dbsum", "dbmax"):
    v = [o[k] for o in m]
    print(f"{k:7} n={len(v)} median={statistics.median(v):.2f} max={max(v):.2f} min={min(v):.2f}")
print("db span counts:", sorted({o["db"] for o in m}), "log counts:", sorted({o["log"] for o in m}))
