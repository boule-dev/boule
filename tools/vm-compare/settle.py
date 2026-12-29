#!/usr/bin/env python3
"""Runs again, for longer, what bench.py stopped too early: YJIT and ZJIT only compile a block that was called about 30 times, so a benchmark of 0.3 s per round stays interpreted for 10 s.
usage: settle.py engines.json old.jsonl new.jsonl --bench DIR --repo BOULE --lib GEMS [--engine REGEX] [--most SECONDS] [--check N] [--plan]
The same rule for every engine: a result counts if it has 50 rounds (so 30 before the last 40% of the time, which is what counts) and came within 10% of steady in the first 30% of the time.
Others run again, four times as long (ruby-bench twice) or long enough for 50 rounds, and then three times that, until it holds and two runs agree within 5%, or --most seconds were tried. --check N also runs N others per engine for four times as long, to see whether the rule misses any."""
import argparse, collections, json, os, pathlib, random, re, statistics
from bench import cases, run
def early(r): return r["rounds"] < 50 or r["warm"] > 0.3 * r["total"]
a = argparse.ArgumentParser(); a.add_argument("engines"); a.add_argument("old"); a.add_argument("new"); a.add_argument("--bench", required=True); a.add_argument("--repo", required=True); a.add_argument("--lib", default="")
a.add_argument("--engine", default="^(yjit|zjit|jruby|jruby-noindy|truffleruby|boule)$"); a.add_argument("--name", default="."); a.add_argument("--skip", default="^$", help="regex for `engine suite`"); a.add_argument("--most", type=float, default=90, help="for ruby-bench; half of it for others"); a.add_argument("--check", type=int, default=0); a.add_argument("--plan", action="store_true")
o = a.parse_args(); E = json.load(open(o.engines)); bench, repo = pathlib.Path(o.bench).resolve(), pathlib.Path(o.repo).resolve()
old = collections.defaultdict(list)
for r in map(json.loads, open(o.old)):
    if "steady" in r and re.search(o.engine, r["engine"]) and re.search(o.name, r["name"]) and not re.search(o.skip, r["engine"] + " " + r["suite"]): old[r["engine"], r["suite"], r["name"]].append(r)
new = collections.defaultdict(list)
if os.path.exists(o.new):
    for r in map(json.loads, open(o.new)): new[r["engine"], r["suite"], r["name"]].append(r)
order = {c: i for i, c in enumerate(cases(bench, repo))}; keys = sorted((k for k in old if k[1:] in order), key=lambda k: (order[k[1:]], k[0]))
todo = [k for k in keys if any(map(early, old[k]))]
rest = [k for k in keys if k not in set(todo)]; random.seed(1); check = []
for e in dict.fromkeys(k[0] for k in keys): l = [k for k in rest if k[0] == e]; check += random.sample(l, min(o.check, len(l)))
def most(k): return o.most if k[1] == "ruby-bench" else o.most / 2
def first(k): r = max(old[k], key=lambda r: r["steady"]); return min(most(k), max((2 if k[1] == "ruby-bench" else 4) * r["total"], 55 * r["steady"] / 1000))
def show(k, r, was, what): print(f"{k[0]:14}{k[1]:12}{k[2]:20}{what:9}{was:10.4g} -> {r['steady']:10.4g} ms ({r['steady'] / was:5.2f}x)  {r['rounds']:6} rounds  warm {r['warm']:6.1f} of {r['total']:6.1f} s", flush=True)
if o.plan:
    for k in todo: r = min(old[k], key=lambda r: r["rounds"]); print(f"{k[0]:14}{k[1]:12}{k[2]:20}{r['steady']:10.4g} ms  {r['rounds']:6} rounds  warm {r['warm']:6.1f} of {r['total']:6.1f} s  next {first(k):.0f} s")
    print(f"{len(todo)} to run again, at least {sum(map(first, todo)) / 60:.0f} minutes, and {len(check)} to check, {sum(4 * old[k][0]['total'] for k in check) / 60:.0f} minutes"); raise SystemExit
def one(k, secs, what):
    d = dict(engine=k[0], suite=k[1], name=k[2], what=what, secs=secs, load=os.getloadavg()[0], **run(E[k[0]], k[1], k[2], secs, bench, repo, o.lib)); open(o.new, "a").write(json.dumps(d) + "\n"); new[k].append(d)
    if "steady" not in d: print("FAILED", *k, d["error"][-150:].replace("\n", " / "), flush=True)
    return d
for k in todo:
    if new[k] and new[k][-1].get("done"): continue
    was, secs = statistics.median(r["steady"] for r in old[k]), first(k)
    while True:
        r = one(k, secs, "again")
        if "steady" not in r: break
        show(k, r, was, "again"); agree = abs(r["steady"] / was - 1) <= 0.05
        if (agree and not early(r)) or secs >= most(k): open(o.new, "a").write(json.dumps(dict(r, done=True, settled=agree and not early(r))) + "\n"); break
        was, secs = r["steady"], min(most(k), secs * 3)
for k in check:
    if new[k]: continue
    r = one(k, 4 * max(r["total"] for r in old[k]), "check")
    if "steady" in r: show(k, r, statistics.median(r["steady"] for r in old[k]), "check")
