#!/usr/bin/env python3
"""Whole-process time and memory of small programs. usage: startup.py engines.json out.json [rounds]"""
import json, os, pathlib, statistics, subprocess, sys, tempfile, time
HERE = pathlib.Path(__file__).resolve().parent; E = json.load(open(sys.argv[1])); N = int(sys.argv[3]) if len(sys.argv) > 3 else 15
E = {k: e for k, e in E.items() if not k.endswith("noindy")}; res = {}
for k in list(E):
    if k.startswith("cruby"): E[k + " --disable-gems"] = dict(E[k], cmd=E[k]["cmd"] + ["--disable-gems"])
    if k.startswith("boule"): E[k + " cached"] = dict(E[k], env={"BOULE_CACHE": tempfile.mkdtemp()}); E[k] = dict(E[k], env={"BOULE_CACHE": "off"})
def once(e, f):
    env = dict(os.environ, LC_ALL="C.UTF-8", **e.get("env", {})); [env.pop(k, None) for k in ("JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "RUBYLIB", "RUBYOPT", "GEM_HOME", "GEM_PATH")]
    t = time.perf_counter(); p = subprocess.Popen(e["cmd"] + [str(f)], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    out = p.stdout.read(); err = p.stderr.read(); _, st, ru = os.wait4(p.pid, 0); p.returncode = os.waitstatus_to_exitcode(st)
    return (time.perf_counter() - t) * 1000, (ru.ru_utime + ru.ru_stime) * 1000, ru.ru_maxrss / 1024, p.returncode, out, err
for name in ("hello", "large", "stdlib"):
    f = HERE / "startup" / f"{name}.rb"; ref = None; R = {k: [] for k in E}
    for i in range(N + 1):
        for k, e in E.items():
            r = once(e, f); ref = ref or r[4]
            if i == 0 and (r[3] or r[4] != ref): print(f"  {name} {k}: exit {r[3]}, output {'same' if r[4] == ref else 'DIFFERS'} {r[5][-200:]}")
            if i: R[k].append(r[:3])
    for k, l in R.items():
        m = [statistics.median(x[j] for x in l) for j in range(3)]; res[f"{name}|{k}"] = m; print(f"{name:8}{k:28} wall {m[0]:7.0f} ms  cpu {m[1]:7.0f} ms  rss {m[2]:5.0f} MB", flush=True)
json.dump(res, open(sys.argv[2], "w"), indent=1)
