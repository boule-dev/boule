#!/usr/bin/env python3
"""The compile cache, BOULE_CACHE: what a run leaves there, and that the next run uses it. usage: run.py  (set BOULE as in test/common.py)"""
import os, pathlib, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE

failed = 0


def check(name, ok, got=""):
    global failed
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else f": {got}"))


def files(directory):
    return {f.name: (f.stat().st_mtime_ns, f.stat().st_ino, f.stat().st_size) for f in directory.iterdir()}


with tempfile.TemporaryDirectory() as t:
    t = pathlib.Path(t)

    def twice(name, source, want):
        """Runs a program twice with a cache of its own. Gives the files after each run and what BOULE_TIME says of each."""
        script, cache = t / f"{name}.rb", t / name
        cache.mkdir()
        script.write_text(source)
        runs = []
        for _ in range(2):
            env = {**os.environ, "BOULE_CACHE": str(cache), "BOULE_TIME": "1"}
            r = subprocess.run([*BOULE, str(script)], env=env, capture_output=True, text=True)
            check(f"{name}: output", (r.returncode, r.stdout) == (0, want), r.stdout + r.stderr)
            runs.append((files(cache), "cache hit" in r.stderr))
        check(f"{name}: no temporary files", not any(f.endswith(".tmp") for f in runs[1][0]), list(runs[1][0]))
        check(f"{name}: the second run writes nothing", runs[0][0] == runs[1][0], runs)
        return runs

    runs = twice("plain", "def m(x) = x + 1\nputs m(1)\n", "2\n")
    check("plain: compiled, then from the cache", [hit for _, hit in runs] == [False, True], runs)

    # binding needs the compiler's scopes, which a DLL cannot hold
    runs = twice("binding", "x = 1\nputs binding.local_variable_get(:x)\n", "1\n")
    check("binding: never from the cache", not any(hit for _, hit in runs), runs)

    # one of them can be saved, the other cannot
    (t / "other.rb").write_text("def other = eval('1 + 1')\n")
    runs = twice("requires", "require_relative 'other'\nputs other\n", "2\n")
    check("requires: the main file from the cache", runs[1][1], runs)

sys.exit(failed > 0)
