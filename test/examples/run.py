#!/usr/bin/env python3
"""Runs everything in examples/ and compares what it prints with the .txt file of the same name next to this script.
An example is a .rb file, a directory with a main.rb, one with a .rbproj for `boule build` (and a try.rb, if it is a server), or one with one C#, F#, VB or
Ruby program somewhere in it that the .NET SDK builds. It must build without warnings, print the same every time, and print nothing to standard error. An example without a .txt file fails, so none is left out.

usage: run.py [example name ...]
"""
import collections, difflib, os, pathlib, re, shutil, signal, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, ROOT

HERE = pathlib.Path(__file__).resolve().parent
TIMEOUT = 300
# dates and numbers in .NET depend on the locale
ENV = {**os.environ, "LC_ALL": "en_US.UTF-8"}
examples = collections.defaultdict(list)
for p in sorted((ROOT / "examples").iterdir()):
    if p.is_dir() or p.suffix == ".rb":
        examples[p.stem].append(p)

class Failed(Exception):
    pass

# what an example needs that not every machine has
NEEDS = {x: ("BOULE_C_COMPILER, see test/gems/run.py", lambda: os.environ.get("BOULE_C_COMPILER")) for x in ("c_extension", "cpp_extension")}

NEEDS["rbs"] = ("clang when Boule is built, for the C extension of rbs", lambda: any(ROOT.glob("artifacts/extensions/gems/rbs-*/lib/rbs_extension.so.dll")))

# it only works in a Boule that brings its own .NET
PUBLISHED = ROOT / "artifacts/dist" / ("boule.exe" if os.name == "nt" else "boule")
for x in ("convert", "daemon"):
    NEEDS[x] = ("artifacts/dist, see README.md", PUBLISHED.exists)
# these install gems from rubygems.org, too
for x in ("sinatra", "rails"):
    NEEDS[x] = ("artifacts/dist, see README.md, and BOULE_C_COMPILER, see test/gems/run.py", lambda: PUBLISHED.exists() and os.environ.get("BOULE_C_COMPILER"))

def run(*command, **more):
    """Exit code, standard output and standard error. The output is not changed in any way, line ends included."""
    # a group of its own, because dotnet run starts the program as another process, which would survive it
    with subprocess.Popen([str(c) for c in command], cwd=ROOT, env=ENV | more, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          start_new_session=True) as process:
        try:
            out, err = process.communicate(timeout=TIMEOUT)
        except BaseException as e:
            os.killpg(process.pid, signal.SIGKILL)
            if isinstance(e, subprocess.TimeoutExpired):
                raise Failed(f"not finished after {TIMEOUT} s: {' '.join(map(str, command))}")
            raise
    return process.returncode, out.decode("utf8", "backslashreplace"), err.decode("utf8", "backslashreplace")

def check(name, path):
    if (path / "main.rb").exists():
        path /= "main.rb"
    standalone = [p for p in path.glob("*.rbproj") if re.search("^<Project Sdk=", p.read_text(encoding="utf8"), re.M)]
    if standalone:
        with tempfile.TemporaryDirectory() as directory:
            # a copy, because Directory.Build.props of this repository is not for it, and boule build warns about that
            shutil.copytree(path, f"{directory}/project", ignore=shutil.ignore_patterns("out"))
            gems = {"GEM_HOME": str(ROOT / "artifacts/example-gems"), "BUNDLE_SILENCE_ROOT_WARNING": "true"}
            if (path / "Gemfile").exists():
                code, out, err = run(PUBLISHED, "bundle", "install", **gems, BUNDLE_GEMFILE=f"{directory}/project/Gemfile", BUNDLE_FROZEN="true")
                if code:
                    raise Failed(out + err)
            code, out, err = run(PUBLISHED, "build", f"{directory}/project/{standalone[0].name}", "-o", f"{directory}/program", **gems)
            if code or re.search("warning|error", err):
                raise Failed(out + err)
            launcher = re.search(r"Start it with (.*?)(?: or |$)", out, re.M)[1]
            code, out, err = run(PUBLISHED, path / "try.rb", f"{directory}/program") if (path / "try.rb").exists() else run(launcher)
    elif path.is_dir():
        projects = list(path.rglob("*.*proj"))
        programs = [p for p in projects if re.search("<OutputType>Exe<", p.read_text(encoding="utf8"))]
        if len(programs) != 1:
            raise Failed(f"{len(programs)} programs in {path}, expected 1")
        # an incremental build does not repeat the warnings of the one before
        for project in projects:
            shutil.rmtree(project.parent / "obj", ignore_errors=True)
        # built separately, because dotnet run mixes what the build prints with what the program prints
        if "<PublishSingleFile>true<" in programs[0].read_text(encoding="utf8"):
            with tempfile.TemporaryDirectory() as directory:
                code, out, err = run("dotnet", "publish", programs[0], "--use-current-runtime", "--self-contained", "-o", directory, "-warnaserror")
                if code:
                    raise Failed(out + err)
                # the .pdb files are those of Boule's own projects, which the package does not have
                files = [p for p in pathlib.Path(directory).rglob("*") if p.is_file() and p.suffix != ".pdb"]
                if len(files) != 1:
                    raise Failed(f"{len(files)} files, expected 1: {files[:9]}")
                code, out, err = run(files[0])
        else:
            code, out, err = run("dotnet", "build", programs[0], "-c", "Release", "-warnaserror")
            if code:
                raise Failed(out + err)
            code, out, err = run("dotnet", "run", "--no-build", "-c", "Release", "--project", programs[0])
    else:
        # not the user's directory for a gem from rubygems.org
        gems = {"GEM_HOME": str(ROOT / "artifacts/debug-example")} if name == "debug_gem" else {}
        code, out, err = run(*BOULE, path.relative_to(ROOT), **gems)
    if code or err:
        raise Failed(f"exit code {code}\n{out}{err}")
    expected = HERE / f"{name}.txt"
    if not expected.exists():
        raise Failed(f"{expected.relative_to(ROOT)} is missing. The example printed:\n{out}")
    want = expected.read_bytes().decode("utf8")
    if want != out:
        # quoted, so that different line ends show
        lines = [[repr(line) for line in text.splitlines(keepends=True)] for text in (want, out)]
        raise Failed("\n".join(difflib.unified_diff(*lines, "expected", "printed", lineterm="")))

failed = 0
for name in sys.argv[1:] or list(examples):
    try:
        paths = examples.get(name, [])
        if len(paths) != 1:
            raise Failed(f"{len(paths)} examples have this name, expected 1")
        if name in NEEDS and not NEEDS[name][1]():
            print(f"skip {name}: needs {NEEDS[name][0]}", flush=True)
            continue
        check(name, paths[0])
        print(f"ok   {name}", flush=True)
    except Failed as e:
        failed += 1
        print(f"FAIL {name}\n{e}", flush=True)
if not sys.argv[1:]:
    for left in sorted(p.name for p in HERE.glob("*.txt") if p.stem not in examples):
        failed += 1
        print(f"FAIL {left} belongs to no example")
sys.exit(failed > 0)
