#!/usr/bin/env python3
"""Runs every benchmark on every implementation, each in a process of its own.
usage: bench.py engines.json out.jsonl [--suite REGEX] [--name REGEX] [--engine REGEX] [--seconds N] [--rounds N]
engines.json: {"name": {"cmd": [...], "env": {...}, "seconds": factor}}. Runs that out.jsonl already has are skipped, so a stopped run can go on."""
import argparse, json, os, pathlib, re, signal, subprocess, time
HERE = pathlib.Path(__file__).resolve().parent
MACRO = {"optcarrot": 0, "lee": 0, "rubykon": 0, "nbody": 0, "binarytrees": 0, "fannkuchredux": 0, "blurhash": 0, "protoboeuf": 0, "protoboeuf-encode": 0, "ruby-json": 0, "etanni": 0, "psych-load": 0,
         "liquid-render": 0, "liquid-compile": 0, "erubi": 0, "mail": 0, "chunky-png": 0, "tinygql": 0, "rubyboy": 0, "hexapdf": 0,
         "nqueens.rb": 0, "sudoku.rb": 0, "splay.rb": 0, "matmul.rb": 0, "gcbench.rb": 0, "fib.rb": 0}
def cases(bench, repo):
    for s in ("language", "collections", "regex"):
        for n in re.findall(r'^bm\("(\w+)"', (repo / f"bench/{s}.rb").read_text(), re.M): yield s, n
    for k in ("fib", "alloc"):
        for n in (1, 2, 4, 8): yield "threads", f"{k}_threads_{n}"
    for m in MACRO: yield "ruby-bench", m
def script(suite, name, bench, repo):
    if suite == "ruby-bench": return bench / "benchmarks" / (name if name.endswith(".rb") else f"{name}/benchmark.rb")
    if suite == "threads": return HERE / "threads.rb"
    p = HERE / "cases" / f"{suite}.rb"
    if not p.exists():
        p.parent.mkdir(exist_ok=True); text = (repo / f"bench/{suite}.rb").read_text()
        text = re.sub(r"\Adef bm\(name\);.*\n", "", text) if suite != "language" else re.sub(r"\Adef bm\(name, n = 60\)\n.*?^end\n", "", text, flags=re.S | re.M)
        assert "def bm" not in text; p.write_text(text)
    return p
def run(e, suite, name, secs, bench, repo, lib):
    env = dict(os.environ, LC_ALL="C.UTF-8", VM_SECONDS=str(secs), VM_BENCH=name, RUBYLIB=lib, **e.get("env", {}))
    for k in ("JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "GEM_HOME", "GEM_PATH", "RUBYOPT"): env.pop(k, None)
    limit = secs * 5 + 60; t = time.perf_counter()
    p = subprocess.Popen(e["cmd"] + ["-r", str(HERE / "harness.rb"), str(script(suite, name, bench, repo))], env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, start_new_session=True, cwd="/tmp")
    signal.signal(signal.SIGALRM, lambda *_: os.killpg(p.pid, signal.SIGKILL)); signal.alarm(int(limit))
    out = p.stdout.read(); _, st, ru = os.wait4(p.pid, 0); signal.alarm(0); p.returncode = os.waitstatus_to_exitcode(st)
    r = {"wall": time.perf_counter() - t, "cpu": ru.ru_utime + ru.ru_stime, "rss_mb": ru.ru_maxrss / 1024, "exit": p.returncode}
    m = re.search(rb"^VM_RESULT (.*)$", out, re.M)
    if m: r.update(json.loads(m[1]))
    if not m or p.returncode: r["error"] = out.decode("utf8", "replace")[-600:]
    return r
if __name__ == "__main__":
    a = argparse.ArgumentParser(); a.add_argument("engines"); a.add_argument("out"); a.add_argument("--bench", required=True); a.add_argument("--repo", required=True); a.add_argument("--lib", default="")
    a.add_argument("--suite", default="."); a.add_argument("--name", default="."); a.add_argument("--engine", default="."); a.add_argument("--seconds", type=float, default=8); a.add_argument("--rounds", type=int, default=1); a.add_argument("--programs", type=float, default=3, help="how many times --seconds for ruby-bench")
    o = a.parse_args(); E = json.load(open(o.engines)); bench, repo = pathlib.Path(o.bench).resolve(), pathlib.Path(o.repo).resolve()
    done = {(d["engine"], d["suite"], d["name"], d["round"]) for d in map(json.loads, open(o.out))} if os.path.exists(o.out) else set()
    for r in range(o.rounds):
        for suite, name in cases(bench, repo):
            if not re.search(o.suite, suite) or not re.search(o.name, name): continue
            for k, e in E.items():
                if not re.search(o.engine, k) or (k, suite, name, r) in done: continue
                secs = o.seconds * e.get("seconds", 1) * (o.programs if suite == "ruby-bench" else 1)
                d = dict(engine=k, suite=suite, name=name, round=r, load=os.getloadavg()[0], **run(e, suite, name, secs, bench, repo, o.lib))
                open(o.out, "a").write(json.dumps(d) + "\n")
                print(f"{suite:12}{name:20}{k:16}", f"steady {d['steady']:10.3f} ms  best {d['best']:10.3f}  first {d['first']:10.3f}  warm {d['warm']:5.1f}s  rss {d['rss_mb']:.0f}" if "steady" in d else "FAILED " + d["error"][-150:].replace("\n", " / "), flush=True)
