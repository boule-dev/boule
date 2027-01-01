#!/usr/bin/env python3
"""
Compiles each *_test.c for CRuby and for Boule, to IL and to machine code, and compares what its *_test.rb prints. usage: run.py [NAME SOURCE.c... -- OUTPUT [clang options]]

With arguments it only compiles an extension of others for Boule: OUTPUT/NAME.so.dll, with what it needs next to it.

RILICA is the directory of https://github.com/mayuki/Rilica, built in Release and with its musl sysroot. RUBY and BOULE are as in test/common.py; the
headers are those of RUBY. clang and cc have to be installed. On Windows it is only for machine code, and gcc and g++ of MSYS2 (ucrt64) have to be in PATH.
"""
import concurrent.futures, difflib, functools, os, pathlib, re, shutil, struct, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from common import BOULE, ROOT, RUBY

HERE = pathlib.Path(__file__).resolve().parent
C = ROOT / "src/Boule.CApi/c"
BUILT = pathlib.Path(BOULE[1] if BOULE[0] == "dotnet" else ROOT / "src/Boule.Cli/bin/Release/net11.0/boule.dll").resolve().parent


def run(*command):
    r = subprocess.run([str(c) for c in command], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode:
        sys.exit(f"{command[0]} failed:\n{r.stdout}{r.stderr}")
    return r.stdout.strip()


@functools.cache
def config(*names):
    return run(*RUBY, "-rrbconfig", "-e", f"puts RbConfig::CONFIG.values_at(*%w[{' '.join(names)}])").splitlines()


def headers():
    return ["-I" + d for d in config("rubyhdrdir", "rubyarchhdrdir")]


WINDOWS = sys.platform == "win32"
FOR_WINDOWS = ["-include", HERE / "on_windows.h"] if WINDOWS else []
WITH_PARTS = ["-lws2_32", "-static-libgcc", "-static-libstdc++", "-Wl,-Bstatic", "-lpthread", "-Wl,-Bdynamic"]  # so that no DLL of gcc has to be found


def init_only(name, directory):
    """As the makefiles of extensions do: only its first function is for others."""
    file = pathlib.Path(directory) / f"{name}.def"
    file.write_text(f"EXPORTS\nInit_{name}\n")
    return file


def compile_for_cruby(name, source, output):
    cc = "c++" if source.suffix == ".cc" else "cc"
    if WINDOWS:
        library, directory = config("LIBRUBYARG_SHARED", "libdir")
        run(cc, "-shared", "-w", *FOR_WINDOWS, *headers(), source, init_only(name, output), f"-L{directory}", *library.split(), *WITH_PARTS, "-o", output / f"{name}.so")
    else:
        run(cc, *FOR_CRUBY, *headers(), source, "-o", output / f"{name}{SUFFIX}")


# The linker of macOS wants to be told that CRuby has the missing functions. That of Linux lets functions of CRuby replace those of the extension otherwise,
# and in Alpine Linux does not let an extension be loaded before another one that it needs
FOR_CRUBY = ["-shared", "-fPIC", "-w", *(["-undefined", "dynamic_lookup"] if sys.platform == "darwin" else ["-Wl,-Bsymbolic,-z,lazy"])]
SUFFIX = ".bundle" if sys.platform == "darwin" else ".so"

SHARED = ("Rilica.Runtime.dll", "Rilica.LinuxSyscalls.dll")  # Boule has them for all extensions, if it was built with clang

# What an extension exports for Boule. Those of the first gems that people installed have only the first four, and have to go on working
EXPORTS = ["boule_start", "boule_call_method", "boule_call_block", "boule_call_data", "boule_call_any"]


def compile_for_boule(name, sources, output, options=(), exports=EXPORTS):
    rilica = pathlib.Path(os.environ.get("RILICA") or sys.exit("Set RILICA: see the start of this file"))
    musl = rilica / "artifacts/musl-sysroot/aarch64"
    calls = rilica / "src/Rilica.LinuxSyscalls/bin/Release/net10.0"
    cli = next(rilica.glob("src/Rilica.Cli/bin/Release/net10.0/**/rilica.dll"))
    with tempfile.TemporaryDirectory() as t:
        parts = []
        for i, source in enumerate([C / "boule.c", *sources]):
            parts.append(f"{t}/{i}.bc")
            # C sees 64-bit Linux whatever this machine is. Boule's headers come before those of Ruby, which they include
            run("clang", "--target=aarch64-unknown-linux-musl", "-O2", "-DBOULE_IL", "-fno-pic", "-w", "-nostdinc", "-isystem", run("clang", "-print-resource-dir") + "/include",
                "-isystem", musl / "include", f"-I{C}/include", *headers(), *options, "-c", "-emit-llvm", source, "-o", parts[-1])
        references = [BUILT / "Boule.CApi.dll", BUILT / "Boule.Runtime.dll", calls / "Rilica.LinuxSyscalls.dll"]
        run("dotnet", cli, "compile", *parts, musl / "lib/crt1-reactor.o", musl / "lib/libc.a", "--lto", "--address-model", "host",
            *(a for e in [*exports, "Init_" + name] for a in ("--export", e)), *(a for r in references for a in ("--reference", r)),
            "--start", "Rilica.LinuxSyscalls.LibraryStart,Rilica.LinuxSyscalls", "--import", "env=Boule.CApi.Api,Boule.CApi", "-o", f"{output}/{name}.so.dll")


# Newer compilers refuse what these name, and have this standard if nobody says another: gcc from 14 and 15 on. That is an error here with older ones as well, without -w
STRICT = ["-std=gnu2x", "-Wno-deprecated-declarations", "-Werror=implicit-function-declaration", "-Werror=incompatible-pointer-types", "-Werror=int-conversion"]


@functools.cache
def native_parts(directory):
    """What every extension gets from Boule."""
    parts = []
    for file, *more in (("boule", "-DBOULE_NATIVE"), ("native",), ("native_api",)):
        parts.append(f"{directory}/{file}.o")
        run("cc", "-O2", "-fPIC", f"-I{C}/include", *headers(), *STRICT, *more, "-c", C / f"{file}.c", "-o", parts[-1])
    return parts


def compile_native(name, sources, output, complete=True):
    """To machine code of this system, as for gems that need its libraries or C++."""
    parts = native_parts(output)
    # The linker of Windows knows no weak functions. It takes the first with a name, so that those of the extension have to come first
    last = [init_only(name, output), "-Wl,--allow-multiple-definition", *WITH_PARTS] if WINDOWS else ["-Wl,-Bsymbolic" + (",-z,defs" if complete else ",-z,lazy")] if sys.platform == "linux" else \
        [] if complete else ["-Wl,-undefined,dynamic_lookup"]
    run("c++" if any(str(s).endswith(".cc") for s in sources) else "cc", "-shared", "-O2", "-fPIC", "-w", *FOR_WINDOWS, f"-I{C}/include", *headers(), *sources, *parts, *last,
        "-o", f"{output}/{name}.so.dll")


# In seconds, for CRuby, which needs one or two for a test. Boule can take minutes, with a collection after every call
CRUBY_TIMEOUT = 120


@functools.cache
def about_cruby():
    """For tests: a program of CRuby without a library, as from configure without --enable-shared, lacks functions that CRuby itself does not call."""
    return {"STATIC_CRUBY": "1"} if config("ENABLE_SHARED") == ["no"] else {}


def output(command, test, directory, timeout=None, **more):
    """The lines that a test prints, and how it ended."""
    timeout = timeout or (CRUBY_TIMEOUT if WINDOWS else None)
    try:
        r = subprocess.run([*command, str(HERE / f"{test}.rb"), str(directory)], capture_output=True, text=True, encoding="utf-8", errors="replace", env={**os.environ, "LANG": "C.UTF-8", **about_cruby(), **more}, timeout=timeout)
    except subprocess.TimeoutExpired as e:
        # these are bytes on Linux, whatever text= says
        text = "".join(p if isinstance(p, str) else p.decode(errors="replace") for p in (e.stdout, e.stderr) if p)
        return [*text.splitlines(), f"stopped after {timeout} seconds"]
    return (r.stdout + r.stderr + f"exit code {r.returncode}\n").splitlines()


def several(t):
    """Extensions that call functions of each other."""
    for name in ("provider", "user", "later"):
        compile_for_cruby(name, HERE / f"several/{name}.c", t / "ruby")
        compile_native(name, [HERE / f"several/{name}.c"], t / "native", complete=False)
    want = output(RUBY, "several/several_test", t / "ruby")
    failed = want[-1] != "exit code 0"
    for name, more in (("", {}), (" with a collection after every call", {"BOULE_CAPI_STRESS": "1"})):
        different = [*difflib.unified_diff(want, output(BOULE, "several/several_test", t / "native", **more), "CRuby", "Boule" + name, lineterm="")]
        print("\n".join(different) if different else f"ok   several_test, {len(want)} lines, machine code{name}")
        failed |= bool(different)
    # An older Boule did not know that an error can wait in several. Its extensions have to be compiled again, and the other one must not call them
    source = (C / "native.c").read_text().replace("boule_wait_for", "boule_other")
    for name in ("provider", "user"):
        (t / "older").mkdir(exist_ok=True)
        shutil.copy(t / f"native/{name}.so.dll", t / "older")
    (t / "older/native.c").write_text(source)
    run("cc", "-O2", "-fPIC", f"-I{C}", f"-I{C}/include", *headers(), *STRICT, "-c", t / "older/native.c", "-o", t / "older/native.o")
    parts = [t / "older/native.o" if p.endswith("/native.o") else p for p in native_parts(t / "native")]
    run("cc", "-shared", "-O2", "-fPIC", "-w", f"-I{C}/include", *headers(), HERE / "several/provider.c", *parts, "-o", t / "older/provider.so.dll")
    r = subprocess.run([*BOULE, "-e", "require ARGV[0] + '/provider'; begin; require ARGV[0] + '/user'; rescue LoadError => e; puts e.message; end; p Provider.same", str(t / "older")],
        capture_output=True, text=True)
    right = "it needs the function provider_" in r.stdout and "which an older Boule compiled" in r.stdout and r.stdout.endswith("\n1\n")
    print("ok   older/provider" if right else f"FAIL older/provider: {r.stdout}{r.stderr}")
    failed |= not right
    # Nor can it call one that is IL
    (t / "il").mkdir(exist_ok=True)
    compile_for_boule("provider", [HERE / "several/provider.c"], t / "il")
    (t / "il/user.c").write_text("#include <ruby.h>\nVALUE provider_yield(int n);\nvoid Init_user(void) { provider_yield(0); }\n")
    compile_native("user", [t / "il/user.c"], t / "il", complete=False)
    r = subprocess.run([*BOULE, "-e", "require ARGV[0] + '/provider'; begin; require ARGV[0] + '/user'; rescue LoadError => e; puts e.message; end; p Provider.same", str(t / "il")],
        capture_output=True, text=True)
    right = "it needs the function provider_" in r.stdout and "which is IL" in r.stdout and r.stdout.endswith("\n1\n")
    print("ok   il/provider" if right else f"FAIL il/provider: {r.stdout}{r.stderr}")
    failed |= not right
    # IL does not even have the name of a variable
    (t / "il/user.c").write_text("#include <ruby.h>\nextern int provider_number;\nvoid Init_user(void) { provider_number++; }\n")
    compile_native("user", [t / "il/user.c"], t / "il", complete=False)
    r = subprocess.run([*BOULE, "-e", "require ARGV[0] + '/provider'; begin; require ARGV[0] + '/user'; rescue LoadError => e; puts e.message; end; p Provider.same", str(t / "il")],
        capture_output=True, text=True)
    right = "provider_number" in r.stdout and re.search(r"These are IL: \S*provider\.so\.dll\.", r.stdout) and r.stdout.endswith("\n1\n")
    print("ok   il/provider, variable" if right else f"FAIL il/provider, variable: {r.stdout}{r.stderr}")
    return failed or not right


def main():
    with tempfile.TemporaryDirectory() as t:
        t = pathlib.Path(t)
        for d in ("ruby", "boule", "native"):
            (t / d).mkdir()
        failed = False
        # gc_errors_test has a run of its own below, without CRuby
        sources = {source.stem: source for source in sorted(HERE.glob("*_test.c*")) if source.stem != "gc_errors_test"}
        # Windows has no signals of other processes, and no poll
        sources.pop("signals_test" if WINDOWS else "windows_test", None)
        only_native = {"cxx_test", "files_test", "signals_test"}  # IL has a C library of its own, which gets no signals and has other numbers for files
        native_parts(t / "native")

        with concurrent.futures.ThreadPoolExecutor(min(4, os.cpu_count())) as pool:
            compiled = []
            for test, source in sources.items():
                compiled += [pool.submit(compile_for_cruby, test, source, t / "ruby"), pool.submit(compile_native, test, [source], t / "native")]
                if test not in only_native and not WINDOWS:
                    compiled.append(pool.submit(compile_for_boule, test, [source], t / "boule"))
            for one in compiled:
                one.result()
            compared = []
            for test, source in sources.items():
                want = pool.submit(output, RUBY, test, t / "ruby", CRUBY_TIMEOUT)
                for kind in ("native",) if test in only_native or WINDOWS else ("native", "boule"):
                    for name, more in (("", {}), (" with a collection after every call", {"BOULE_CAPI_STRESS": "1"})):
                        name = (", machine code" if kind == "native" else "") + name
                        compared.append((test, name, want, pool.submit(output, BOULE, test, t / kind, **more)))
            for test, name, want, got in compared:
                want = want.result()
                different = list(difflib.unified_diff(want, got.result(), "CRuby", "Boule" + name, lineterm=""))
                if want[-1].startswith("stopped after"):
                    different = [f"FAIL {test}: CRuby did not end within {CRUBY_TIMEOUT} seconds, so there is nothing to compare. Its last lines:", *want[-6:-1]]
                elif want[-1] != "exit code 0" or len(want) < 10:
                    different = [f"FAIL {test}: CRuby does not run it to its end, or it prints fewer than 10 lines, so there is nothing to compare", *want[-5:]]
                print("\n".join(different) if different else f"ok   {test}, {len(want)} lines{name}")
                failed |= bool(different)

        if not WINDOWS:  # where an extension exports only its Init_
            failed |= several(t)

        # CRuby does not survive these errors
        for kind, compile_it in (("native", compile_native),) if WINDOWS else (("boule", compile_for_boule), ("native", compile_native)):
            compile_it("gc_errors_test", [HERE / "gc_errors_test.c"], t / kind)
            r = subprocess.run([*BOULE, str(HERE / "gc_errors_test.rb"), str(t / kind)], capture_output=True, text=True)
            right = r.returncode == 0 and r.stdout == "in free, in mark\nfine\n3\n" and "Unhandled" not in r.stderr
            print(f"ok   gc_errors_test, {kind}" if right else f"FAIL gc_errors_test, {kind}: {r.stdout}{r.stderr}")
            failed |= not right

        if WINDOWS:  # the rest is about IL
            sys.exit(failed)

        (t / "old").mkdir()
        compile_for_boule("api_test", [HERE / "api_test.c"], t / "old", exports=EXPORTS[:4])
        # and they have their own copies of Rilica's assemblies at their end
        with open(t / "old/api_test.so.dll", "ab") as f:
            for name in SHARED:
                needed = (BUILT / name).read_bytes()
                f.write(needed + struct.pack("<q", len(needed)))
            f.write(struct.pack("<q", len(SHARED)) + b"BOULE.SO")
        r = subprocess.run([*BOULE, "-e", "require ARGV[0]; p ApiTest.arity0", str(t / "old/api_test")], capture_output=True, text=True)
        print("ok   old/api_test" if not r.returncode else f"FAIL old/api_test: {r.stdout}{r.stderr}")
        failed |= r.returncode != 0

        # what cannot be loaded is a LoadError, so that gems use their Ruby code instead
        (t / "bad").mkdir()
        (t / "bad/text.so.dll").write_text("no DLL")
        (t / "bad/empty.so.dll").write_text("")
        shutil.copy(BUILT / "Boule.CApi.dll", t / "bad/other.so.dll")
        shutil.copy(t / "boule/api_test.so.dll", t / "bad/renamed.so.dll")
        shutil.copy(t / "native/api_test.so.dll", t / "bad/renamed_native.so.dll")
        run("cc", *FOR_CRUBY, *headers(), HERE / "arguments_test.c", "-o", t / "bad/arguments_test.so.dll")  # for CRuby
        for f in ("bad/text", "bad/empty", "bad/other", "bad/renamed", "bad/renamed_native", "bad/arguments_test"):
            r = subprocess.run([*BOULE, "-e", 'begin; require ARGV[0]; rescue LoadError => e; puts "LoadError"; end', str(t / f)], capture_output=True, text=True)
            right = r.stdout == "LoadError\n"
            print(f"ok   {f}" if right else f"FAIL {f}: {r.stdout}{r.stderr}")
            failed |= not right
        sys.exit(failed)


if __name__ == "__main__":
    if "--" in sys.argv:
        at = sys.argv.index("--")
        compile_for_boule(sys.argv[1], sys.argv[2:at], sys.argv[at + 1], sys.argv[at + 2:])
    else:
        main()
