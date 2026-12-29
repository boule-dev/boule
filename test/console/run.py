#!/usr/bin/env python3
"""Runs snippets in a terminal of their own, on Boule and on the reference Ruby, and compares what the terminal shows, the modes in which
it is left and the exit status. Not for Windows, which has windows.py.

usage: run.py [name ...]

A snippet in cases.txt begins with ### and its name. A line `#> "wait", "send"` types the second string once the terminal has shown
the first one; both are Python literals. The variables `master` and `slave` are the ends of another terminal.
"""
import ast, concurrent.futures as cf, difflib, fcntl, os, pathlib, re, select, struct, subprocess, sys, termios, time
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, RUBY

LIMIT = 15 # seconds
START = """require "io/console"
master, slave = ENV.values_at("MASTER", "SLAVE").map { |n| IO.for_fd(n.to_i, "r+", sync: true) }
"""

def cases():
    found, name = {}, None
    for line in open(pathlib.Path(__file__).parent / "cases.txt", encoding="utf8"):
        if line.startswith("### "):
            name = line[4:].strip()
            found[name] = ([], [])
        elif line.startswith("#> "):
            found[name][0].append(ast.literal_eval("(" + line[3:] + ")"))
        else:
            found[name][1].append(line)
    return {name: (steps, "".join(code)) for name, (steps, code) in found.items()}

def run(command, steps, code):
    screen, tty = os.openpty()
    master, slave = os.openpty()
    fcntl.ioctl(tty, termios.TIOCSWINSZ, struct.pack("4H", 24, 80, 0, 0))
    def begin():
        os.setsid()
        fcntl.ioctl(0, termios.TIOCSCTTY, 0)
    env = {**os.environ, "MASTER": str(master), "SLAVE": str(slave), "TERM": "xterm"}
    # the program keeps line numbers of the snippet
    program = subprocess.Popen([*command, "-e", START.replace("\n", ";") + "\n" + code], stdin=tty, stdout=tty, stderr=tty, env=env,
                               pass_fds=(master, slave), preexec_fn=begin)
    shown, seen, steps, end, status = b"", 0, list(steps), time.time() + LIMIT, None
    while True:
        while steps and (at := shown.find(steps[0][0].encode(), seen)) >= 0:
            wait, send = steps.pop(0)
            seen = at + len(wait.encode())
            time.sleep(0.05) # until the program waits for it
            os.write(screen, send.encode())
        text = os.read(screen, 65536) if select.select([screen], [], [], 0.05)[0] else b""
        if text:
            shown += text
        elif status is not None:
            break
        else:
            time.sleep(0.01) # on macOS there is something to read at the end, but it is empty
            status = program.poll()
            if status is None and time.time() > end:
                program.kill()
                status = "timeout"
    modes = termios.tcgetattr(screen) # macOS does not tell it from the other end once the program has ended
    for file in (screen, tty, master, slave):
        os.close(file)
    text = re.sub(r"0x[0-9a-f]{8,}", "0x", shown.decode("utf8", "replace"))
    return text, status, modes, "not sent: " + repr(steps) if steps else ""

def lines(result):
    text, status, modes, left = result
    return [*map(repr, text.splitlines(True)), f"status {status}", f"modes {modes}", left]

def main():
    wanted = sys.argv[1:]
    chosen = {n: c for n, c in cases().items() if not wanted or n in wanted}
    failed = 0
    with cf.ThreadPoolExecutor(4) as pool:
        both = {n: [pool.submit(run, x, *c) for x in (RUBY, BOULE)] for n, c in chosen.items()}
        for name, (ruby, boule) in both.items():
            ruby, boule = ruby.result(), boule.result()
            if ruby == boule and ruby[1] != "timeout":
                continue
            failed += 1
            print(f"--- {name}")
            print("\n".join(difflib.unified_diff(*map(lines, (ruby, boule)), "ruby", "boule", n=1, lineterm="")) or "both hang")
    print(f"{len(chosen) - failed} of {len(chosen)} the same")
    sys.exit(failed > 0)

if __name__ == "__main__":
    main()
