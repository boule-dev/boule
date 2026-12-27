#!/usr/bin/env python3
"""
Compiles api_test.c and calls_test.c for CRuby and for Boule, and compares what api_test.rb and calls_test.rb print. usage: run.py [NAME SOURCE.c... -- OUTPUT [clang options]]

With arguments it only compiles an extension of others for Boule: OUTPUT/NAME.so.dll, with what it needs next to it.

RILICA is the directory of https://github.com/mayuki/Rilica, built in Release and with its musl sysroot. RUBY and BOULE are as in test/common.py; the
headers are those of RUBY. clang and cc have to be installed.
"""
import difflib, os, pathlib, shutil, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
from common import BOULE, ROOT, RUBY

HERE = pathlib.Path(__file__).resolve().parent
C = ROOT / "src/Boule.CApi/c"
BUILT = pathlib.Path(BOULE[1] if BOULE[0] == "dotnet" else ROOT / "src/Boule.Cli/bin/Release/net11.0/boule.dll").resolve().parent


def run(*command):
    r = subprocess.run([str(c) for c in command], capture_output=True, text=True)
    if r.returncode:
        sys.exit(f"{command[0]} failed:\n{r.stdout}{r.stderr}")
    return r.stdout.strip()


def headers():
    return ["-I" + d for d in run(*RUBY, "-rrbconfig", "-e", 'puts RbConfig::CONFIG.values_at("rubyhdrdir", "rubyarchhdrdir")').splitlines()]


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
            run("clang", "--target=aarch64-unknown-linux-musl", "-O2", "-fno-pic", "-w", "-nostdinc", "-isystem", run("clang", "-print-resource-dir") + "/include",
                "-isystem", musl / "include", f"-I{C}/include", *headers(), *options, "-c", "-emit-llvm", source, "-o", parts[-1])
        references = [BUILT / "Boule.CApi.dll", BUILT / "Boule.Runtime.dll", calls / "Rilica.LinuxSyscalls.dll"]
        run("dotnet", cli, "compile", *parts, musl / "lib/crt1-reactor.o", musl / "lib/libc.a", "--lto", "--address-model", "host",
            *(a for e in [*exports, "Init_" + name] for a in ("--export", e)), *(a for r in references for a in ("--reference", r)),
            "--start", "Rilica.LinuxSyscalls.LibraryStart,Rilica.LinuxSyscalls", "--import", "env=Boule.CApi.Api,Boule.CApi", "-o", f"{output}/{name}.so.dll")
    for f in ("Rilica.LinuxSyscalls.dll", "Rilica.Runtime.dll"):
        shutil.copy(calls / f, output)


def main():
    with tempfile.TemporaryDirectory() as t:
        t = pathlib.Path(t)
        for d in ("ruby", "boule"):
            (t / d).mkdir()
        failed = False
        for test in ("api_test", "calls_test"):
            run("cc", "-shared", "-fPIC", "-w", *headers(), HERE / f"{test}.c", "-o", t / f"ruby/{test}.so")
            compile_for_boule(test, [HERE / f"{test}.c"], t / "boule")

            def output(command, directory, **more):
                r = subprocess.run([*command, str(HERE / f"{test}.rb"), str(t / directory)], capture_output=True, text=True, env={**os.environ, "LANG": "C.UTF-8", **more})
                return (r.stdout + r.stderr + f"exit code {r.returncode}\n").splitlines()

            want = output(RUBY, "ruby")
            for name, more in (("", {}), (" with a collection after every call", {"BOULE_CAPI_STRESS": "1"})):
                different = list(difflib.unified_diff(want, output(BOULE, "boule", **more), "CRuby", "Boule" + name, lineterm=""))
                print("\n".join(different) if different else f"ok   {test}, {len(want)} lines{name}")
                failed |= bool(different) or len(want) < 100

        (t / "old").mkdir()
        compile_for_boule("api_test", [HERE / "api_test.c"], t / "old", exports=EXPORTS[:4])
        r = subprocess.run([*BOULE, "-e", "require ARGV[0]; p ApiTest.arity0", str(t / "old/api_test")], capture_output=True, text=True)
        print("ok   old/api_test" if not r.returncode else f"FAIL old/api_test: {r.stdout}{r.stderr}")
        failed |= r.returncode != 0

        # what cannot be loaded is a LoadError, so that gems use their Ruby code instead
        (t / "bad").mkdir()
        (t / "bad/text.so.dll").write_text("no DLL")
        (t / "bad/empty.so.dll").write_text("")
        shutil.copy(BUILT / "Boule.CApi.dll", t / "bad/other.so.dll")
        shutil.copy(t / "boule/api_test.so.dll", t / "bad/renamed.so.dll")
        (t / "alone").mkdir()
        shutil.copy(t / "boule/api_test.so.dll", t / "alone")
        for f in ("bad/text", "bad/empty", "bad/other", "bad/renamed", "alone/api_test"):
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
