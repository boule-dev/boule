#!/usr/bin/env python3
"""Runs ruby/spec on Boule and on the reference Ruby.

The score is: examples passing on Boule / examples the reference Ruby passes with the same mini harness.

usage: run.py --spec <ruby/spec checkout> [language core/string library/stringio ...] [--exe] [-v] [--files] [--match <regex>] [--part 1/4]
The numbers in docs/status/compatibility.md use ruby/spec b53ba1e221b8cfeb047f15ef0e6f2bf58a149364.
"""
import argparse, collections, concurrent.futures as cf, os, pathlib, re, shutil, subprocess, sys, tempfile
HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from common import ARTIFACTS, BOULE, RUBY

ap = argparse.ArgumentParser(); ap.add_argument("--spec", required=True); ap.add_argument("dirs", nargs="*", default=["language"]); ap.add_argument("-v", action="store_true")
ap.add_argument("--files", action="store_true", help="failures per file"); ap.add_argument("--match", help="list failing examples in files matching this regex")
ap.add_argument("--exe", action="store_true", help="also run examples that start another Ruby, such as those in command_line")
ap.add_argument("--part", default="1/1", help="only a part of the files: 2/4 is the second of four")
o = ap.parse_args(); tree = ARTIFACTS / "spec"
if tree.exists(): shutil.rmtree(tree)
for d in ("language", "core", "library", "shared", "fixtures", "command_line"): shutil.copytree(pathlib.Path(o.spec) / d, tree / d)
shutil.copy(HERE / "mini_mspec.rb", tree / "spec_helper.rb"); (tree / "run").mkdir()
files = sorted(str(p.relative_to(tree).as_posix()) for d in (o.dirs or ["language"]) for p in (tree / d).rglob("*_spec.rb"))
part, parts = map(int, o.part.split("/")); files = files[part - 1::parts]
WINDOWS = os.name == "nt"
LIMIT = 60 if o.exe or WINDOWS else 15 # seconds
env = dict(os.environ, LC_ALL="C.UTF-8", DOTNET_GCHeapHardLimit="0x50000000")

class TemporaryDirectory(tempfile.TemporaryDirectory): # ignore_cleanup_errors is new in Python 3.10, and macOS has 3.9
    def cleanup(self):
        try: super().cleanup()
        except OSError: pass
    def __exit__(self, *_): self.cleanup()

def start(cmd, env):
    """What the program writes to its standard output and to the other one."""
    if not WINDOWS:
        try: r = subprocess.run(cmd, cwd=tree, env=env, capture_output=True, timeout=LIMIT, stdin=subprocess.DEVNULL); return r.stdout, r.stderr
        except subprocess.TimeoutExpired as e: return e.stdout or b"", b"timeout"
    # Python would wait for programs that this one has started, because they have the pipes too. Files are not waited for
    with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
        program = subprocess.Popen(cmd, cwd=tree, env=env, stdout=out, stderr=err, stdin=subprocess.DEVNULL, creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        try: program.wait(LIMIT)
        except subprocess.TimeoutExpired: subprocess.run(["taskkill", "/T", "/F", "/PID", str(program.pid)], capture_output=True); err.write(b"timeout")
        out.seek(0); err.seek(0)
        return out.read(), err.read()

def examples(cmd, script):
    env = dict(globals()["env"], SPEC_RUBY_EXE=" ".join(c for c in cmd if c != "run")) if o.exe else globals()["env"]
    with TemporaryDirectory(prefix="spec") as tmp:
        text, err = start(cmd + [script], dict(env, SPEC_TEMP_DIR=pathlib.Path(tmp).as_posix()))
    res = collections.defaultdict(list)
    for l in text.decode("utf8", "replace").splitlines():
        a = l.split("\t")
        if a[0] in ("PASS", "FAIL") and len(a) > 1: res[re.sub(r"#<(\w+):0x[^>]*>?", r"#<\1>", a[1])].append((a[0] == "PASS", a[2] if len(a) > 2 else ""))
    return res, err.decode("utf8", "replace")

GEMS = ("library/bigdecimal/", "library/logger/", "library/openstruct/") # come with Ruby as gems, which it does not find with --disable-gems

def run(f):
    script = f"run/{f.replace('/', '_')}"
    (tree / script).write_text(f'require_relative "../spec_helper"\nrequire_relative "../{f}"\n$stdout.print $out\n$stdout.flush\n')
    ruby = [a for a in RUBY if a != "--disable-gems"] if f.startswith(GEMS) else RUBY
    return f, examples([os.path.abspath(c) if os.path.exists(c) else c for c in ruby], script), examples([os.path.abspath(c) if os.path.exists(c) else c for c in BOULE], script)

groups, why, dead = collections.OrderedDict(), collections.Counter(), []
with cf.ThreadPoolExecutor(4) as pool:
    for f, (want, _), (got, err) in pool.map(run, files):
        g = groups.setdefault("/".join(f.split("/")[:2]) if f.startswith(("core", "library", "command_line")) else "language", [0, 0])
        for name, results in want.items():
            for i, (passed, _) in enumerate(results):
                if not passed: continue
                g[1] += 1; mine = got.get(name, [])
                if i < len(mine) and mine[i][0]: g[0] += 1
                else: why[re.sub(r"'[^']*'", "'_'", mine[i][1])[:120] if i < len(mine) else "<no result>"] += 1
        if o.files:
            n = sum(p for r in want.values() for p, _ in r); k = sum(1 for name, r in want.items() for i, (p, _) in enumerate(r) if p and i < len(got.get(name, [])) and got[name][i][0])
            if k < n: print(f"{n - k:5} of {n:4} fail  {f}")
        if o.match and re.search(o.match, f):
            for name, r in want.items():
                for i, (p, _) in enumerate(r):
                    mine = got.get(name, [])
                    if p and not (i < len(mine) and mine[i][0]): print(f"- {name}\n    {mine[i][1] if i < len(mine) else '<no result>'}")
        if want and not got: dead.append((f, err.strip()[:160].replace("\n", " / ")))
for k, (a, b) in groups.items(): print(f"{k:20} {a:5}/{b:5} {100*a/max(b,1):5.1f}%")
a, b = (sum(g[i] for g in groups.values()) for i in (0, 1)); print(f"{'TOTAL':20} {a:5}/{b:5} {100*a/max(b,1):5.1f}%")
if o.v:
    for m, c in why.most_common(30): print(f"{c:5} {m}")
    for f, e in dead: print("no output:", f, e)
