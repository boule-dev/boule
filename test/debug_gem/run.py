#!/usr/bin/env python3
"""Runs snippets under the gem debug, on Boule and on the reference Ruby, and compares what the debugger shows. It uses the gem that the reference Ruby comes with.

usage: run.py [name ...]

A snippet in cases.txt begins with ### and its name. Lines with #> are what is typed into the debugger, which `rdbg` would start. After `###!` the program
loads the debugger itself.
"""
import concurrent.futures as cf, difflib, os, pathlib, re, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, RUBY

LIMIT = 60 # seconds
FIND = 'spec = Gem::Specification.find_by_name("debug"); puts spec.full_gem_path, spec.version, spec.extension_dir'
ENV = {**os.environ, "NO_COLOR": "1", "RUBY_DEBUG_NO_RELINE": "1", "LC_ALL": "C.UTF-8", "HOME": "/nonexistent"}

def cases():
    found = {}
    for line in open(pathlib.Path(__file__).parent / "cases.txt", encoding="utf8"):
        if line.startswith("###"):
            name = line.lstrip("#! ").strip()
            typed, code = [], []
            found[name] = (line.startswith("###!"), typed, code)
        elif line.startswith("#>"):
            typed.append(line[2:].strip() + "\n")
        else:
            code.append(line)
    return found

def plain(text):
    text = re.sub(r"0x[0-9a-f]{8,}", "0x", text)
    text = re.sub(r"^DEBUGGER: can not load newer irb.*\n", "", text, flags=re.M) # the reference Ruby has one
    # CRuby has no place for some of its own methods, and Boule has that of the caller
    return re.sub(r"^((?:=>|  )#\d+\t\[C\] .* at ).*", r"\1", text, flags=re.M)

def run(command, directory, name, loads, typed, code):
    path = pathlib.Path(directory, name + ".rb")
    path.write_text("".join(code), encoding="utf8")
    try:
        done = subprocess.run([*command, *([] if loads else ["-rdebug/start"]), path], input="".join(typed).encode(), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              timeout=LIMIT, env=ENV, cwd=directory)
    except subprocess.TimeoutExpired as e:
        return (e.stdout or b"").decode("utf8", "backslashreplace") + "\ntimeout"
    return plain(done.stdout.decode("utf8", "backslashreplace")) + f"\nexit code {done.returncode}\n"

ruby = [x for x in RUBY if x != "--disable-gems"]
gem, version, extension = subprocess.run([*ruby, "-e", FIND], capture_output=True, text=True, check=True).stdout.split()
found = cases()
chosen = sys.argv[1:] or list(found)
with tempfile.TemporaryDirectory() as directory, cf.ThreadPoolExecutor(min(4, os.cpu_count())) as pool:
    # all but the first few get the gem's files from here, which are compiled in another way than without a cache
    cache = pathlib.Path(directory, "cache")
    cache.mkdir()
    ENV["BOULE_CACHE"] = str(cache)
    def both(name):
        reference = run([*ruby, "-I", extension, "-I", gem + "/lib"], directory, name, *found[name])
        return reference, run([*BOULE, "-I", gem + "/lib"], directory, name, *found[name])
    failed = 0
    for name, (want, got) in zip(chosen, pool.map(both, chosen)):
        if want == got:
            print(f"ok   {name}")
            continue
        failed += 1
        print(f"FAIL {name}")
        print("\n".join(difflib.unified_diff(want.splitlines(), got.splitlines(), "ruby", "boule", lineterm="")))
print(f"{len(chosen) - failed} of {len(chosen)} the same, with debug {version}")
sys.exit(failed > 0)
