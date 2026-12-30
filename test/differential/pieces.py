#!/usr/bin/env python3
"""Runs the snippets twice: with each body in one piece, and divided into as many pieces as possible (BOULE_PIECES=1). Both have to print the same.
Then the same in a Fiber, which runs the async bodies. See "Large methods" in docs/architecture.md. Takes about 15 minutes with 4 cores.

usage: pieces.py [--ordinary | --fiber] [snippet name ...]
"""
import concurrent.futures as cf, os, pathlib, re, subprocess, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import ARTIFACTS, BOULE, snippets

cases = snippets()
out = ARTIFACTS / "pieces"; out.mkdir(parents=True, exist_ok=True)
# In pieces, blocks do not become part of the method around them. Backtraces then lack some lines, as with BOULE_LOOPS=0.
OTHER_LINES = {"loops_backtraces", "loops_hash_backtraces", "deep_recursion_without_end"}
# Large methods would have more pieces than there can be.
options = [a for a in sys.argv[1:] if a.startswith("--")]
selected = [a for a in sys.argv[1:] if a not in options] or [n for n in cases if not n.startswith(("full_", "stdin", "debug", "large_methods")) and n not in OTHER_LINES]

def run(name, fiber):
    code = cases[name].partition("\n__END__\n")[0]
    comments = re.match(r"(#.*\n)*", code).group(0)
    path = out / f"{name}{'_fiber' if fiber else ''}.rb"
    if not fiber:
        path.write_text(cases[name], encoding="utf8")
    else:
        path.write_text(f"{comments}$fiber = Fiber.new {{\n{code[len(comments):]}\n}}; $fiber.resume while $fiber.alive?\n", encoding="utf8")
    def result(pieces):
        r = subprocess.run(BOULE + [str(path)], stdin=subprocess.DEVNULL, capture_output=True, encoding="utf8", errors="backslashreplace", timeout=120,
                           env={**os.environ, "BOULE_PIECES": pieces})
        return r.stdout.splitlines(), r.returncode, r.stderr
    return name, result("0"), result("1")

failed = 0
for fiber in [f for f in (False, True) if options != [["--fiber"], ["--ordinary"]][f]]:
    passed = 0
    with cf.ThreadPoolExecutor(4) as pool:
        for name, one, many in pool.map(lambda name: run(name, fiber), selected):
            if one[:2] == many[:2]:
                passed += 1; continue
            a, b = one[0], many[0]
            same = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
            print(f"FAIL {name} {same}/{len(a)}  one piece {a[same:same+1]}  many {b[same:same+1]}  {many[2].strip()[:200]!r}", flush=True)
    print(f"{passed}/{len(selected)} snippets {'in a Fiber' if fiber else 'as they are'}", flush=True)
    failed += len(selected) - passed
sys.exit(failed > 0)
