#!/usr/bin/env python3
"""Differential fuzzing of Boule.Loupe against the reference Ruby (Onigmo).

usage: run.py [--seeds 11,12,13,14] [--patterns 2000] [--engine onig|auto|nb] [--tier N] [--remember] [--nested]
  --tier 1 compiles every pattern to IL at once; a huge value keeps everything in the interpreter.
  --remember remembers what was tried from the first step on, as it otherwise does in a long match (only without IL).
  --nested makes patterns with many loops and lookarounds inside each other.
"""
import argparse, concurrent.futures as cf, os, pathlib, subprocess, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import ARTIFACTS, BOULE, RUBY
from patterns import generate, generate_nested

ap = argparse.ArgumentParser(); ap.add_argument("--seeds", default="11,12,13,14"); ap.add_argument("--patterns", type=int, default=2000)
ap.add_argument("--engine", default="onig"); ap.add_argument("--tier", default="200"); ap.add_argument("--remember", action="store_true"); ap.add_argument("--nested", action="store_true"); ap.add_argument("--show", type=int, default=10)
o = ap.parse_args(); seeds = [int(s) for s in o.seeds.split(",")]
out = ARTIFACTS / "fuzz"; out.mkdir(parents=True, exist_ok=True)
env = dict(os.environ, BOULE_REGEX_ENGINE=o.engine, BOULE_REGEX_TIER=o.tier, BOULE_REGEX_REMEMBER="1" if o.remember else "0")
name = lambda s: f"nested-{s}" if o.nested else str(s)
programs = {}
for s in seeds:
    programs[s] = (generate_nested if o.nested else generate)(s, o.patterns); (out / f"{name(s)}.rb").write_text(programs[s], encoding="utf8")

def run(s):
    path = str(out / f"{name(s)}.rb")
    return s, *(subprocess.run(c + [path], capture_output=True, text=True, env=env, timeout=300).stdout.splitlines() for c in (RUBY, BOULE))

ok = total = pok = ptotal = shown = 0
with cf.ThreadPoolExecutor(4) as pool:
    for s, want, got in pool.map(run, seeds):
        patterns = programs[s].split("P = [\n")[1].split("\n]\n")[0].split("\n")
        got += [""] * (len(want) - len(got))
        for a, b, p in zip(want, got, patterns):
            x, y = a.split(" "), b.split(" "); y += [None] * (len(x) - len(y))
            ptotal += 1; pok += a == b; total += len(x) - 1; ok += sum(u == v for u, v in zip(x[1:], y[1:]))
            if a != b and shown < o.show:
                shown += 1; k = next(i for i, (u, v) in enumerate(zip(x, y)) if u != v)
                print(f"DIFF seed {s} {p} subject {k-1}: want {x[k]} got {y[k]}")
print(f"{pok}/{ptotal} patterns, {ok}/{total} matches ({100*ok/total:.2f}%)")
