#!/usr/bin/env python3
"""Saves DLLs that this version of Boule makes, and what they print, so that run.py can try them on later versions.
Do this for every stable release, and commit the new directory. The DLLs are those of the snippets
of test/differential, and test/compat/library. A snippet is left out if it needs eval or does not always print the same.

usage: save.py <name of the new directory, such as 1.0>
"""
import concurrent.futures as cf, os, subprocess, sys, tarfile, tempfile, pathlib
from saved import BOULE, HERE, ROOT, build_runner, run_all, snippets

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
        return subprocess.run([*build, f"{name}.rb"], cwd=work, stdout=subprocess.PIPE, stderr=subprocess.PIPE).returncode == 0
    with cf.ThreadPoolExecutor(os.cpu_count()) as pool:
        dlls = [name for name, ok in zip(cases, pool.map(compiles, cases)) if ok]
    library = HERE / "library"
    subprocess.run([*build, "--library", "--no-source", "--root", library, "-o", work / "Members.dll", *library.glob("*.rb")], check=True)

    jobs = [("library", "Members")] + [(how, name) for name in dlls for how in ("run", "fiber")]
    runs = [run_all([(how, work / f"{name}.dll") for how, name in jobs]) for _ in range(3)]
    results = {job: outs[0][0] for job, *outs in zip(jobs, *runs) if len({out for out, _ in outs}) == 1}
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
