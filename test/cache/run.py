#!/usr/bin/env python3
"""The compile cache: what a run leaves there, and that the next run uses it. First in a directory that BOULE_CACHE names, then in the
default one. usage: run.py  (set BOULE as in test/common.py)"""
import os, pathlib, re, resource, subprocess, sys, tempfile, time
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE

failed = 0


def check(name, ok, got=""):
    global failed
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else f": {got}"))


def files(directory):
    return {f.name: (f.stat().st_mtime_ns, f.stat().st_ino, f.stat().st_size) for f in directory.iterdir()}


with tempfile.TemporaryDirectory() as t:
    t = pathlib.Path(t)

    def twice(name, source, want):
        """Runs a program twice with a cache of its own. Gives the files after each run and what BOULE_TIME says of each."""
        script, cache = t / f"{name}.rb", t / name
        cache.mkdir()
        script.write_text(source)
        runs = []
        for _ in range(2):
            env = {**os.environ, "BOULE_CACHE": str(cache), "BOULE_TIME": "1"}
            r = subprocess.run([*BOULE, str(script)], env=env, capture_output=True, text=True)
            check(f"{name}: output", (r.returncode, r.stdout) == (0, want), r.stdout + r.stderr)
            runs.append((files(cache), "cache hit" in r.stderr))
        check(f"{name}: no temporary files", not any(f.endswith(".tmp") for f in runs[1][0]), list(runs[1][0]))
        check(f"{name}: the second run writes nothing", runs[0][0] == runs[1][0], runs)
        return runs

    runs = twice("plain", "def m(x) = x + 1\nputs m(1)\n", "2\n")
    check("plain: compiled, then from the cache", [hit for _, hit in runs] == [False, True], runs)

    # the DLL has the compiler's scopes as text
    runs = twice("binding", "x = 1\nputs binding.local_variable_get(:x)\n", "1\n")
    check("binding: from the cache", [hit for _, hit in runs] == [False, True], runs)

    # a block that is asked for its Binding: the method in the DLL does not keep x
    if os.environ.get("BOULE_STEPS") != "0":
        twice("asked", "eval 'def other(&b) = b.binding'\ndef a(q) = (x = 1; other { 2 }.eval('[q, x]'))\np Array.new(200) { a(3) }.tally\n", "{[3, 1] => 200}\n")

    # the string sees the variables
    source = "X = 1\ndef a = (x = 2; %s)\ndef b = (%s; 6)\np a, b\n"
    for name, call in (("method_eval", "method(:eval).call('%s')"), ("splat_eval", "eval(*['%s'])"), ("alias_eval", "my_eval('%s')")):
        alias = "alias my_eval eval\n" if "alias" in name else ""
        runs = twice(name, alias + source % (call % "[x, X]", call % "return 5"), "[2, 1]\n5\n")
        check(f"{name}: from the cache", [hit for _, hit in runs] == [False, True], runs)

    # it sees none here, so the cache makes no difference
    twice("sent_eval", "X = 1\ndef a(m) = (x = 2; send(m, 'X') + send(m, 'defined?(x) ? 9 : 1'))\np a(:eval)\n", "2\n")

    # whose class only shows when the program runs
    twice("backtrace", "module A; end\ndef A.x = [1].each { raise 'y' }\nbegin\n  A.x\nrescue => e\n  puts e.backtrace_locations.map(&:label)\nend\n", "block in A.x\nArray#each\nA.x\n<main>\n")

    # what ruby2_keywords adds to the parameters
    source = "ruby2_keywords def m(*a, &b) = a\nTracePoint.new(:call) { |t| p t.parameters }.enable { m(1) }\n"
    runs = twice("marked", source, "[[:rest, :a], [:keyrest, :**], [:block, :b]]\n")
    check("marked: from the cache", [hit for _, hit in runs] == [False, True], runs)

    # the third call of a method takes it from the DLL, with the same literals and the same name in backtraces
    source = """# frozen_string_literal: true
K = Class.new { def literals(n) = [/a/, /a/, /#{n}/o, 1..3, (1..3), 2**0 + 0x10000000000000000, "x", 1r, n > 0 ? literals(n - 1) : nil] }
k = K.new
all = Array.new(3) { k.literals(0) } + [k.literals(3)]
p all.transpose.map { |x| x.uniq(&:__id__).size }, all.map { |x| x[0].equal?(x[1]) }
p all[3].last.first(8).zip(all[0]).map { |a, b| a.equal?(b) }
class K; def fails = raise("x"); end
p Array.new(4) { k.fails rescue $!.backtrace_locations[0].label }
def defines = self.class.class_eval { def made = caller_locations(0, 1)[0].label }
4.times { defines; puts made }
"""
    want = "[1, 1, 1, 1, 1, 4, 1, 1, 2]\n[false, false, false, false]\n[true, true, true, true, true, false, true, true]\n"
    want += '["K#fails", "K#fails", "K#fails", "K#fails"]\n' + "Object#made\n" * 4
    runs = twice("literals", source, want)
    check("literals: from the cache", [hit for _, hit in runs] == [False, True], runs)

    # the same file again: its literals do not change after some calls, and a Regexp with the option o has the new value
    (t / "again.part.rb").write_text("def once(x) = /#{x}/o\ndef same = [/ab/, 1..3]\ndef plain = __method__\ndef late = [/c/, 2..4]\n")
    source = """4.times do |i|
  before = method(:late) if i > 0
  load "#{__dir__}/again.part.rb"
  all = Array.new(6) { same }
  p Array.new(6) { once("v#{i}").source }.uniq, all.transpose.map { |x| x.uniq(&:__id__).size }, Array.new(4) { plain }.uniq
  late
  p Array.new(5) { before.call }.transpose.map { |x| x.uniq(&:__id__).size } if before
end
"""
    want = "".join(f'["v{i}"]\n[1, 1]\n[:plain]\n' + "[1, 1]\n" * (i > 0) for i in range(4))
    twice("again", source, want)
    twice("again busy", source.replace("4.times do |i|", "(0..3).each do |i|\n  200.times { i.hash }"), want)
    hot = (t / "again.part.rb").read_text() + "200.times { |i| i.hash }\n"
    (t / "again.part.rb").write_text(hot)
    twice("again hot", source, want)

    # the literals of a def in a method, which the DLL has elsewhere
    source = """def a = Class.new { def l = [/k/, 2..5]; def once(x) = /#{x}/o }
def b = (def c = /k/; c)
def o = Object.new.tap { |o| def o.l = 1..4 }
p Array.new(5) { a.new.l }.transpose.map { |x| x.uniq(&:__id__).size }, Array.new(5) { a.new.once(it).source }.uniq.size
p Array.new(5) { b }.uniq(&:__id__).size, Array.new(5) { o.l }.uniq(&:__id__).size
"""
    twice("inner", source, "[1, 1]\n1\n1\n1\n")

    # threads that load a file at the same time, each with its own value of a Regexp
    (t / "threads.part.rb").write_text("class << $mine[Thread.current]\n  def once(x) = /#{x}/o\n  def same = [/l/, 1..4]\nend\n")
    source = """$mine = {}.compare_by_identity
bad = 40.times.count do |k|
  go = false
  threads = Array.new(4) { |i| Thread.new { Thread.pass until go; load "#{__dir__}/threads.part.rb"; m = $mine[Thread.current]; Array.new(4) { [m.once("t#{k}_#{i}").source, *m.same.map(&:__id__)] }.uniq } }
  threads.each { |x| $mine[x] = Object.new }
  go = true
  threads.map(&:value).each_with_index.any? { |x, i| x.size != 1 || x[0][0] != "t#{k}_#{i}" }
end
p bad
"""
    twice("threads", source, "0\n")

    # a list of methods that is damaged is not used, and the file is written again
    source = "def one = /a/\np Array.new(5) { one }.uniq(&:__id__).size\n"
    twice("places", source, "1\n")
    part = next((t / "places").rglob("*.src"))
    whole = part.read_bytes()
    part.write_bytes(whole[:-1] + b"~")
    r = subprocess.run([*BOULE, str(t / "places.rb")], env={**os.environ, "BOULE_CACHE": str(t / "places")}, capture_output=True, text=True)
    check("places: damaged", (r.stdout, part.read_bytes() == whole) == ("1\n", True), r.stdout + r.stderr)

    # a file with a block that was compiled comes from the DLL as a whole. A run can find that out in a file that it has from the cache
    def mark(name):
        return [(t / name / f).read_bytes().split(source.encode(), 1)[1][:1] for f in files(t / name) if f.endswith(".src")]

    source = "def add(n) = (s = 0; n.times { |i| s += i.hash & 0 }; s)\nputs add(1000)\n"
    twice("busy", source, "0\n")
    check("busy: noted", mark("busy") == [b"\2"], mark("busy"))
    source = "puts [1, 2].sum { |i| i * 2 }\n"
    twice("calm", source, "6\n")
    check("calm: noted", mark("calm") == [b"\1"], mark("calm"))
    source = "(ENV['TIMES'] || 1).to_i.times { |i| i.hash }\n(ENV['TIMES'] || 1).to_i.times.each { |i| i.hash }\n"
    (t / "later.rb").write_text(source)
    (t / "later").mkdir()
    marks = []
    for more in ({}, {}, {"TIMES": "1000"}, {}):
        subprocess.run([*BOULE, str(t / "later.rb")], env={**os.environ, "BOULE_CACHE": str(t / "later"), **more})
        marks += mark("later")
    check("later: noted", marks == [b"\1", b"\1", b"\2", b"\2"], marks)

    # a variable whose name takes two UTF-16 units
    runs = twice("name", "\U0001d4ea = 1\nputs binding.local_variables.size\n", "1\n")
    check("name: from the cache", [hit for _, hit in runs] == [False, True], runs)

    # one that requires another
    (t / "other.rb").write_text("def other = eval('1 + 1')\n")
    runs = twice("requires", "require_relative 'other'\nputs other\n", "2\n")
    check("requires: the main file from the cache", runs[1][1], runs)

    script = t / "plain.rb"
    for name, cache in (("a relative path", "relative"), ("no such directory", "missing"), ("a directory that cannot be written to", "/proc")):
        (t / "relative").mkdir(exist_ok=True)
        for _ in range(2):
            r = subprocess.run([*BOULE, str(script)], cwd=t, env={**os.environ, "BOULE_CACHE": cache}, capture_output=True, text=True)
            check(f"{name}: output", (r.returncode, r.stdout, r.stderr) == (0, "2\n", ""), r.stdout + r.stderr)
    check("a relative path: used", len(files(t / "relative")) == 2, files(t / "relative"))
    check("no such directory: not made", not (t / "missing").exists())

    def run(script, cache, limit=None):
        """Says whether the program came from the cache. With a limit, no file can get larger, which fails as on a full disk."""
        env = {**os.environ, "BOULE_CACHE": str(cache), "BOULE_TIME": "1"}
        more = {}
        if limit:
            env["DOTNET_EnableWriteXorExecute"] = "0"  # .NET makes a large file for it
            more = dict(restore_signals=False, preexec_fn=lambda: resource.setrlimit(resource.RLIMIT_FSIZE, (limit, limit)))
        r = subprocess.run([*BOULE, str(script)], env=env, capture_output=True, text=True, **more)
        check(f"{cache.name}: output", (r.returncode, r.stdout) == (0, "2\n"), r.stdout + r.stderr)
        return "cache hit" in r.stderr

    # the DLL does not fit; the DLL fits, but the source does not
    large = t / "large.rb"
    large.write_text("# " + "x" * 200_000 + "\nputs 2\n")
    for name, script_, limit in (("no space for the DLL", script, 1000), ("no space for the source", large, 100_000)):
        cache = t / name
        cache.mkdir()
        run(script_, cache, limit)
        check(f"{name}: nothing left", not files(cache), files(cache))
        check(f"{name}: used when there is space again", [run(script_, cache) for _ in range(2)] == [False, True])

    # ---- the list of what a large program uses at its start
    parts = t / "parts"
    parts.mkdir()
    for i in range(60):
        (parts / f"p{i}.rb").write_text(f"class P{i}\n  X = %w[a b].map {{ it * {i} }}\n  def self.sum(x) = x.sum {{ it.size }}\n  def self.unused = {i}\nend\n")
    many, cache = t / "many.rb", t / "list"
    cache.mkdir()
    many.write_text(f"60.times {{ require_relative \"parts/p#{{it}}\" }}\nputs 60.times.sum {{ c = Object.const_get(\"P#{{it}}\"); c.sum(c::X) }}\nsleep 0.5\n")

    def large(*arguments, program=many):
        """How many methods were ready before the program needed them."""
        r = subprocess.run([*BOULE, str(program), *arguments], env={**os.environ, "BOULE_CACHE": str(cache), "BOULE_TIME": "1"}, capture_output=True, text=True)
        check("list: output", (r.returncode, r.stdout) == (0, "3540\n"), r.stdout + r.stderr)
        return int((re.findall(r"(\d+) prepared", r.stderr) or [0])[0])

    def lists():
        return {f: at for f, at in files(cache).items() if f.startswith("start_")}

    check("list: nothing to prepare", [large(), len(lists()), large()] == [0, 0, 0])
    large()  # in the run before this one, files ran step by step without their DLLs, so the list has only their names
    before = lists()
    # the constructor and the code of 61 files, 60 classes and 60 methods, and their literals
    check("list: used in the next run", len(before) == 1 and large() > 360, before)
    check("list: not written again", lists() == before, lists())
    check("list: another command", [large("server"), len(lists()), large("server") > 0] == [0, 2, True] and large("server", "-p", "80") > 360, lists())
    check("list: no command", large("a.txt") > 360 and large("--server") > 360 and len(lists()) == 2, lists())
    check("list: after bundle exec", [large("exec", "a", "b", "c"), large("exec", "a", "c"), len(lists())] == [0, 0, 4], lists())
    (parts / "p7.rb").write_text((parts / "p7.rb").read_text() + "# changed\n")
    old = next(iter(before))
    check("list: a changed file", [large() > 350, large() > 350, lists()[old] != before[old]] == [True] * 3, lists())
    for name, damage in (("no text", b"\xff\0 1\n\n \n"), ("wrong numbers", None), ("another directory", b"../list/x.dll 2000002\n/etc/passwd 1")):
        whole = (cache / old).read_bytes()
        (cache / old).write_bytes(whole.replace(b" 20000", b" 20009").replace(b" 2000002", b" 1") if damage is None else damage)
        large()
        check(f"list: {name}", (cache / old).read_bytes() == whole)
    whole = (cache / old).read_bytes()
    ending = t / "ending.rb"
    ending.write_text(many.read_text() + "case ARGV[0]\nwhen 'term' then Process.kill(:TERM, $$); sleep\nwhen 'many' then o = Object.new; 100_000.times { class << o; self; end }\nend\n")
    subprocess.run([*BOULE, str(ending)], env={**os.environ, "BOULE_CACHE": str(cache)}, capture_output=True)
    sizes = {}
    for how in ("term", "many"):
        others = lists()
        r = subprocess.run([*BOULE, str(ending), how], env={**os.environ, "BOULE_CACHE": str(cache)}, capture_output=True, text=True)
        sizes[how] = [at[2] for f, at in lists().items() if f not in others]
        check(f"list: {how}: output", (r.returncode, r.stdout) == (-15 if how == "term" else 0, "3540\n"), r.stdout + r.stderr)
    check("list: after a signal", len(sizes["term"]) == 1, sizes)
    check("list: each class once", len(sizes["many"]) == 1 and sizes["many"][0] < len(whole) * 1.1, sizes)
    (cache / old).write_bytes(whole * 3)
    large()
    check("list: not a much shorter one", (cache / old).read_bytes() == whole * 3)
    os.utime(cache / old, (time.time() - 8 * 86400,) * 2)
    large()
    check("list: but after a week", (cache / old).read_bytes() == whole)
    for i in range(40):
        (cache / f"start_{i}.txt").write_text("")
        os.utime(cache / f"start_{i}.txt", (time.time() - 60 - i,) * 2)
    large("new")
    left = lists()
    check("list: the last 30", len(left) == 30 and old in left and "start_39.txt" not in left, left)
    check("list: no temporary files", not any(f.endswith(".tmp") for f in files(cache)), files(cache))

    if os.geteuid() == 0:
        print("skip files that cannot be read: root can read all")
    else:
        for name, ending in (("a source that cannot be read", ".src"), ("a DLL that cannot be read", ".dll")):
            cache = t / name
            cache.mkdir()
            run(script, cache)
            next(f for f in cache.iterdir() if f.suffix == ending).chmod(0)
            check(f"{name}: not used", not run(script, cache))

    # ---- the default directory
    home = t / "home"
    home.mkdir()
    base = {k: v for k, v in os.environ.items() if k not in ("BOULE_CACHE", "XDG_CACHE_HOME", "RUBYOPT")} | {"BOULE_TIME": "1"}
    usual = home / ("Library/Caches" if sys.platform == "darwin" else ".cache") / "boule"
    other = t / "library.rb"
    slow = t / "slow.rb"  # programs save nothing in their first half second, and then beside the program
    slow.write_text("require_relative 'library'\n4.times { answer }\nputs answer\nsleep 1.5\n")

    def start(program=slow, **env):
        env = {k: str(v) for k, v in {**base, "HOME": home, **env}.items() if v is not None}
        return subprocess.Popen([*BOULE, str(program)], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)

    def end(name, process, want="1\n"):
        out, err = process.communicate()
        check(f"{name}: output", (process.returncode, out, err.count("\n")) == (0, want, 1), out + err)
        return "cache hit" in err

    def saved(directory=usual):
        return sorted(p for p in directory.rglob("*") if p.is_file())

    other.write_text("def answer = 1\n")
    end("a short program", start(script), "2\n")
    end("switched off", start(BOULE_CACHE="off"))
    end("switched off with an empty name", start(BOULE_CACHE=""))
    end("no home directory", start(HOME=None))
    end("a home directory that does not exist", start(HOME=t / "nobody"))
    check("nothing saved by these", not list(home.iterdir()) and not (t / "nobody").exists(), list(home.iterdir()))

    hits = [end("by default", start()) for _ in range(2)]
    check("by default: compiled, then from the cache", hits == [False, True], hits)
    check("by default: a DLL and its source for each file", sorted(p.suffix for p in saved()) == [".dll"] * 2 + [".src"] * 2, saved())
    check("by default: only for the user", usual.stat().st_mode & 0o777 == 0o700, oct(usual.stat().st_mode))
    end("XDG_CACHE_HOME", start(XDG_CACHE_HOME=t / "xdg"))
    check("XDG_CACHE_HOME: used", len(saved(t / "xdg/boule")) == 4)

    other.write_text("def answer = 2\n")
    counts = [end("a changed file", start(), "2\n") and len(saved()) for _ in range(2)]
    check("a changed file: compiled again", counts == [6, 6], counts)

    for p in saved():
        p.unlink()
    end("DLLs", start(), "2\n")
    dlls = {p: p.stat().st_size for p in saved() if p.suffix == ".dll"}
    for name, damage in (("cut off", lambda b: b[:1000]), ("overwritten", lambda b: b[:600] + b"\xff" * 2000 + b[2600:])):
        for p in dlls:
            p.write_bytes(damage(p.read_bytes()))
        hits = [end(f"DLLs {name}", start(), "2\n") for _ in range(2)]
        # only a method that is called for the third time needs the DLL
        library = [p for p in dlls if p.with_name(p.name + ".src").read_bytes().startswith(b"def answer")]
        check(f"DLLs {name}: written again", hits == [True, True] and [p.stat().st_size for p in library] == [dlls[p] for p in library] != [], hits)

    # another build, or options that change the code
    end("another build", start(BOULE_LOOPS="0"), "2\n")
    check("another build: a directory of its own", len(list(usual.iterdir())) == 2, list(usual.iterdir()))

    old, recent, large = usual / "old", usual / "recent", usual / "large"
    for directory in (old, recent, large):
        directory.mkdir()
        with open(directory / "x.dll", "wb") as f:
            f.truncate(600_000_000 if directory == large else 10)
    os.utime(old, (0, time.time() - 40 * 86400))
    abandoned, unfinished = (next(iter(dlls)).parent / f"{name}.dll.0.tmp" for name in ("abandoned", "unfinished"))
    abandoned.touch()
    unfinished.touch()
    os.utime(abandoned, (0, time.time() - 7200))
    other.write_text("def answer = 3\n")
    end("room", start(), "3\n")
    check("room: made", (old.exists(), recent.exists(), large.exists()) == (False, True, False), list(usual.iterdir()))
    check("room: only old temporary files removed", (abandoned.exists(), unfinished.exists()) == (False, True))
    unfinished.unlink()

    other.write_text("def answer = 4\n")
    for process in [start() for _ in range(8)]:
        end("many at the same time", process, "4\n")
    check("many at the same time: no temporary files", all(p.suffix in (".dll", ".src") for p in saved()), saved())
    check("many at the same time: from the cache", end("many at the same time", start(), "4\n"))

    usual.chmod(0o777)
    check("others can write there: not used", not end("others can write there", start(), "4\n"))
    usual.chmod(0o700)
    # one that only comes when the program runs may be somebody else's
    late = t / "late"
    late.mkdir()
    slow.write_text(f"File.rename('{usual.as_posix()}', '{late.as_posix()}/boule')\nrequire_relative 'library'\nputs answer\n")
    check("a directory that comes later: not used", not end("a directory that comes later", start(XDG_CACHE_HOME=late), "4\n"))
    (late / "boule").rename(usual)
    slow.write_text("require_relative 'library'\nputs answer\nsleep 1.5\n")

    # the program's own methods must not notice that a file is saved
    other.write_text("def answer = [1r, 2.5r, 3i, 2ri]\n")
    slow.write_text("$main = Thread.current\nclass Integer\n  alias same ==\n  def ==(o) = same(o) || (Thread.current.equal?($main) ? false : self == o)\nend\nrequire_relative 'library'\nputs answer.inspect\nsleep 1.5\n")
    numbers = "[(1/1), (5/2), (0+3i), (0+(2/1)*i)]\n"
    end("a redefined method", start(), numbers)
    check("a redefined method: from the cache", end("a redefined method", start(), numbers))
    other.write_text("def answer = 4\n")
    slow.write_text("require_relative 'library'\nputs answer\nsleep 1.5\n")
    end("after it", start(), "4\n")

    if os.geteuid() == 0:
        os.chown(usual, 1, 1)
        check("it belongs to somebody else: not used", not end("it belongs to somebody else", start(), "4\n"))

    if pathlib.Path("/dev/full").exists():
        end("a cache directory that cannot be made", start(XDG_CACHE_HOME="/dev/full"), "4\n")

    process = subprocess.run([*BOULE, "-e", "sleep 1; eval 'puts 5'"], env={**base, "HOME": str(home), "XDG_CACHE_HOME": str(t / "one-off")}, capture_output=True, text=True)
    check("-e: not saved", process.stdout == "5\n" and not (t / "one-off").exists(), process.stdout + process.stderr)

# ---- `gem install` and `bundle install` compile the files of the gems
with tempfile.TemporaryDirectory() as t:
    t = pathlib.Path(t).resolve()
    gem = t / "tidy"
    for name, text in {
        "tidy.gemspec": "Gem::Specification.new('tidy', ENV['VERSION'] || '1.0') { |s| s.authors = ['a']; s.summary = 's'; s.files = Dir['{lib,app}/**/*.rb'] }\n",
        "lib/tidy.rb": "require 'tidy/types'\nrequire 'tidy/warned'\nrequire 'tidy/data'\nload File.join(__dir__, '../app/post.rb')\nTidy = [Types.new.twice(2), WARNED, Post]\n",
        "lib/tidy/types.rb": "class Types\n  #: (Integer) -> Integer\n  def twice(x) = eval('x * 2')\nend\n",
        "lib/tidy/warned.rb": "WARNED = 1\nx = [1].frozen? if y = 2\n",  # programs are to see the warning
        "lib/tidy/data.rb": "DATA_ = 1\n__END__\nmore\n",
        "lib/tidy/broken.rb": "def <%= name %>\n",
        "app/post.rb": "class Post; end\n",
    }.items():
        (gem / name).parent.mkdir(parents=True, exist_ok=True)
        (gem / name).write_text(text)
    boule = BOULE[:-1] if BOULE[-1] == "run" else BOULE  # `boule run` has no `gem`
    want = {"tidy.rb", "types.rb", "post.rb"}
    (t / "main.rb").write_text("require 'tidy'\np Tidy\nsleep 1.5\n")

    def command(home, *arguments, cwd=t, status=0, **more):
        env = {k: v for k, v in os.environ.items() if not k.startswith(("BUNDLE", "GEM", "RUBY", "XDG"))} | {"HOME": str(home), "LOCALAPPDATA": str(home)}
        env.pop("BOULE_CACHE", None)
        r = subprocess.run([*boule, *arguments], cwd=cwd, env=env | more, capture_output=True, text=True)
        check(f"{home.name}: {' '.join(arguments[:2])}", r.returncode == status, r.stdout + r.stderr)
        return r.stdout + r.stderr

    def sources(home):
        """The DLLs by what they are made of."""
        place = home / ("cache" if os.name == "nt" else "Library/Caches" if sys.platform == "darwin" else ".cache")
        known = {f.name: f.read_bytes() for f in gem.rglob("*.rb")}
        # after the source, each has a byte 1 or 2 and the names of the methods
        return {
            name: f.with_suffix("").stat().st_mtime_ns
            for f in place.rglob("*.src")
            for name, source in known.items()
            if f.read_bytes().startswith((source + b"\1", source + b"\2"))
        }

    def used(home, *arguments, **more):
        """Runs a program with the gem for the first time. Whether it had nothing left to compile."""
        before = sources(home)
        check(f"{home.name}: what is compiled", set(before) == want, before)
        out = command(home, *arguments, **more)
        check(f"{home.name}: the program", "[4, 1, Post]" in out and out.count("warning: ") == 1, out)
        check(f"{home.name}: used", sources(home) == before, sources(home))

    homes = {name: t / name for name in ("by_gem", "by_bundle", "by_path", "failed", "off")}
    for home in homes.values():
        home.mkdir()
    command(homes["by_gem"], "gem", "build", "tidy.gemspec", cwd=gem)
    out = command(homes["by_gem"], "gem", "install", "--local", str(gem / "tidy-1.0.gem"))
    check("by_gem: no warnings of the files", "warning" not in out and "1 gem installed" in out, out)
    used(homes["by_gem"], "main.rb")
    command(homes["off"], "gem", "install", "--local", str(gem / "tidy-1.0.gem"), BOULE_CACHE="off")
    check("off: nothing compiled", not sources(homes["off"]), sources(homes["off"]))

    for arguments in (["init", "-q"], ["add", "."], ["-c", "user.name=a", "-c", "user.email=a", "-c", "commit.gpgsign=false", "commit", "-qm", "a"]):
        subprocess.run(["git", *arguments], cwd=gem, check=True)
    (t / "app").mkdir()
    (t / "app/Gemfile").write_text(f"gem 'tidy', git: 'file://{'/' if os.name == 'nt' else ''}{gem.as_posix()}'\n")
    command(homes["by_bundle"], "bundle", "install", cwd=t / "app")
    used(homes["by_bundle"], "-rbundler/setup", str(t / "main.rb"), cwd=t / "app")
    (t / "app/Gemfile").write_text(f"gem 'tidy', path: '{gem.as_posix()}'\n")
    (t / "app/Gemfile.lock").unlink()
    command(homes["by_path"], "bundle", "install", cwd=t / "app")
    check("by_path: nothing compiled", not sources(homes["by_path"]), sources(homes["by_path"]))

    # many files, and then the command fails: it does not wait for them
    many = t / "many"
    (many / "lib").mkdir(parents=True)
    for i in range(400):
        (many / f"lib/many{i}.rb").write_text(f"class Many{i}\n" + "".join(f"  def m{j}(x) = [x].map {{ it + {j} }}\n" for j in range(60)) + "end\n")
    (many / "many.gemspec").write_text("Gem::Specification.new('many', '1.0') { |s| s.authors = ['a']; s.summary = 's'; s.files = Dir['lib/*.rb'] }\n")
    command(homes["failed"], "gem", "build", "many.gemspec", cwd=many)
    out = command(homes["failed"], "gem", "install", "--local", str(many / "many-1.0.gem"), "no_such_gem", status=2)
    check("failed: does not wait", "1 gem installed" in out and "Compiling" not in out, out)
    out = command(homes["failed"], "gem", "install", "--local", str(many / "many-1.0.gem"))
    check("succeeded: waits", "Compiling" in out, out)

sys.exit(failed > 0)
