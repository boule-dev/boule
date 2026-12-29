#!/usr/bin/env python3
"""Tests the tool of the build that unpacks the gems of the standard library (eng/gems), with small gems made here. Needs no network, but a build."""
import gzip, hashlib, io, json, os, pathlib, subprocess, sys, tarfile, tempfile
ROOT = pathlib.Path(__file__).resolve().parents[2]
TOOL = max(ROOT.glob("eng/gems/bin/*/net11.0/Gems.dll"), key=lambda x: x.stat().st_mtime)
OFFLINE = {**os.environ, **dict.fromkeys(["https_proxy", "HTTPS_PROXY"], "http://127.0.0.1:9")}
PATCH = "--- a/pen.rb\n+++ b/pen.rb\n@@ -1,2 +1,3 @@\n+# changed\n a = 1\n-b = 2\n+b = 3\n@@ -4 +5 @@\n-d = 4\n+d = 5\n"
FILES = {"lib/pen.rb": "a = 1\nb = 2\nc = 3\nd = 4\n", "lib/pen/jruby.rb": "", "lib/pen/data.bin": "", "test/pen.rb": "", "COPYING": "free\n", "PSFL": "free, too\n", "ext/x/LICENSE": ""}
failed = 0


def tar(files):
    out = io.BytesIO()
    with tarfile.open(fileobj=out, mode="w") as archive:
        for name, content in files.items():
            info = tarfile.TarInfo(name)
            info.size = len(content)
            archive.addfile(info, io.BytesIO(content))
    return out.getvalue()


def check(name, files=FILES, patch=PATCH, wants=None, error=None, cached=True, ink={}, **entry):
    """Runs the tool on one gem. `wants` are the files that it has to write, `error` is a part of its message."""
    global failed
    with tempfile.TemporaryDirectory() as directory:
        source, cache, output = (pathlib.Path(directory, x) for x in ("source", "cache", "output"))
        (source / "patches").mkdir(parents=True)
        cache.mkdir()
        gem = tar({"data.tar.gz": gzip.compress(tar({k: v.encode() for k, v in files.items()}))})
        if cached:
            (cache / "pen-1.0.gem").write_bytes(gem)
        installed = ink.get("kind") == "installed" # with the same files
        if installed:
            (cache / "ink-2.0.gem").write_bytes(gem)
            ink = {**ink, "sha256": hashlib.sha256(gem).hexdigest()}
        gems = [{"name": "pen", "version": "1.0", "kind": "default", "sha256": hashlib.sha256(gem).hexdigest(), **entry}, {"name": "ink", "version": "2.0", "kind": "bundled", **ink}]
        (source / "gems.json").write_text(json.dumps(gems))
        if patch:
            (source / "patches/pen.patch").write_text(patch)
        for _ in range(2): # the second time there is nothing to do
            run = subprocess.run(["dotnet", TOOL, source, cache, output], capture_output=True, text=True, env=OFFLINE)
        found = {str(x.relative_to(output)): x.read_text() for x in output.rglob("*") if x.is_file() and x.name not in ("stamp", "gem_versions.rb")} if wants else None
        versions = (output / "rubylib/boule/gem_versions.rb").read_text() if wants else ""
        listed = ('{ "pen" => "1.0" }', "%w[]") if installed else ('{ "pen" => "1.0", "ink" => "2.0" }', "%w[ink]")
        ok = found == wants and (not wants or f"GEM_VERSIONS = {listed[0]}" in versions and f"BUNDLED_GEMS = {listed[1]}" in versions) and run.returncode == bool(error) and (error or "") in run.stderr
        failed += not ok
        print("ok  " if ok else "FAIL", name, "" if ok else f"\n{run.stdout}{run.stderr}{found}")


changed = {"rubylib/pen.rb": "# changed\na = 1\nb = 3\nc = 3\nd = 5\n", "licenses/pen/COPYING": "free\n", "licenses/pen/PSFL": "free, too\n"}
check("files, licence, patch", wants=changed, without=r"^pen/jruby\.rb$")
check("without a patch", patch=None, wants={**changed, "rubylib/pen.rb": FILES["lib/pen.rb"], "rubylib/pen/jruby.rb": ""})
check("patch that does not fit", patch=PATCH.replace("-d = 4", "-d = 6"), error="does not fit lib/pen.rb at line 4")
check("patch for a file that is not there", patch=PATCH.replace("pen.rb", "pan.rb"), error="has no lib/pan.rb")
check("patch that ends too early", patch=PATCH[:-8], error="ends too early")
own = {f"bundled/gems/ink-2.0/{x}": FILES[x] for x in ("lib/pen.rb", "lib/pen/jruby.rb", "lib/pen/data.bin")} | {f"licenses/ink/{x}": FILES[x] for x in ("COPYING", "PSFL")}
check("a gem that counts as installed", patch=None, wants=changed | {"rubylib/pen.rb": FILES["lib/pen.rb"], "rubylib/pen/jruby.rb": "", **own, "bundled/gems/ink-2.0/exe/ink": "1\n", "bundled/gems/ink-2.0/bin/blot": "2\n"},
      files=FILES | {"exe/ink": "1\n", "bin/blot": "2\n", "bin/setup": "3\n"}, ink={"kind": "installed", "programs": ["blot"]})
check("nothing to leave out", without="^nothing", error='nothing that matches "without"')
check("unknown kind", kind="other", error="unknown kind: other")
check("file outside the gem", files={**FILES, "lib/../../x.rb": ""}, error="outside its directory")
check("no network, and another gem in the cache", sha256="0" * 64, error="Without a network, put these files into")
check("no network", cached=False, error="cache: ink-2.0.gem pen-1.0.gem", ink={"sha256": "0" * 64})
sys.exit(failed > 0)
