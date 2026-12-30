#!/usr/bin/env python3
"""Runs snippets in a console of Windows, on Boule and on the reference Ruby, and compares what is on the screen, where the cursor is, the
modes in which the console is left and the exit status.

usage: windows.py [--show] [--cases file] [name ...]

A snippet in windows.txt begins with ### and its name. A line `#> "wait", "keys"` types the second string once the screen shows the first
one, without spaces at its end (after what the steps before it waited for). {UP}, {LEFT}, {F1}... stand for keys, and {BREAK} is Ctrl+C. A line
`#! irb` names a program of a gem to start instead of the snippet, which is in snippet.rb.
"""
import argparse, ast, concurrent.futures as cf, difflib, json, os, pathlib, re, signal, subprocess, sys, tempfile, time
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, RUBY

LIMIT, ROWS, COLUMNS = 12, 25, 80
KEYS = {"UP": 0x26, "DOWN": 0x28, "LEFT": 0x25, "RIGHT": 0x27, "HOME": 0x24, "END": 0x23, "DELETE": 0x2E, "F1": 0x70, "F5": 0x74, "SHIFT": 0x10}

def cases(file):
    found, name = {}, None
    for line in open(file, encoding="utf8"):
        if line.startswith("### "):
            name = line[4:].strip()
            found[name] = dict(steps=[], code="", program=None)
        elif line.startswith("#> "):
            found[name]["steps"].append(ast.literal_eval("(" + line[3:] + ")"))
        elif line.startswith("#! "):
            found[name]["program"] = line[3:].split()
        else:
            found[name]["code"] += line
    return found

# ---- in the new console

def inside(file):
    """Runs one program in the console of this process, and writes the result to a file."""
    import ctypes as c
    from ctypes import wintypes as w
    job = json.loads(pathlib.Path(file).read_text("utf8"))
    k, u = c.WinDLL("kernel32", use_last_error=True), c.WinDLL("user32")

    class Screen(c.Structure):
        _fields_ = [("size", w._COORD), ("cursor", w._COORD), ("attributes", w.WORD), ("window", w.SMALL_RECT), ("most", w._COORD)]
    class Key(c.Structure):
        _fields_ = [("kind", w.WORD), ("down", w.BOOL), ("count", w.WORD), ("key", w.WORD), ("scan", w.WORD), ("char", w.WCHAR), ("state", w.DWORD)]
    k.CreateFileW.restype = w.HANDLE
    k.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, w.LPVOID, w.DWORD, w.DWORD, w.HANDLE]
    k.SetConsoleScreenBufferSize.argtypes = [w.HANDLE, w._COORD]
    k.SetConsoleWindowInfo.argtypes = [w.HANDLE, w.BOOL, c.POINTER(w.SMALL_RECT)]
    k.GetConsoleScreenBufferInfo.argtypes = [w.HANDLE, c.POINTER(Screen)]
    k.ReadConsoleOutputCharacterW.argtypes = [w.HANDLE, w.LPWSTR, w.DWORD, w._COORD, c.POINTER(w.DWORD)]
    k.WriteConsoleInputW.argtypes = [w.HANDLE, c.POINTER(Key), w.DWORD, c.POINTER(w.DWORD)]
    k.GetConsoleMode.argtypes = [w.HANDLE, c.POINTER(w.DWORD)]
    reads, writes = [k.CreateFileW(name, 0xC0000000, 3, None, 3, 0, None) for name in ("CONIN$", "CONOUT$")]
    k.SetConsoleCtrlHandler.argtypes = [w.LPVOID, w.BOOL]
    k.SetConsoleWindowInfo(writes, True, w.SMALL_RECT(0, 0, 0, 0))
    k.SetConsoleScreenBufferSize(writes, w._COORD(COLUMNS, ROWS))
    k.SetConsoleWindowInfo(writes, True, w.SMALL_RECT(0, 0, COLUMNS - 1, ROWS - 1))
    k.SetConsoleCtrlHandler(None, False) # some programs that start this one ignore Ctrl+C, which would be inherited
    signal.signal(signal.SIGINT, lambda *_: None)

    def screen():
        text, n = c.create_unicode_buffer(COLUMNS + 1), w.DWORD()
        rows = []
        for y in range(ROWS):
            k.ReadConsoleOutputCharacterW(writes, text, COLUMNS, w._COORD(0, y), n)
            rows.append(text[:n.value].rstrip())
        return rows
    def press(key, char, state):
        for down in (True, False):
            k.WriteConsoleInputW(reads, Key(1, down, 1, key, u.MapVirtualKeyW(key, 0), char, state), 1, w.DWORD())
    def send(keys):
        for part in re.findall(r"\{[A-Z0-9]+\}|[\s\S]", keys):
            if part == "{BREAK}":
                k.GenerateConsoleCtrlEvent(0, 0)
            elif len(part) > 1:
                press(KEYS[part[1:-1]], "\0", 0 if part[1] == "F" else 0x100) # ENHANCED_KEY
            else:
                for i in range(0, len(units := part.encode("utf-16-le")), 2):
                    char = units[i:i + 2].decode("utf-16-le", "surrogatepass")
                    found = u.VkKeyScanW(ord(char)) if ord(char) < 0xD800 else -1
                    key, shifts = (0, 0) if found & 0xFFFF == 0xFFFF else (found & 255, found >> 8 & 255)
                    press(key, char, (shifts & 1 and 0x10) | (shifts & 2 and 8) | (shifts & 4 and 2))

    program = subprocess.Popen(job["command"], env={**{k: v for k, v in os.environ.items() if k != "RUBY"}, **job["env"]}, cwd=job["cwd"])
    steps, seen, end, status = job["steps"], 0, time.time() + LIMIT, None
    while status is None:
        try:
            status = program.wait(0.03)
        except subprocess.TimeoutExpired:
            if time.time() > end:
                subprocess.run(["taskkill", "/T", "/F", "/PID", str(program.pid)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                status = "timeout"
            elif steps:
                shown = "\n".join(screen())
                at = shown.find(steps[0][0].rstrip(), min(seen, len(shown)))
                if at >= 0:
                    wait, keys = steps.pop(0)
                    seen = at + len(wait.rstrip())
                    time.sleep(0.15) # until the program waits for it
                    send(keys)
    state, modes = Screen(), [w.DWORD(), w.DWORD()]
    k.GetConsoleScreenBufferInfo(writes, state)
    for handle, mode in zip((reads, writes), modes):
        k.GetConsoleMode(handle, mode)
    rows = screen()
    while rows and not rows[-1]:
        rows.pop()
    pathlib.Path(file).write_text(json.dumps(dict(rows=[re.sub(r"0x[0-9a-f]{8,}", "0x", r) for r in rows], status=status, modes=[m.value for m in modes],
        cursor=(state.cursor.Y, state.cursor.X), size=(state.size.Y, state.size.X), left=steps)), "utf8")

# ---- outside

def run(command, case):
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
        folder = pathlib.Path(folder)
        (folder / "snippet.rb").write_text('require "io/console"; $stdout.sync = true; def error = (yield rescue $!)\n' + case["code"], "utf8")
        if case["program"]:
            gem_bin = [a for a in command if a not in ("run", "--disable-gems")]
            command = [*gem_bin, "-S", *case["program"]]
        else:
            command = [*command, "snippet.rb"]
        command = [str(pathlib.Path(a).resolve()) if "/" in a or "\\" in a else a for a in command]
        job = folder / "job.json"
        job.write_text(json.dumps(dict(command=command, steps=case["steps"], cwd=str(folder), env={"HOME": str(folder), "IRBRC": "none"})), "utf8")
        subprocess.run([sys.executable, __file__, "--inside", str(job)], creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=LIMIT * 4)
        return json.loads(job.read_text("utf8"))

def lines(r):
    if "command" in r: return ["the driver ended before the program"]
    return [*(f"| {row}" for row in r["rows"]), f"status {r['status']}", f"modes {r['modes']}", f"cursor {r['cursor']} size {r['size']}", *([f"not sent {r['left']}"] if r["left"] else [])]

def main():
    if sys.argv[1:2] == ["--inside"]:
        return inside(sys.argv[2])
    ap = argparse.ArgumentParser(); ap.add_argument("--show", action="store_true"); ap.add_argument("names", nargs="*")
    ap.add_argument("--cases", default=pathlib.Path(__file__).parent / "windows.txt")
    o = ap.parse_args(); show = o.show
    chosen = {n: c for n, c in cases(o.cases).items() if not o.names or n in o.names}
    failed = 0
    with cf.ThreadPoolExecutor(4) as pool:
        both = {n: [pool.submit(run, x, c) for x in (RUBY, BOULE)] for n, c in chosen.items()}
        for name, results in both.items():
            ruby, boule = (lines(r.result()) for r in results)
            same = ruby == boule and "status timeout" not in ruby
            failed += not same
            if not same or show:
                print(f"--- {name}" + (" (same)" if same else ""))
                print("\n".join(ruby if show or ruby == boule else []), end="\n" if show or ruby == boule else "")
                print("\n".join(difflib.unified_diff(ruby, boule, "ruby", "boule", n=1, lineterm="")))
    print(f"{len(chosen) - failed} of {len(chosen)} the same")
    sys.exit(failed > 0)

if __name__ == "__main__":
    main()
