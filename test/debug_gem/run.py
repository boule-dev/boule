#!/usr/bin/env python3
"""Runs snippets under the gem debug, on Boule and on the reference Ruby, and compares what the debugger shows. Each uses the gem that it comes with.

usage: run.py [name ...]

A snippet in cases.txt begins with ### and its name. Lines with #> are what is typed into the debugger, which `rdbg` would start. After `###!` the program
loads the debugger itself, `###irb` is the same with irb on the path. With `###at_load` rdbg starts the program and stops at once, and with `###remote` a second
rdbg connects to the one with the program. With `###gems` RubyGems is there, too. With `###linked` the program is in a directory that a symbolic link leads to, as macOS's directory for temporary files is.
"""
import concurrent.futures as cf, difflib, os, pathlib, re, socket, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, RUBY

LIMIT = 60 # seconds
FIND = 'spec = Gem::Specification.find_by_name("debug"); puts spec.full_gem_path, spec.version, spec.respond_to?(:extension_dir) ? spec.extension_dir : "-"; %w[irb reline rdoc].each { |x| puts Gem::Specification.find_by_name(x).full_gem_path }'
ENV = {**{k: v for k, v in os.environ.items() if k != "RUBY"}, "NO_COLOR": "1", "RUBY_DEBUG_NO_RELINE": "1", "TERM": "dumb", "LC_ALL": "C.UTF-8", "HOME": "/nonexistent"} # rdbg would start $RUBY

def cases():
    found = {}
    for line in open(pathlib.Path(__file__).parent / "cases.txt", encoding="utf8"):
        if line.startswith("###"):
            how, name = line[3:].split(" ", 1)
            typed, code = [], []
            found[name.strip()] = (how, typed, code)
        elif line.startswith("#>"):
            typed.append(line[2:].strip() + "\n")
        else:
            code.append(line)
    return found

def plain(text):
    text = re.sub(r"0x[0-9a-f]{8,}", "0x", text)
    text = re.sub(r"^DEBUGGER: can not load newer irb.*\n", "", text, flags=re.M) # the reference Ruby has one
    text = re.sub(r"^  #1\tKernel#require\(path=.*\n", "", text, flags=re.M) # a frame of CRuby's RubyGems around -r
    text = re.sub(r"/\S*/gems/(?=[a-z_]+-\d)", "GEMS/", text)
    text = re.sub(r"/[^\s:]*/(rubylib|lib/ruby/\d\.\d\.\d)/", "LIBRARY/", text)
    # CRuby has no place for some of its own methods, and Boule has that of the caller
    return re.sub(r"^((?:=>|  )#\d+\t\[C\] .* at ).*", r"\1", text, flags=re.M)

def run(command, gem, paths, directory, name, how, typed, code):
    path = pathlib.Path(directory, "link" if how == "linked" else "", name + ".rb")
    path.write_text("".join(code), encoding="utf8")
    typed = "".join(typed).encode()
    command = [*command, *(x for p in paths for x in ("-I", p))]
    rdbg = [*command, gem + "/exe/rdbg"]
    more = dict(cwd=directory, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=ENV | ({} if how in ("irb", "at_load", "gems") else {"RUBYOPT": "--disable-gems"}))
    try:
        if how == "remote":
            with socket.socket() as free:
                free.bind(("127.0.0.1", 0))
                port = str(free.getsockname()[1])
            with subprocess.Popen([*rdbg, "--open", "--port", port, path], **more) as program:
                try:
                    said = b""
                    while b"wait for debugger" not in said and (line := program.stdout.readline()):
                        said += line
                    seen = subprocess.run([*rdbg, "--attach", port], input=typed, timeout=LIMIT, **more).stdout
                    said += program.communicate(timeout=LIMIT)[0]
                finally:
                    program.kill()
            text = (seen + b"\n--- the program\n" + said).decode("utf8", "backslashreplace")
            return plain(text.replace(port, "PORT").replace(f"PID:{program.pid}", "PID")) + f"\nexit code {program.returncode}\n"
        start = [*rdbg, "--stop-at-load"] if how == "at_load" else command if how in ("!", "irb") else [*command, "-rdebug/start"]
        done = subprocess.run([*start, path], input=typed, timeout=LIMIT, **more)
    except subprocess.TimeoutExpired as e:
        return (e.stdout or b"").decode("utf8", "backslashreplace") + "\ntimeout"
    return plain(done.stdout.decode("utf8", "backslashreplace")) + f"\nexit code {done.returncode}\n"

ruby = [x for x in RUBY if x != "--disable-gems"]
def gems(command):
    return subprocess.run([*command, "-e", FIND], env=ENV, capture_output=True, text=True, check=True).stdout.split()
(gem, version, extension, *for_irb), (own_gem, own_version, _, *own_for_irb) = gems(ruby), gems(BOULE)
if version != own_version:
    sys.exit(f"the reference Ruby has debug {version}, Boule {own_version}")
found = cases()
chosen = sys.argv[1:] or list(found)
with tempfile.TemporaryDirectory() as directory, cf.ThreadPoolExecutor(min(4, os.cpu_count())) as pool:
    directory = os.path.realpath(directory) # only ###linked has a link
    # all but the first few get the gem's files from here, which are compiled in another way than without a cache
    cache = pathlib.Path(directory, "cache")
    cache.mkdir()
    pathlib.Path(directory, "linked").mkdir()
    pathlib.Path(directory, "link").symlink_to("linked")
    ENV["BOULE_CACHE"] = str(cache)
    def both(name):
        def paths(gem, for_irb):
            return [gem + "/lib", *(x + "/lib" for x in for_irb if found[name][0] == "irb")]
        want = run(ruby, gem, [extension, *paths(gem, for_irb)], directory, name, *found[name])
        return want, run(BOULE, own_gem, paths(own_gem, own_for_irb), directory, name, *found[name])
    failed = 0
    for name, (want, got) in zip(chosen, pool.map(both, chosen)):
        if want == got:
            print(f"ok   {name}")
            continue
        failed += 1
        print(f"FAIL {name}")
        print("\n".join(difflib.unified_diff(want.splitlines(), got.splitlines(), "ruby", "boule", lineterm="")))
print(f"{len(chosen) - failed} of {len(chosen)} the same, with debug {version}")
sys.exit(failed > 0)
