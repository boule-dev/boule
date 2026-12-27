#!/usr/bin/env python3
"""Runs every snippet in cases.txt on Boule and on the reference Ruby and compares output line by line.
Snippets named uncaught* or stderr* must also write the same to standard error.
Those named debug* run with --debug.
Those named full_stdout* or full_stderr* run with that stream on a full disk (/dev/full), and the other one is compared.
Those named gem_* use gems that come with Ruby, which it does not find with --disable-gems.
Those named stdin* read on standard input what follows __END__. For all others it is empty.

usage: run.py [snippet name ...]
"""
import concurrent.futures as cf, pathlib, re, subprocess, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import ARTIFACTS, BOULE, RUBY

cases, name = {}, None
for line in open(pathlib.Path(__file__).with_name("cases.txt"), encoding="utf8"):
    if line.startswith("### "):
        name = line[4:].strip(); cases[name] = ""
    else:
        cases[name] += line
out = ARTIFACTS / "differential"; out.mkdir(parents=True, exist_ok=True)
selected = sys.argv[1:] or list(cases)

def run(name):
    path = out / f"{name}.rb"; path.write_text(cases[name], encoding="utf8")
    streams = dict(stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    with open("/dev/full", "w") as full:
        if name.startswith("full_"): streams[name.split("_")[1]] = full
        boule = BOULE + ["--debug"] if name.startswith("debug") else BOULE
        ruby = [a for a in RUBY if a != "--disable-gems"] if name.startswith("gem_") else RUBY
        stdin = cases[name].partition("\n__END__\n")[2] if name.startswith("stdin") else ""
        return name, *(subprocess.run(c + [str(path)], **streams, input=stdin, encoding="utf8", errors="backslashreplace", timeout=60) for c in (ruby, boule))

passed = lines_ok = lines = 0
with cf.ThreadPoolExecutor(4) as pool:
    for name, want, got in pool.map(run, selected):
        report = lambda r: (r.stdout or "") + (re.sub(r"\d+ levels", "N levels", r.stderr or "") if name.startswith(("uncaught", "stderr", "full")) else "")
        a, b = report(want).splitlines(), report(got).splitlines()
        status = lambda r: 128 - r.returncode if r.returncode < 0 else r.returncode  # as a shell gives it for a signal
        same = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
        lines += len(a); lines_ok += same
        if a == b and status(want) == status(got):
            passed += 1; continue
        print(f"FAIL {name} {same}/{len(a)}  want {a[same:same+1]}  got {b[same:same+1]}  {(got.stderr or '').strip()[:200]!r}")
print(f"{passed}/{len(selected)} snippets, {lines_ok}/{lines} lines")
