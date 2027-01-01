#!/usr/bin/env python3
"""Backtraces of code that .NET has optimised: the same as before. usage: run.py [random programs]  (set BOULE as in test/common.py)

hot.rb has the ways to fail that once went wrong. raises.rb raises in many ways, for StackWalk.cs, which has to find what .NET's StackTrace finds. With a number, also so many programs of random_traces.py."""
import difflib, os, pathlib, re, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE

HERE = pathlib.Path(__file__).resolve().parent
# Optimises after a few calls, and always with a profile. Otherwise each case would need seconds.
SOON = {"DOTNET_TieredPGO_InstrumentOnlyHotCode": "0", "DOTNET_TC_CallCountingDelayMs": "0"}
failed = 0


def differences(r):
    """What StackWalk found that StackTrace did not, with BOULE_STACK=check."""
    lines = [x for x in r.stderr.splitlines() if x.startswith("BOULE_STACK:")]
    # A raise in the handler of a catch: the same method at another place
    same = re.compile(r"BOULE_STACK: (\S+)\+\d+ \(IL -?\d+\) instead of \1\+\d+ \(IL -?\d+\) after \S*RT\.BadRegexp")
    return [x for x in lines if "no frame" in x or " instead of " in x and not same.match(x)]


def check(name, command, **env):
    global failed
    r = subprocess.run(command, env={**os.environ, **SOON, **env}, capture_output=True, text=True)
    last = r.stdout.rstrip().rpartition("\n")[2]
    ok = r.returncode == 0 and last.startswith("0 of ") and not differences(r)
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else f"\n{r.stdout}{r.stderr}"), flush=True)


def same_stacks(name, program):
    """StackWalk gives the same as StackTrace, each time (check) and once it trusts what it knows (1)."""
    global failed
    runs = {}
    for option in ("0", "1", "check"):
        runs[option] = subprocess.run([*BOULE, program], env={**os.environ, **SOON, "BOULE_STACK": option}, capture_output=True, text=True)
    wrong = differences(runs["check"])
    usual = runs["0"]
    ok = usual.returncode == 0 and usual.stdout and not wrong and all(r.returncode == 0 and r.stdout == usual.stdout for r in runs.values())
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name, flush=True)
    if not ok:
        print("\n".join(wrong))
        for option, r in runs.items():
            print(f"BOULE_STACK={option}: {r.returncode}\n{r.stderr}", *difflib.unified_diff(usual.stdout.splitlines(), r.stdout.splitlines(), lineterm="", n=0), sep="\n")


def without_eval(source):
    """hot.rb with the methods written out, so that they are in the DLL."""
    head, cases, tail = re.fullmatch(r"(.*)CASES = <<'EOS'\n(.*?)\nEOS\n(.*)", source, re.S).groups()
    codes = [c for c in cases.split("\n\n") if not re.search(r"\beval|binding", c)]
    methods = "".join(f"def case{i}(o, b, x)\n  1\n  {c}\n  2\nend\n" for i, c in enumerate(codes))
    blocks = ",\n".join(f"  proc {{ case{i}(O, B1, nil) }}" for i in range(len(codes)))
    tail, n = re.subn(r"BLOCKS = .*?\n}\n", lambda _: f"{methods}BLOCKS = [\n{blocks}\n]\n", tail, flags=re.S)
    assert n == 1
    return head + "CASES = <<'EOS'\n" + "\n\n".join(codes) + "\nEOS\n" + tail


with tempfile.TemporaryDirectory() as t:
    hot = HERE / "hot.rb"
    check("source", [*BOULE, hot])
    check("source, in a Fiber", [*BOULE, hot], HOT_FIBER="1")
    check("stacks", [*BOULE, hot], BOULE_STACK="check")
    check("stacks, in a Fiber", [*BOULE, hot], HOT_FIBER="1", BOULE_STACK="check")
    same_stacks("raises", HERE / "raises.rb")
    # the main program is not saved, because it uses TOPLEVEL_BINDING
    outer, cache = pathlib.Path(t) / "outer.rb", pathlib.Path(t) / "cache"
    outer.write_text(f"load {str(hot)!r}\n")
    cache.mkdir()
    for name in ("compiled", "from the cache"):
        check(f"loaded, {name}", [*BOULE, outer], BOULE_CACHE=str(cache))
    check("loaded, from the cache, in a Fiber", [*BOULE, outer], BOULE_CACHE=str(cache), HOT_FIBER="1")
    if BOULE[-1] == "run":
        dll = pathlib.Path(t) / "hot.dll"
        source = pathlib.Path(t) / "hot.rb"
        source.write_text(without_eval(hot.read_text()))
        subprocess.run([*BOULE[:-1], "build", source, "-o", dll], check=True, stdout=subprocess.DEVNULL)
        check("DLL", [*BOULE, dll])
        check("DLL, in a Fiber", [*BOULE, dll], HOT_FIBER="1")
    for seed in range(int(sys.argv[1]) if len(sys.argv) > 1 else 0):
        program = pathlib.Path(t) / f"random{seed}.rb"
        program.write_text(subprocess.run([sys.executable, HERE / "random_traces.py", str(seed)], check=True, capture_output=True, text=True).stdout)
        check(f"random program {seed}", [*BOULE, program])
        check(f"random program {seed}, in a Fiber", [*BOULE, program], HOT_FIBER="1")
sys.exit(failed > 0)
