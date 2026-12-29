#!/usr/bin/env python3
"""Runs ruby/spec on one implementation with Boule's small harness and keeps every example.
usage: spec.py engines.json ENGINE out.json --spec DIR --repo DIR [--jobs N] [--timeout S] [dirs...]   (default: core language library command_line)
spec.py --report ruby.json other.json...   counts against the examples that the first one passes, as test/spec/run.py does
Not as in run.py: results are written one by one, specs of bundled gems run with gems, and two helpers that mini_mspec.rb lacks are here."""
import argparse, collections, concurrent.futures as cf, json, os, pathlib, re, shutil, signal, subprocess, sys, tempfile, time
# come with Ruby as gems, which it does not find with --disable-gems
GEMS = tuple(f"library/{g}/" for g in "bigdecimal logger openstruct matrix net-ftp csv syslog prime getoptlong base64 observer abbrev fiddle mutex_m nkf drb rinda bigmath pstore".split())
# Each result is written at once, so that an example which hangs only takes the ones after it in its file. The rest is what mini_mspec.rb does not have.
PRELUDE = '''$out = $stdout.dup; $out.sync = true
TIME_TOLERANCE = 20.0 unless defined?(TIME_TOLERANCE)
class Object
  def version_is(v, *r); m = r.any? { |x| __vin(x, v.to_s) }; return m unless block_given?; yield if m; end
  def quarantine!; end
end
'''
def report(files):
    R = {pathlib.Path(f).stem: json.load(open(f)) for f in files}; base, *others = R
    def by(ex):
        d = collections.defaultdict(list)
        for n, p, m in ex: d[n].append((p, m))
        return d
    tot = {k: collections.OrderedDict() for k in others}; why = {k: collections.Counter() for k in others}
    for f, w in R[base].items():
        want = by(w["examples"]); parts = f.split("/"); keys = ["bundled gems", "/".join(parts[:2])] if f.startswith(GEMS) else [parts[0], "/".join(parts[:2])] if parts[0] in ("core", "library") else parts[:1]
        for k in others:
            r = R[k].get(f, {"examples": [], "end": "not run"}); got = by(r["examples"])
            for n, l in want.items():
                for i, (p, _) in enumerate(l):
                    if not p: continue
                    mine = got.get(n, []); ok = i < len(mine) and mine[i][0]
                    for g in keys: c = tot[k].setdefault(g, [0, 0]); c[0] += ok; c[1] += 1
                    if not ok: why[k][re.sub(r"'[^']*'", "'_'", mine[i][1])[:100] if i < len(mine) else f"<no result: {r['end']}>"] += 1
    print(f"{'':28}" + "".join(f"{k:>24}" for k in others))
    for g in sorted(tot[others[0]], key=lambda g: ("/" in g, g)): print(f"{g:28}" + "".join(f"{tot[k][g][0]:>10}/{tot[k][g][1]:<5}{100 * tot[k][g][0] / tot[k][g][1]:6.1f}% " for k in others))
    for k in others: print(f"\n{k}: most common reasons"); [print(f"{c:6} {m}") for m, c in why[k].most_common(25)]
if sys.argv[1:2] == ["--report"]: sys.exit(report(sys.argv[2:]))
a = argparse.ArgumentParser(); a.add_argument("engines"); a.add_argument("engine"); a.add_argument("out"); a.add_argument("--spec", required=True); a.add_argument("--repo", required=True)
a.add_argument("--jobs", type=int, default=4); a.add_argument("--timeout", type=float, default=60); a.add_argument("dirs", nargs="*")
o = a.parse_args(); e = json.load(open(o.engines))[o.engine]; tree = pathlib.Path(tempfile.mkdtemp(prefix="vmspec-"))
for d in ("language", "core", "library", "shared", "fixtures", "command_line"): shutil.copytree(pathlib.Path(o.spec) / d, tree / d)
shutil.copy(pathlib.Path(o.repo) / "test/spec/mini_mspec.rb", tree / "spec_helper.rb"); (tree / "prelude.rb").write_text(PRELUDE); (tree / "run").mkdir()
files = sorted(str(p.relative_to(tree)) for d in (o.dirs or ["core", "language", "library", "command_line"]) for p in (tree / d).rglob("*_spec.rb"))
base = dict(os.environ, LC_ALL="C.UTF-8", BOULE_CACHE="off", DOTNET_GCHeapHardLimit="0x50000000", **e.get("env", {}))
for k in ("JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "GEM_HOME", "GEM_PATH", "RUBYOPT", "RUBYLIB"): base.pop(k, None)
def run(f):
    s = f"run/{f.replace('/', '_')}"; (tree / s).write_text(f'require_relative "../spec_helper"\nrequire_relative "../prelude"\nrequire_relative "../{f}"\n')
    cmd = e["cmd"] + ([] if f.startswith(GEMS) or "run" in e["cmd"] else ["--disable-gems"]); t = time.time()
    with tempfile.TemporaryDirectory(prefix="spec", ignore_cleanup_errors=True) as tmp:
        env = dict(base, SPEC_TEMP_DIR=tmp)
        if f.startswith("command_line"): env["SPEC_RUBY_EXE"] = " ".join(c for c in cmd if c != "run")
        p = subprocess.Popen(cmd + [s], cwd=tree, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE, start_new_session=True)
        try: out, err = p.communicate(timeout=o.timeout); end = "ok" if p.returncode == 0 else f"exit {p.returncode}"
        except subprocess.TimeoutExpired:
            end = "timeout"
            try: os.killpg(p.pid, signal.SIGKILL)
            except ProcessLookupError: pass
            try: out, err = p.communicate(timeout=5)
            except subprocess.TimeoutExpired: out, err = b"", b""
    ex = []
    for l in out.decode("utf8", "replace").splitlines():
        c = l.split("\t")
        if c[0] in ("PASS", "FAIL") and len(c) > 1: ex.append([re.sub(r"#<(\w+):0x[^>]*>?", r"#<\1>", c[1]), c[0] == "PASS", c[2] if len(c) > 2 else ""])
    return f, {"end": end, "seconds": round(time.time() - t, 2), "err": err.decode("utf8", "replace")[:300], "examples": ex}
try:
    with cf.ThreadPoolExecutor(o.jobs) as pool: R = dict(pool.map(run, files))
finally: shutil.rmtree(tree, ignore_errors=True)
json.dump(R, open(o.out, "w")); n = [x for r in R.values() for x in r["examples"]]
print(o.engine, len(files), "files", sum(x[1] for x in n), "passed of", len(n), "run;", collections.Counter(r["end"] for r in R.values()).most_common(6))
