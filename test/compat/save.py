#!/usr/bin/env python3
"""Saves DLLs that this version of Boule makes, and what they print, so that run.py can try them on later versions.
Do this for every release, and commit the new directory. The DLLs are those of the snippets of test/differential, and of
test/compat/library and test/compat/gems. Of the snippets it takes a few that together use each member of the runtime several
times. A snippet is left out if it does not always print the same, or reads its own source.

usage: save.py <name of the new directory, such as 1.0>
To save what a released version makes, take the snippets of its tag, and its command: BOULE="<path>/boule run" save.py ...
"""
import collections, concurrent.futures as cf, os, re, shutil, subprocess, sys, tarfile, tempfile, pathlib
from saved import BOULE, HERE, LIBRARIES, ROOT, RUNNER, TIMEOUT, build_runner, run_all, snippets

TIMES = 3  # that each member is used, if there are as many snippets

if len(sys.argv) != 2:
    sys.exit(__doc__)
target = HERE / sys.argv[1]
target.mkdir()
build_runner()
cases = snippets()
with tempfile.TemporaryDirectory() as work:
    work = pathlib.Path(work)
    build = [*BOULE[:-1], "build"]
    def compiles(name):
        (work / f"{name}.rb").write_text(cases[name], encoding="utf8")
        done = subprocess.run([*build, f"{name}.rb"], cwd=work, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        (work / f"{name}.rb").unlink()  # run.py has only the DLL
        return done.returncode == 0
    with cf.ThreadPoolExecutor(os.cpu_count()) as pool:
        dlls = [name for name, ok in zip(cases, pool.map(compiles, cases)) if ok]
    listed = subprocess.run([*RUNNER, "members", *(work / f"{name}.dll" for name in dlls)], stdout=subprocess.PIPE, text=True, check=True)
    left = {name: members for name, *members in (line.split("\t") for line in listed.stdout.splitlines())}
    used, chosen = collections.Counter(), []
    def worth(name):  # members that are not used often enough yet, for each byte
        return sum(used[m] < TIMES for m in left[name]) / (work / f"{name}.dll").stat().st_size, name
    while left and worth(best := max(left, key=worth))[0]:
        used.update(left.pop(best))
        chosen.append(best)
    reference = subprocess.run([*RUNNER, "reference"], stdout=subprocess.PIPE, text=True, check=True).stdout.strip()
    for how, name in LIBRARIES.items():
        source = HERE / how
        gemfile = ["--gemfile", source / "Gemfile"] if (source / "Gemfile").exists() else []
        subprocess.run([*build, "--library", "--no-source", "--root", source, "--reference", reference, *gemfile, "-o", work / f"{name}.dll",
                        *sorted(source.glob("*.rb"))], check=True)

    jobs = [*LIBRARIES.items()] + [(how, name) for name in chosen for how in ("run", "fiber")]
    runs = []
    for _ in range(3):  # each time elsewhere, since a snippet may print where it is
        with tempfile.TemporaryDirectory() as place:
            place = pathlib.Path(place)
            for name in {name for _, name in jobs}:
                shutil.copy(work / f"{name}.dll", place)
            runs.append(run_all([(how, place / f"{name}.dll") for how, name in jobs]))
    def reads_itself(job, out, err):  # its source is not there, so it only tests that error
        return re.search(rf"No such file or directory.*\b{re.escape(job[1])}\.rb", out + err) is not None
    results = {job: outs[0][0] for job, *outs in zip(jobs, *runs)
               if len({out for out, _ in outs}) == 1 and outs[0][0] != TIMEOUT and not reads_itself(job, *outs[0])}
    # a Fiber has a smaller stack, for example, so not everything is the same in one
    kept = {job: out for job, out in results.items() if job[0] != "fiber" or out == results.get(("run", job[1]))}
    for how, name in jobs:
        if (how, name) not in kept:
            print(f"left out: {name} ({how})")
    (target / "expected.txt").write_text("".join(f"### {how} {name}\n{out}" for (how, name), out in kept.items()), encoding="utf8")
    with tarfile.open(target / "dlls.tar.gz", "w:gz") as tar:
        for name in sorted({name for _, name in kept}):
            tar.add(work / f"{name}.dll", f"{name}.dll")
# InterfaceTests wants these in the DLLs
(target / "members.txt").write_text("".join(p.read_text(encoding="utf8") for p in sorted(HERE.glob("interface/*.txt"))), encoding="utf8")
print(f"{len(kept)} runs of {len({name for _, name in kept})} DLLs saved in {target.relative_to(ROOT)}")
