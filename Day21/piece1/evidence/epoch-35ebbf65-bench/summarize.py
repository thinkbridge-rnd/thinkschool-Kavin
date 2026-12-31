"""Builds summary.md from the raw *.result.txt files of runs/. Reads only; every number is copied from a result file."""
import re, glob, os, statistics as st
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'runs')
def parse(path):
    t = open(path, encoding='utf-8').read()
    d = {}
    m = re.search(r'requests=(\d+) throughput=(\d+)/s', t); d['req'], d['rps'] = int(m[1]), int(m[2])
    m = re.search(r'p50=([\d.]+) ms p95=([\d.]+) ms p99=([\d.]+|n/a)(?: ms)? max=([\d.]+)', t)
    d['p50'], d['p95'], d['p99'], d['max'] = m[1], m[2], m[3], m[4]
    m = re.search(r'checks passed=(\d+) failed=(\d+); failed requests=(\d+)', t); d['fail'] = int(m[2]) + int(m[3])
    m = re.search(r'db_commands_during_load=(\d+|n/a)', t); d['db'] = m[1]
    for k in ('l1.hits', 'l1.misses', 'l2.hits', 'l2.misses', 'factory.executions', 'stampede.joins'):
        m = re.search(r'quotes\.cache\.' + re.escape(k) + r' = (\d+)', t); d[k] = int(m[1]) if m else 0
    m = re.search(r'keyspace_hits:(\d+)', t); d['rhit'] = int(m[1]) if m else None
    m = re.search(r'keyspace_misses:(\d+)', t); d['rmiss'] = int(m[1]) if m else None
    return d
def runs(mode, variant):
    return [parse(p) for p in sorted(glob.glob(f'{root}/{mode}/rep*/{variant}/{variant}-{mode}.result.txt'))]
out = []
def med(xs): return f'{st.median(xs):g}'
for mode, title in (('perf', 'Perf mode (EF command logging off, no counters)'), ('count', 'Count mode (EF command logging on: throughput is lower than perf mode)')):
    out += [f'### {title}', '', '| Variant | Run | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | Failed | DB commands |', '|---|---|---|---|---|---|---|---|---|---|']
    for v in ('after-l1', 'after-redis'):
        rs = runs(mode, v)
        for i, r in enumerate(rs, 1):
            out.append(f"| {v} | {i} | {r['req']} | {r['rps']} | {r['p50']} | {r['p95']} | {r['p99']} | {r['max']} | {r['fail']} | {r['db']} |")
        out.append(f"| **{v}** | **median of {len(rs)}** | | **{med([r['rps'] for r in rs])}** | **{med([float(r['p50']) for r in rs])}** | **{med([float(r['p95']) for r in rs])}** | **{med([float(r['p99']) for r in rs])}** | | **{sum(r['fail'] for r in rs)}** | |")
    out.append('')
out += ['### Cache counters in count mode', '', '| Variant | Run | l1 hits | l1 misses | l2 hits | l2 misses | factory executions | stampede joins | Redis keyspace hits/misses |', '|---|---|---|---|---|---|---|---|---|']
for v in ('after-l1', 'after-redis'):
    for i, r in enumerate(runs('count', v), 1):
        out.append(f"| {v} | {i} | {r['l1.hits']} | {r['l1.misses']} | {r['l2.hits']} | {r['l2.misses']} | {r['factory.executions']} | {r['stampede.joins']} | {'n/a' if r['rhit'] is None else str(r['rhit'])+'/'+str(r['rmiss'])} |")
out += ['', '### Stampede, cold key (200 concurrent requests for one page, empty cache, fresh process)', '', '| Variant | Run | Requests | p50 ms | max ms | Failed | DB commands | factory executions | stampede joins | l2 misses |', '|---|---|---|---|---|---|---|---|---|---|']
for v in ('after-l1', 'after-redis'):
    for i, r in enumerate(runs('stampede', v), 1):
        out.append(f"| {v} | {i} | {r['req']} | {r['p50']} | {r['max']} | {r['fail']} | {r['db']} | {r['factory.executions']} | {r['stampede.joins']} | {r['l2.misses']} |")
open(os.path.join(os.path.dirname(root), 'summary.md'), 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print('\n'.join(out))
