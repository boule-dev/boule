#!/usr/bin/env python3
"""Makes boule.mibc: what programs do in the DLLs that come with Boule, which .NET's compiler uses to optimise them. See "Warming up" in docs/architecture.md.

    python3 eng/profile/collect.py BOULE [DIRECTORY]

BOULE is the command of a published build (artifacts/dist/boule) of the same source. DIRECTORY is for the programs, which are downloaded, and what .NET writes; by default
artifacts/profile. Run it when much has changed, such as before a release. An old file does no harm: .NET ignores what does not fit a method, and counts nothing for new ones.
It takes about 5 minutes. rubyboy, chunky-png, lee and protoboeuf of ruby-bench are left out on purpose, so that they show what a program gains that is not in the profile.
"""
import concurrent.futures
import io
import os
import pathlib
import subprocess
import sys
import tarfile
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[2]
RUBY_BENCH = "ad736c2140ac3baa10b7fab4ed18f760f27a47d9"
PROGRAMS = "mail liquid-render liquid-compile erubi etanni tinygql optcarrot psych-load ruby-json hexapdf rubykon".split()
GEMS = ("liquid-5.4.0 base64-0.3.0 erubi-1.13.1 mail-2.7.1 mini_mime-1.1.5 net-smtp-0.2.1 net-protocol-0.2.2 timeout-0.4.3 tinygql-0.3.1 hexapdf-0.16.0 cmdparse-3.0.7 geom2d-0.4.1").split()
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

def main():
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    boule = pathlib.Path(sys.argv[1]).resolve()
    directory = pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else ROOT / "artifacts/profile").resolve()
    directory.mkdir(parents=True, exist_ok=True)
    prepare(directory, boule)
    runs = {p: ["-r", directory / "harness.rb", directory / f"ruby-bench-{RUBY_BENCH}/benchmarks/{p}/benchmark.rb"] for p in PROGRAMS}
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
    tool = ROOT / "eng/StartProfile"
    subprocess.run(["dotnet", "build", tool, "-c", "Release", "-v", "quiet", "--nologo"], check=True)
    built = boule.parent
    subprocess.run(["dotnet", tool / "bin/Release/net11.0/StartProfile.dll", "--counts", ROOT / "eng/profile/boule.mibc", built, *files], check=True)

main()
