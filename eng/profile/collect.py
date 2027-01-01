#!/usr/bin/env python3
"""Makes boule.mibc: what programs do in the DLLs that come with Boule, which .NET's compiler uses to optimise them. See "Warming up" in docs/architecture.md.

    python3 eng/profile/collect.py BOULE [DIRECTORY]

BOULE is the command of a published build (artifacts/dist/boule) of the same source. DIRECTORY is for the programs, which are downloaded, and what .NET writes; by default
artifacts/profile. Run it when much has changed, such as before a release. An old file does no harm: .NET ignores what does not fit a method, and counts nothing for new ones.
It takes about 10 minutes.

A method without counts ends up slower than if .NET had counted in it, so the snippets of test/differential run too. They use far more methods, but often in odd ways, so their counts have
little weight beside those of the programs.

To see what a program gains that is not in the profile, use others than those below, such as graphql, rack, addressable, sudoku.rb, splay.rb, nbody and blurhash of ruby-bench.
"""
import concurrent.futures
import io
import os
import pathlib
import re
import subprocess
import sys
import tarfile
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "test"))
from common import snippets

RUBY_BENCH = "ad736c2140ac3baa10b7fab4ed18f760f27a47d9"
PROGRAMS = ("mail liquid-render liquid-compile erubi etanni tinygql optcarrot psych-load ruby-json hexapdf rubykon rubyboy chunky-png lee protoboeuf protoboeuf-encode knucleotide nqueens.rb "
            "matmul.rb deep_freeze.rb binarytrees fannkuchredux").split()
GEMS = ("liquid-5.4.0 base64-0.3.0 erubi-1.13.1 mail-2.7.1 mini_mime-1.1.5 net-smtp-0.2.1 net-protocol-0.2.2 timeout-0.4.3 tinygql-0.3.1 hexapdf-0.16.0 cmdparse-3.0.7 geom2d-0.4.1 rubyboy-1.7.1 chunky_png-1.4.0 victor-0.3.4").split()
RAILS = "8.1.4.1"
SECONDS = "15"
# in place of ruby-bench's own harness
HARNESS = """def run_benchmark(*, **)
  start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  yield while Process.clock_gettime(Process::CLOCK_MONOTONIC) - start < ENV["VM_SECONDS"].to_f
end
def use_gemfile(**) = nil
def make_shareable(obj, copy: false) = obj
Random.srand(1337)
"""

def download(url):
    with urllib.request.urlopen(url, timeout=120) as answer:
        return io.BytesIO(answer.read())

def unpack(file, mode, target):
    with tarfile.open(fileobj=file, mode=mode) as tar:
        tar.extractall(target, filter="data")

def prepare(directory, boule):
    if not (directory / f"ruby-bench-{RUBY_BENCH}").exists():
        unpack(download(f"https://codeload.github.com/ruby/ruby-bench/tar.gz/{RUBY_BENCH}"), "r:gz", directory)
    for gem in GEMS:
        if not (directory / "gems" / gem).exists():
            with tarfile.open(fileobj=download(f"https://rubygems.org/downloads/{gem}.gem")) as tar:
                unpack(tar.extractfile("data.tar.gz"), "r:gz", directory / "gems" / gem)
    if not (directory / "gems/liquid-5.4.0/performance").exists(): # the gem does not have it
        with tarfile.open(fileobj=download("https://codeload.github.com/Shopify/liquid/tar.gz/refs/tags/v5.4.0"), mode="r:gz") as tar:
            tar.extractall(directory / "gems", [m for m in tar if m.name.startswith("liquid-5.4.0/performance/")], filter="data")
    (directory / "harness.rb").write_text(HARNESS)
    if not (rails := directory / "rails").exists():
        subprocess.run([boule, "gem", "install", "--no-document", "--install-dir", rails, f"railties:{RAILS}", f"activemodel:{RAILS}"], check=True)

def weight(counts):
    """How much the program ran a method, about: the sum of the records with one number. One of 8 bytes is there as two, the lower half first."""
    return sum(int(low) + (int(high or 0) << 32) for low, high in re.findall(r"^Schema .* Count 1 Other .*\n(\d+)(?: (\d+))?$", counts, re.M))

def run_snippets(boule, directory, target):
    """Writes the counts of methods that the snippets of the differential tests use, of each method from the one that ran it most."""
    folder = directory / "snippets"
    folder.mkdir(exist_ok=True)
    cases = {name: code for name, code in snippets().items() if not name.startswith("full_")}
    best = {}

    def run(name):
        file, counts = folder / f"{name}.rb", folder / f"{name}.txt"
        file.write_text(cases[name], encoding="utf8")
        # without native code and with counting from the first call on, so that one call is enough
        env = os.environ | {"DOTNET_ReadyToRun": "0", "DOTNET_TieredPGO_InstrumentOnlyHotCode": "0", "DOTNET_WritePGOData": "1", "DOTNET_PGODataPath": str(counts), "BOULE_CACHE": "off"}
        try:
            subprocess.run([boule, file], cwd=folder, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
        except subprocess.TimeoutExpired:
            pass
        if not counts.exists(): # some end in a way that .NET does not see
            return
        for method in counts.read_text(errors="replace").split("@@@ ")[1:]:
            name = re.search(r"^MethodName: (.*)\nSignature: .*", method, re.M)
            if name and (not name[1].startswith("System.") or name[1].startswith("System.Numerics.")) and (found := weight(method)) > best.get(name[0], (0,))[0]:
                best[name[0]] = found, method.partition("\n***")[0]
        counts.unlink()

    with concurrent.futures.ThreadPoolExecutor(os.cpu_count()) as pool:
        list(pool.map(run, cases))
    target.write_text("".join(f"@@@ {method}\n" for _, method in best.values()) + "***\n")
    print(f"{len(cases)} snippets", flush=True)
    return target

def main():
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    boule = pathlib.Path(sys.argv[1]).resolve()
    directory = pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else ROOT / "artifacts/profile").resolve()
    directory.mkdir(parents=True, exist_ok=True)
    tool = ROOT / "eng/StartProfile"
    subprocess.run(["dotnet", "build", tool, "-c", "Release", "-v", "quiet", "--nologo"], check=True)
    prepare(directory, boule)
    runs = {p: ["-r", directory / "harness.rb", directory / f"ruby-bench-{RUBY_BENCH}/benchmarks/{p if p.endswith('.rb') else p + '/benchmark.rb'}"] for p in PROGRAMS}
    runs |= {p: [ROOT / f"bench/{p}.rb"] for p in ("collections", "language", "regex")}
    runs["rails"] = [ROOT / "eng/profile/rails.rb"]

    def run(name):
        counts = directory / f"{name}.txt"
        counts.unlink(missing_ok=True)
        env = os.environ | {
            "LC_ALL": "C.UTF-8", "VM_SECONDS": SECONDS, "BOULE_CACHE": "off", "RUBYLIB": ":".join(str(d / "lib") for d in (directory / "gems").iterdir()),
            # what Boule's launcher sets would leave out the methods that this is about
            "DOTNET_TieredPGO_InstrumentOnlyHotCode": "1", "DOTNET_WritePGOData": "1", "DOTNET_PGODataPath": str(counts),
        }
        if name == "rails":
            env |= {"GEM_HOME": str(directory / "rails"), "RUBYLIB": ""}
        done = subprocess.run([boule, *runs[name]], env=env, cwd=directory, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace", timeout=300)
        if done.returncode or not counts.exists():
            sys.exit(f"{name} failed:\n{done.stdout[-3000:]}")
        print(name, flush=True)
        return counts

    with concurrent.futures.ThreadPoolExecutor(max(1, (os.cpu_count() or 1) // 2)) as pool: # .NET compiles in a thread of its own
        files = list(pool.map(run, runs))
    more = run_snippets(boule, directory, directory / "snippets.txt")
    built = boule.parent
    subprocess.run(["dotnet", tool / "bin/Release/net11.0/StartProfile.dll", "--counts", ROOT / "eng/profile/boule.mibc", built, *files, "--", more], check=True)

main()
