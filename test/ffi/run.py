#!/usr/bin/env python3
"""Tests FFI: basics.rb, which needs nothing but the C library, and optionally the specs of the ffi gem and the tests of Fiddle.

usage: run.py [--spec <checkout of the ffi gem, 1.17.4>] [--fiddle <test/fiddle of the Ruby 3.4 sources>] [--ruby] [-v]
--spec builds the C library of the specs with $CC (default: cc). --ruby runs them on the reference Ruby with its ffi gem instead of on Boule.
Instead of rspec and test-unit there are mini_rspec.rb and mini_test.rb. They are not all expected to pass; docs/status/standard-library.md has the numbers.
"""
import argparse, concurrent.futures as cf, os, pathlib, re, shlex, subprocess, sys
HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from common import ARTIFACTS, BOULE, RUBY

TIMEOUT = int(os.environ.get("TIMEOUT", 120)) # more for an emulator

ap = argparse.ArgumentParser()
ap.add_argument("--spec", type=pathlib.Path)
ap.add_argument("--fiddle", type=pathlib.Path)
ap.add_argument("--ruby", action="store_true")
ap.add_argument("-v", action="store_true", help="list what does not pass")
o = ap.parse_args()
# the reference Ruby needs its gems here
ruby = [a for a in (RUBY if o.ruby else BOULE) if a != "--disable-gems"]

failed = False
# once more with optimized code only, because other code keeps variables, and so objects, alive for longer than it has to
for env in {}, {"DOTNET_TieredCompilation": "0"}:
    basics = subprocess.run(ruby + [str(HERE / "basics.rb")], env=dict(os.environ, **env), capture_output=True, text=True, timeout=TIMEOUT)
    print(basics.stdout + basics.stderr, end="")
    failed |= basics.returncode != 0

def run_all(title, harness, files, env):
    """Runs each file in a process of its own and adds up the last lines. False if one did not get that far."""
    env = dict(os.environ, **env, **({"FFI_VERBOSE": "1"} if o.v else {}))

    def run(path):
        r = subprocess.run(ruby + [str(HERE / harness), str(path)], env=env, capture_output=True, text=True, timeout=TIMEOUT)
        return path.name, r.stdout, r.stderr

    total, finished = {}, True
    with cf.ThreadPoolExecutor(4) as pool:
        for name, text, err in pool.map(run, files):
            counts = re.search(r"^\S+: ok (\d+) fail (\d+) error (\d+) skip (\d+) load (\d+)$", text, re.M)
            if o.v:
                print(text, end="")
            if not counts:
                finished = False
                print(f"{name}: did not finish: {err.strip()[:200]}")
                continue
            for k, n in zip(("ok", "fail", "error", "skip", "load"), counts.groups()):
                total[k] = total.get(k, 0) + int(n)
    print(f"{title}:", ", ".join(f"{n} {k}" for k, n in total.items()))
    return finished

if o.spec:
    specs = (o.spec / "spec/ffi").resolve()
    out = ARTIFACTS / "ffi"
    out.mkdir(parents=True, exist_ok=True)
    library = out / ("libtest.dylib" if sys.platform == "darwin" else "libtest.so")
    sources = [p for p in sorted((specs / "fixtures").glob("*.c")) if p.name != "PipeHelperWindows.c"]
    subprocess.run(shlex.split(os.environ.get("CC", "cc")) + ["-shared", "-fPIC", "-w", "-o", str(library), *map(str, sources), "-lpthread", "-lm"], check=True)
    # these fork, compact CRuby's heap or need bigdecimal, which Boule does not have
    files = [p for p in sorted(specs.glob("*_spec.rb")) if p.stem not in ("fork_spec", "gc_compact_spec", "long_double_spec")]
    failed |= not run_all("ffi specs", "mini_rspec.rb", files, {"FFI_SPECS": str(specs), "FFI_TESTLIB": str(library)})
if o.fiddle:
    failed |= not run_all("Fiddle tests", "mini_test.rb", sorted(o.fiddle.resolve().glob("test_*.rb")), {})
sys.exit(failed)
