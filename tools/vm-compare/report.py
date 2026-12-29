#!/usr/bin/env python3
"""Tables from what bench.py wrote. usage: report.py out.jsonl [base engine, default cruby]
Prints Markdown: geometric means per suite, then every benchmark (steady milliseconds of the base, then how many times as fast each engine is), warm-up and memory."""
import collections, json, math, statistics, sys
R = [json.loads(l) for l in open(sys.argv[1])]; base = sys.argv[2] if len(sys.argv) > 2 else "cruby"
names, suites, T = list(dict.fromkeys(r["engine"] for r in R)), list(dict.fromkeys(r["suite"] for r in R)), collections.defaultdict(list)
for r in R: T[r["engine"], r["suite"], r["name"]].append(r)
med = lambda e, s, n, k: statistics.median(v) if (v := [r[k] for r in T[e, s, n] if k in r and "error" not in r]) else None
cases = list(dict.fromkeys((r["suite"], r["name"]) for r in R)); others = [e for e in names if e != base]
def ratio(e, s, n): a, b = med(base, s, n, "steady"), med(e, s, n, "steady"); return a / b if a and b else None
def geo(l): return math.exp(sum(map(math.log, l)) / len(l)) if l else float("nan")
def row(*c): print("| " + " | ".join(map(str, c)) + " |")
row("speed, " + base + " = 1", *others); row("---", *["---:"] * len(others))
for s in suites: k = [n for t, n in cases if t == s]; row(f"{s} ({len(k)})", *(f"{geo([x for n in k if (x := ratio(e, s, n))]):.2f}" for e in others))
row(f"all ({len(cases)})", *(f"{geo([x for s, n in cases if (x := ratio(e, s, n))]):.2f}" for e in others))
row("benchmarks slower than " + base, *(sum((ratio(e, *c) or 1) < 0.95 for c in cases) for e in others)); print()
row("median over benchmarks", *names); row("---", *["---:"] * len(names))
row("seconds until within 10% of steady", *(f"{statistics.median(v for c in cases if (v := med(e, *c, 'warm')) is not None):.2f}" for e in names))
row("the same, ruby-bench", *(f"{statistics.median(v for c in cases if c[0] == 'ruby-bench' and (v := med(e, *c, 'warm')) is not None):.2f}" for e in names))
row("peak memory, ruby-bench (MB)", *(f"{statistics.median(v for c in cases if c[0] == 'ruby-bench' and (v := med(e, *c, 'rss_mb')) is not None):.0f}" for e in names)); print()
spread = [max(v) / min(v) for l in T.values() if len(v := [r["steady"] for r in l if "steady" in r]) > 1]
if spread: print(f"Largest / smallest steady time of the same benchmark in {max(map(len, T.values()))} rounds: median {statistics.median(spread):.3f}, 90% below {sorted(spread)[int(len(spread) * .9)]:.3f}\n")
row("suite", "benchmark", base + " ms", *others); row("---", "---", *["---:"] * (len(others) + 1))
for s, n in cases: b = med(base, s, n, "steady"); row(s, n, f"{b:.4g}" if b else "failed", *(f"{x:.2f}" if (x := ratio(e, s, n)) else "failed" for e in others))
for r in R:
    if "error" in r: print(f"\nFAILED {r['engine']} {r['suite']} {r['name']}: {r['error'][-300:]}")
