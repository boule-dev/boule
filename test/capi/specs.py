#!/usr/bin/env python3
"""
Runs ruby/spec's examples of the C API (optional/capi) on Boule and on the reference Ruby. usage: specs.py --spec <ruby/spec checkout> [--il] [array string ...]

An example counts if the reference Ruby passes it. Those that Boule fails have to be those of specs.txt, which says why. The extensions are compiled to machine
code, or with --il to IL. Functions that Boule lacks become ones that raise an error, so that the other examples of a file run. RUBY, BOULE and RILICA are as in
extension/run.py; --spec takes the version of ruby/spec that test/spec/run.py names.
"""
import argparse, collections, concurrent.futures, os, pathlib, re, shutil, subprocess, sys, tempfile
HERE = pathlib.Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent), str(HERE / "extension")]
from common import BOULE, RUBY
import run as extensions

FLAGS = ["-w", "-O1", "-fPIC", "-Wno-implicit-function-declaration", "-Wno-int-conversion", "-Wno-incompatible-pointer-types"]
HELPER = """require_relative '../../spec_helper'
def object_path = ENV["CAPI_DIR"]
def compile_extension(name) = nil
def load_extension(name) = "#{object_path}/#{name}_spec".tap { require it }
CAPI_SIZEOF_LONG = [0].pack('l!').size
"""


def shell(*command):
    return subprocess.run([str(c) for c in command], capture_output=True, text=True)


def raising(names, file):
    """A C file with these functions, for what Boule does not have."""
    file.write_text("void rb_raise(unsigned long, const char *, ...); extern unsigned long rb_eNotImpError;\n"
        + "".join(f'long {n}(void) {{ rb_raise(rb_eNotImpError, "Boule does not have {n}"); return 0; }}\n' for n in names))
    return file


def compile_all(source, to, il, api):
    name = source.stem
    made = shell("cc", *extensions.FOR_CRUBY, *FLAGS, *extensions.headers(), source, "-o", to / "ruby" / (name + extensions.SUFFIX))
    if made.returncode:
        return f"{name} for CRuby: {made.stderr[-500:]}"
    missing = set()
    for _ in range(4):
        more = [raising(sorted(missing), to / f"{name}_missing.c")] if missing else []
        if il:
            try:
                return extensions.compile_for_boule(name, [source, *more], to / "boule", options=FLAGS[3:])
            except SystemExit as e:
                error = str(e)
            found = re.findall(r"^\s+(\w+)", error.split("module 'env':")[1], re.M) if "module 'env':" in error else []
        else:
            made = shell("cc", "-shared", *FLAGS, f"-I{extensions.C}/include", *extensions.headers(), source, *more, api, "-lm",
                *(["-Wl,-Bsymbolic,-z,defs"] if sys.platform == "linux" else []), "-o", to / f"boule/{name}.so.dll")
            if not made.returncode:
                return None
            error = made.stderr
            found = re.findall(r"undefined reference to `(\w+)'", error) or re.findall(r'"_(\w+)", referenced from', error)
        if not set(found) - missing:
            break
        missing |= set(found)
    return f"{name} for Boule: {error[-500:]}"


def results(command, tree, spec, directory):
    script = tree / f"run_{directory.name}_{spec}"
    # each result goes out at once, so that a program that ends loses only what comes after it
    script.write_text(f'require_relative "spec_helper"\n$out = Object.new\ndef $out.<<(x) = (STDOUT.write(x); STDOUT.flush; self)\nrequire_relative "optional/capi/{spec}"\n')
    with tempfile.TemporaryDirectory() as t:
        env = {**os.environ, "LC_ALL": "C.UTF-8", "BOULE_CACHE": "off", "CAPI_DIR": str(directory), "SPEC_TEMP_DIR": t}
        try:
            r = subprocess.run([*command, str(script)], cwd=tree, env=env, capture_output=True, timeout=120, stdin=subprocess.DEVNULL)
            text = r.stdout
        except subprocess.TimeoutExpired as e:
            text = e.stdout or b""
    found = collections.defaultdict(list)
    for line in text.decode("utf8", "replace").splitlines():
        parts = line.split("\t")
        ended = re.search("(PASS|FAIL)$", parts[0])  # C may have written something before it
        if ended and len(parts) > 1:
            found[parts[1]].append((ended[1] == "PASS", parts[2] if len(parts) > 2 else ""))
    return found


def known(il):
    """The examples of specs.txt. The lines with "IL:" are only for IL, and those with "macOS IL:" for IL on macOS."""
    found = set()
    for line in (HERE / "specs.txt").read_text().splitlines():
        where, example = re.match("((?:macOS )?IL: )?(.*)", line).groups()
        if example and not line.startswith("#") and (not where or il and (where == "IL: " or sys.platform == "darwin")):
            found.add(example)
    return found


def main():
    options = argparse.ArgumentParser()
    options.add_argument("--spec", required=True, type=pathlib.Path)
    options.add_argument("--il", action="store_true")
    options.add_argument("names", nargs="*")
    o = options.parse_args()
    paths = lambda command: [os.path.abspath(c) if os.path.exists(c) else c for c in command]
    with tempfile.TemporaryDirectory() as t, concurrent.futures.ThreadPoolExecutor(min(4, os.cpu_count())) as pool:
        t = pathlib.Path(t)
        for d in ("ruby", "boule"):
            (t / d).mkdir()
        tree = t / "tree"
        for d in ("language", "core", "shared", "fixtures", "optional"):
            shutil.copytree(o.spec / d, tree / d)
        shutil.copy(HERE.parent / "spec/mini_mspec.rb", tree / "spec_helper.rb")
        (tree / "optional/capi/spec_helper.rb").write_text(HELPER)
        api = t / "api.o"
        if not o.il:
            made = shell("cc", "-r", "-nostdlib", *(["-Wl,-keep_private_externs"] if sys.platform == "darwin" else []), *FLAGS, "-DBOULE_NATIVE", f"-I{extensions.C}/include", *extensions.headers(),
                *(extensions.C / f for f in ("boule.c", "native.c", "native_api.c")), "-o", api)
            if made.returncode:
                sys.exit(made.stderr)
        specs = [f for f in sorted(tree.glob("optional/capi/*_spec.rb")) if not o.names or f.name[:-8] in o.names]
        sources = [f for f in sorted((o.spec / "optional/capi/ext").glob("*_spec.c")) if f.stem != "digest_spec"]  # Boule has no digest.h
        for error in pool.map(lambda s: compile_all(s, t, o.il, api), [s for s in sources if not o.names or s.stem[:-5] in o.names]):
            if error:
                print(error)
        one = lambda f: (f.name[:-8], results(paths(RUBY), tree, f.name, t / "ruby"), results(paths(BOULE), tree, f.name, t / "boule"))
        passed, failed, count = set(), {}, 0
        for name, want, got in pool.map(one, specs):
            for example, all_of_it in want.items():
                for i, (right, _) in enumerate(all_of_it):
                    if not right:
                        continue
                    count += 1
                    mine = got.get(example, [])
                    if i < len(mine) and mine[i][0]:
                        passed.add(example)
                    else:
                        failed[example] = mine[i][1] if i < len(mine) else "<no result>"
        expected = known(o.il)
        for example, message in failed.items():
            if example not in expected:
                print(f"FAIL {example}\n    {message}")
        for example in sorted(expected & passed - set(failed)):
            print(f"passes, though specs.txt has it: {example}")
        print(f"{count - len(failed)} of {count} pass, {len(set(failed) & expected)} fail as specs.txt says")
        sys.exit(bool(set(failed) - expected))


if __name__ == "__main__":
    main()
