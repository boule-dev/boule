#!/usr/bin/env python3
"""Runs the DLLs that earlier versions of Boule made (see save.py) on this one. They must still do the same.
If a runtime bug was fixed, so that the new output is right, --accept makes it the expected one. Check the difference.

usage: run.py [--accept] [snippet name ...]
"""
import difflib, re, sys, tarfile, tempfile, pathlib
from saved import HERE, build_runner, run, run_all

accept = "--accept" in sys.argv
selected = [a for a in sys.argv[1:] if a != "--accept"]
build_runner()
failed = ran = 0
for version in sorted(p.parent for p in HERE.glob("*/expected.txt")):
    expected = version / "expected.txt"
    want = {(how, name): out for how, name, out in re.findall(
        r"^### (\w+) (\S+)\n(.*?^exit code -?\d+\n)(?=### \w+ |\Z)", expected.read_text(encoding="utf8"), re.M | re.S)}
    jobs = [job for job in want if not selected or job[1] in selected]
    with tempfile.TemporaryDirectory() as work:
        with tarfile.open(version / "dlls.tar.gz") as tar:
            tar.extractall(work, filter="data")
        paths = [(how, pathlib.Path(work) / f"{name}.dll") for how, name in jobs]
        got = run_all(paths)
        # once more without others beside it: some use threads and clocks
        got = [result if result[0] == want[job] else run(*path) for job, path, result in zip(jobs, paths, got)]
    wrong = 0
    for job, (out, err) in zip(jobs, got):
        if out == want[job]:
            continue
        wrong += 1
        print(f"FAIL {version.name}: {job[1]} ({job[0]})")
        print("\n".join(difflib.unified_diff(want[job].splitlines(), out.splitlines(), "expected", "printed", lineterm="", n=1)))
        print(err.strip()[:300])
        want[job] = out
    if accept:
        expected.write_text("".join(f"### {how} {name}\n{out}" for (how, name), out in want.items()), encoding="utf8")
    failed += wrong
    print(f"{version.name}: {len(jobs) - wrong}/{len(jobs)} runs")
    ran += len(jobs)
if not ran:
    sys.exit("nothing to run")
sys.exit(failed > 0 and not accept)
