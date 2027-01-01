#!/usr/bin/env python3
"""Runs every snippet in cases.txt and cases/*.txt on Boule and on the reference Ruby and compares output line by line.
New ones go in a file for their subject, such as cases/range.txt, so that branches do not all change the end of cases.txt. Each needs a name of its own.
Code that all snippets of a file need goes in its first one, which is named "before each".
Snippets named uncaught* or stderr* must also write the same to standard error.
Those named debug* run with --debug.
Those named full_stdout* or full_stderr* run with that stream on a full disk (/dev/full, which macOS does not have), and the other one is compared.
Those named gem_* use gems that come with Ruby, which it does not find with --disable-gems.
Those named stdin* read on standard input what follows __END__. For all others it is empty.

usage: run.py [--again] [snippet name ...]
The exit code is 1 if a snippet differs. With --again those that differ get a second run, one at a time, which counts: a few depend on how busy the machine is.
"""
import concurrent.futures as cf, os, pathlib, re, subprocess, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import ARTIFACTS, BOULE, RUBY, snippets

cases = snippets()
out = ARTIFACTS / "differential"; out.mkdir(parents=True, exist_ok=True)
# a Mac has no /dev/full, and CRuby itself does not end in the other one there
not_here = ("full_", "socket_without_descriptors", "socket_unix_full") if sys.platform == "darwin" else ()
names = [a for a in sys.argv[1:] if a != "--again"]
selected = names or [name for name in cases if not name.startswith(not_here)]

def run(name):
    path = out / f"{name}.rb"; path.write_text(cases[name], encoding="utf8")
    streams = dict(stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    with open("/dev/full" if name.startswith("full_") else os.devnull, "w") as full:
        if name.startswith("full_"): streams[name.split("_")[1]] = full
        boule = BOULE + ["--debug"] if name.startswith("debug") else BOULE
        with_gems = name.startswith("gem_")
        ruby = [a for a in RUBY if a != "--disable-gems"] if with_gems else RUBY
        if not with_gems and "--disable-gems" in RUBY:  # without gems, Ruby also has none of the libraries that add to error messages
            boule = boule + ["--disable=did_you_mean,error_highlight,syntax_suggest"]
        stdin = cases[name].partition("\n__END__\n")[2] if name.startswith("stdin") else ""
        def result(c):
            try: return subprocess.run(c + [str(path)], **streams, input=stdin, encoding="utf8", errors="backslashreplace", timeout=60)
            except subprocess.TimeoutExpired: return subprocess.CompletedProcess(c, None, "", "no end after 60 s")
        want = result(ruby)
        if want.returncode is None:  # CRuby itself sometimes hangs for ever after a SystemStackError, if the stack ended within malloc
            want = result(ruby)
        return name, want, result(boule)

def compare(selected, workers):
    """Prints what differs, and returns the names."""
    failed, lines_ok, lines = [], 0, 0
    with cf.ThreadPoolExecutor(workers) as pool:
        for name, want, got in pool.map(run, selected):
            report = lambda r: (r.stdout or "") + (re.sub(r"\d+ levels", "N levels", r.stderr or "") if name.startswith(("uncaught", "stderr", "full")) else "")
            a, b = report(want).splitlines(), report(got).splitlines()
            status = lambda r: 128 - r.returncode if (r.returncode or 0) < 0 else r.returncode  # as a shell gives it for a signal
            same = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
            lines += len(a); lines_ok += same
            if None not in (want.returncode, got.returncode) and a == b and status(want) == status(got): continue
            failed.append(name)
            print(f"FAIL {name} {same}/{len(a)}  want {a[same:same+1]}  got {b[same:same+1]}  {(got.stderr or '').strip()[:200]!r}", flush=True)
    print(f"{len(selected) - len(failed)}/{len(selected)} snippets, {lines_ok}/{lines} lines", flush=True)
    return failed

failed = compare(selected, 4)
if failed and "--again" in sys.argv:
    print("again:")
    failed = compare(failed, 1)
sys.exit(1 if failed else 0)
