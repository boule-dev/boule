#!/usr/bin/env python3
"""Runs commands with the options of CRuby's `ruby` on Boule and on the reference Ruby, and compares output and exit status.

usage: run.py
"""
import concurrent.futures as cf, os, pathlib, re, shlex, shutil, signal, subprocess, sys, tempfile, time
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, RUBY

FILES = {
    "d/lib1.rb": "puts :lib; $lib = 1\n",
    "in": "a b c\nd e f\n",
    "a.rb": "p $0, ARGV, __FILE__\n",
    "s.rb": "p DATA.class, DATA.read, $0, __FILE__, __dir__\n__END__\nzz\n",
    "w.rb": "#!/usr/bin/env ruby -w -Id\np $VERBOSE\nrequire 'lib1'\n",
    "x.rb": "junk\n#!/usr/bin/ruby -w\np __LINE__, $VERBOSE, DATA.class, DATA.pos, DATA.read\n__END__\nd\n",
    "sh.rb": "#!/bin/sh\nexec ruby -x \"$0\"\n#!ruby\np __LINE__\n",
    "none.rb": "#!/bin/sh\necho\n",
    "bad.rb": "def (\n",
    "level.rb": "#!ruby -w --enable=frozen-string-literal\np $VERBOSE, Warning[:deprecated], 'a'.frozen?\n",
    "option.rb": "#!ruby -Z\n",
    "data_dll.rb": "BEGIN { p DATA.lineno }\nplace = DATA.pos\np DATA.gets, DATA.lineno, DATA.pos - place, DATA.eof?, DATA.read, DATA.eof?, (DATA.write('x') rescue $!.class)\n"
        "DATA.pos = place\np DATA.each_line(chomp: true).to_a, DATA.external_encoding\n__END__\nfirst é\n__END__\n\nlast",
    "heredoc.rb": "x = <<A\n__END__\nA\np x, gets\n__END__\nr1\n",
    "skip.rb": "don't\n__END__\n#!ruby\np gets\n__END__\nr1\n",
    "rest.rb": "p gets, $stdin.read\n__END__\nr1\nr2\n",
    "plain.rb": "p 'a'.frozen?\n",
    "error.rb": "$stdout.sync = true\ndef far_away = 1\nbegin\n  far_awya.foo\nrescue NameError => e\n  puts e.detailed_message, defined?(ErrorHighlight).inspect, defined?(DidYouMean).inspect\nend\nnil.foo\n",
    "error_dll.rb": "total = 1\nputs((totl rescue $!.detailed_message))\ndef sum = (numbers = [1]; numbrs)\nputs((sum rescue $!.detailed_message))\n",
    "error_option.rb": "#!ruby --disable=did_you_mean\nputs (1.tims rescue $!.detailed_message)\n",
    "no_end.rb": "class Dog\n  def bark\n    puts 'woof'\n\n  def sit\n    puts 'sat'\n  end\nend\n",
    "~tilde.rb": "p caller_locations(0)[0].absolute_path == Dir.pwd + '/~tilde.rb'\n",
    "ignored_child.rb": 'trap("CHLD") { $ended = true }\np system("exit 3"), $?.exitstatus\nsleep 0.1\np $ended\n',
    # On macOS, .NET sends USR1 to its own threads when it collects garbage, and the system does not know the sender of two signals at once
    "usr1.rb": "got = Hash.new(0)\n%w[TTIN USR1].each { |s| trap(s) { got[s] += 1 } }\ndef now = Process.clock_gettime(Process::CLOCK_MONOTONIC)\n"
    "Thread.new { loop { Array.new(1000) { 'a' * 100 }; GC.start } }\n"
    "20.times { |n| system('kill -TTIN $PPID; kill -USR1 $PPID'); till = now + 5; sleep 0.001 until got.values == [n + 1] * 2 || now > till; break if now > till }\n"
    "sleep 0.1\np got.sort\n",
    "two_signals.rb": "$stdout.sync = true\ndef now = Process.clock_gettime(Process::CLOCK_MONOTONIC)\n"
    "at_exit { puts 'begins'; till = now + 0.02; nil until now > till; puts 'ends' }\nputs 'ready'\nsleep\n",
    "rescued_signal.rb": "$stdout.sync = true\ndef now = Process.clock_gettime(Process::CLOCK_MONOTONIC)\n"
    "begin; puts 'ready'; sleep; rescue SignalException; puts 'begins'; till = now + 0.05; nil until now > till; end\n",
    "ignored.rb": "def int = (system('kill -INT %d' % $$); sleep 2)\np trap('INT') { throw :trapped }\ncatch(:trapped) { int; p :nothing }\ntrap('INT', 'DEFAULT')\nbegin; int; p :nothing; rescue Interrupt => e; p e; end\n",
}
# [NAME=value ...] [arguments] [< standard input]
COMMANDS = r"""
a.rb 1 -x --y
-- a.rb 1
./a.rb 5
~tilde.rb
-e 'p __FILE__, __dir__, $0, ARGV' a -b
-e 'p 1' -e 'p __LINE__'
-e 'require_relative "d/lib1"; p binding.source_location'
-e 'p(eval("__FILE__"), TOPLEVEL_BINDING.local_variables); a = 1'
-e 'p $LOAD_PATH.include?("."), $;, $-i'
-e 'raise "x"'
-e 'exit 3'
-I d -r lib1 -e 'p $lib, $:.first'
-Id -rlib1 -e 'p 2'
-I /tmp:/usr -I /etc -e 'p $:.first(3)'
RUBYLIB=/usr -I /tmp -e 'p $:.first(2)'
-r ./d/lib1 -e 'p 1'
-r
-e
-Z
--nope
nofile.rb
d
- 1 < s.rb
< s.rb
< rest.rb
< heredoc.rb
-x < skip.rb
-ne 'print if /d/' < in
-pe 'gsub(/[a-c]/) { $&.upcase }; sub("d", "X")' in
-ne 'chomp; p $_; chop; p $_; p chomp("b")' in
-e 'p respond_to?(:gsub, true), respond_to?(:chop, true)'
-ne '$_ = nil; begin; chop; rescue TypeError => e; p e.message; end' in
-l -0 -e 'p $\, $/, $/.encoding'
-0x61 -e 1
-0777 -ne 'p $_' in
-00 -ne 'p $_' in
-ne 'p $_' in
-pe '$_.upcase!' < in
-lpe '$_ = $_.size.to_s' < in
-lane 'print $F.reverse.join(" ")' < in
-i.bak -pe 'BEGIN { $f = "ip#{$$}"; File.write($f, "a:b\nc"); ARGV << $f }; END { $stdout.flush; STDOUT.puts $-i, *Dir[$f + "*"].map { |f| File.read(f).inspect } }; $_.upcase!'
-ne 'BEGIN { $f = "ip#{$$}"; File.write($f, "a:b\nc"); ARGV << $f }; END { $stdout.flush; STDOUT.puts $-i, *Dir[$f + "*"].map { |f| File.read(f).inspect } }; puts $_' -i
-F: -ai -lne 'BEGIN { $f = "ip#{$$}"; File.write($f, "a:b\nc"); ARGV << $f }; END { $stdout.flush; STDOUT.puts $-i, *Dir[$f + "*"].map { |f| File.read(f).inspect } }; p $F' -W1
-p -i -e 'BEGIN { $f = "ip#{$$}"; File.write($f, "a:b\nc"); ARGV << $f }; END { $stdout.flush; STDOUT.puts $-i, *Dir[$f + "*"].map { |f| File.read(f).inspect } }; exit if $. == 2'
-i -pe 'STDOUT.sync = true' < in
-i -e 'ARGV.push "-"; p gets, ARGF.filename, ARGF.eof? rescue p $!' < in
RUBYOPT=-i -e 1
-F'b|e' -ane 'p $F' < in
-lne 'p $_; END { p $. }' in in
-0777 -ne 'p $_' < in
-l -0141 -ne 'p $_' < in
-00 -e 'p $/'
-le 'print 1; print 2; p $\, $-l, $-a, $-p'
-c a.rb
-r./d/lib1 -c a.rb
-x x.rb
link.rb
/dev/stdin < s.rb
sh.rb
none.rb
w.rb
-w -e 'p $VERBOSE, $-W, Warning[:deprecated]'
-W0 -e 'p $VERBOSE, Warning[:deprecated], Warning[:experimental]; warn "x"'
-W1 -e 'p $VERBOSE'
-W -e 'p $VERBOSE'
-w -W0 -e 'p $VERBOSE, Warning[:deprecated]'
-W0 -w -e 'p $VERBOSE, Warning[:deprecated]'
-W:no-deprecated -w -e 'p Warning[:deprecated]'
-W:Deprecated -W0 -e 'p Warning[:deprecated]'
-W:no-deprecated level.rb
option.rb
-I d -C d -e 'p $:.first.end_with?("/d/d")'
RUBYLIB=d -e 'p $:.first'
-E nope -e 1
-E '' -e 1
-E euc-jp -e 'p ARGV[0].encoding, ARGV[0].frozen?' x
-Kuw -e 1
--disable=g -e 'p defined?(Gem)'
--enable=f-s plain.rb
--enable=foo -e 'p 1'
--enable= -e 'p 1'
--disable-gems -e 'require "rubygems"; p defined?(Gem)'
RUBYOPT=--enable=frozen-string-literal --disable=frozen-string-literal plain.rb
RUBYOPT=--disable=frozen-string-literal --enable=frozen-string-literal plain.rb
RUBYOPT=--disable-gems --enable-gems -e 'p defined?(Gem)'
RUBYOPT=--enable-gems --disable-gems -e 'p defined?(Gem)'
RUBYOPT=--backtrace-limit=1 --backtrace-limit=3 -e 'p Thread::Backtrace.limit'
RUBYOPT=-W:no-deprecated -W:deprecated -e 'p Warning[:deprecated]'
RUBYOPT=-W:no-deprecated -w -e 'p Warning[:deprecated]'
RUBYOPT='-W0 --verbose' -e 'p $VERBOSE'
RUBYOPT='-E euc-jp -E utf-8' -e 1
RUBYOPT='-E euc-jp' -E utf-8 -e 'p Encoding.default_external'
RUBYOPT=-Z -e 1
-W:no-experimental -W:performance -e 'p Warning[:experimental], Warning[:performance]'
-W:foo -e 1
-C d -e 'p File.exist?("lib1.rb")'
-E ascii-8bit:utf-8 -e 'p Encoding.default_external, Encoding.default_internal'
-U -e 'p Encoding.default_internal'
-Ku -e 'p __ENCODING__'
--encoding=utf-8 -e 'p Encoding.default_external'
--enable=frozen-string-literal -e 'p "a".frozen?, "a#{1}".frozen?'
--disable-frozen-string-literal -e 'p "a".frozen?'
--disable-gems -e 'p defined?(Gem)'
--disable=gems -e 'gem "x"'
--yjit -e 'p 1'
PATH=. -S a.rb 1
-S nofound
RUBYOPT='-w -Id -rlib1' -e 'p $VERBOSE'
RUBYOPT='-w -Id -rlib1' -rset -e 'p $lib'
RUBYOPT='-w -Id -rlib1' --disable=rubyopt -e 'p $VERBOSE, $lib'
RUBYOPT='w rlib1 -Id' -e 'p $VERBOSE'
RUBYOPT='-r set -W0 r lib1 -I d' -e 'p $VERBOSE, $lib'
RUBYOPT='-w - -W0' -e 'p $VERBOSE'
RUBYOPT='-w -- -W0' -e 'p $VERBOSE'
RUBYOPT='-e 1' -e 'p 2'
RUBYOPT='-Ku' --backtrace-limit=1 -e 'def a(n) = n > 0 ? a(n - 1) : raise("x"); a 5'
-s -e 'p $a_b, $c, ARGV' -- -a-b=1 -c d -e
-s -e 1 -- -a.b
-ne 'BEGIN { p 1 }; END { p $_ }' in
-E utf-8 -E euc-jp -e 1
RUBYOPT=--version -e 'p 2'
RUBYOPT='--disable=gems -W0' -e 'p $VERBOSE, defined?(Gem)'
RUBYOPT=-W0 -w -e 'p $VERBOSE'
RUBYOPT=-d --disable=gems -e 'p $DEBUG, $VERBOSE'
error.rb
--disable-did_you_mean error.rb
--disable-error_highlight error.rb
--disable=did_you_mean,error_highlight error.rb
--disable=did,err error.rb
--disable-gems error.rb
--disable-all error.rb
--disable-all --enable=gems,did_you_mean error.rb
--disable=gems --enable=error_highlight error.rb
error_option.rb
--enable=did_you_mean error_option.rb
RUBYOPT=--disable=error_highlight error.rb
RUBYOPT=--disable=error_highlight --enable=error_highlight error.rb
-e '[1, 2].sun'
no_end.rb
-c no_end.rb
--disable=syntax_suggest no_end.rb
--disable=gems no_end.rb
RUBYOPT=--disable-syntax_suggest no_end.rb
-e 'def a'
< no_end.rb
usr1.rb
-ne 'puts $_.upcsae' in
""".strip().splitlines()

def absolute(command):
    return [os.path.abspath(shutil.which(command[0]) or command[0]), *command[1:]]  # because of cwd and PATH

ruby = absolute([a for a in RUBY if a != "--disable-gems"])
boule = absolute([a for a in BOULE if a != "run"])

def run(program, line, folder):
    line, _, given = line.partition("< ") if re.search(r"(^| )< \S+$", line) else (line, "", "")
    words = shlex.split(line)
    env = {**os.environ, "LC_ALL": "C.UTF-8"}
    while words and (found := re.fullmatch(r"([A-Z]+)=(.*)", words[0], re.S)):
        env[found[1]] = found[2]
        words.pop(0)
    with open(folder / given if given else os.devnull) as stdin:
        r = subprocess.run([*program, *words], stdin=stdin, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, cwd=folder, env=env, encoding="utf8", timeout=60)
    name = re.escape(program[0] if program is ruby else "boule")
    return re.sub(rf"^{name}: ", "ruby: ", r.stdout, flags=re.M), r.returncode

def terminated_around_exec(number, folder):
    """SIGTERM at some moment before, during or after exec has to end the process."""
    p = subprocess.Popen([*boule, "-e", "$stdout.syswrite 'r'; sleep 0.01; exec 'sleep 5'"], stdout=subprocess.PIPE, cwd=folder)
    p.stdout.read(1)
    time.sleep(number % 12 * 0.001) # .NET takes some milliseconds to report the first one
    p.terminate()
    try:
        return p.wait(3) == -signal.SIGTERM
    except subprocess.TimeoutExpired:
        p.kill()
        p.wait()
        return False

def youngest_generation(folder):
    """What eng/launcher.c sets for .NET must not reach the program or its children. What the user has set stays. And the limit
    of 16 MB in boule.runtimeconfig.json must be there: .NET tells the size only if the limit is off. Returns what is wrong."""
    code = ("p ENV['DOTNET_GCgen0size'], `env`[/^DOTNET_GCgen0size=(.*)/, 1]\n"
            "DotNet::System::GC.get_configuration_variables.each { |name, value| puts value if name == 'GCGen0MaxBudget' }\n")
    own = b"hostfxr_main_startupinfo" in (launcher := pathlib.Path(boule[0]).read_bytes()) and b"01000000" in launcher
    sizes = [int(re.match(r"\d+", text := size.read_text())[0]) * (1024 if "M" in text else 1) for size in pathlib.Path("/sys/devices/system/cpu/cpu0/cache").glob("index*/size")]
    wrong = []
    for given, limit in (None, "0"), ("2000000", "0"), (None, None):
        env = {name: value for name, value in os.environ.items() if name not in ("DOTNET_GCgen0size", "DOTNET_GCGen0MaxBudget")}
        env |= ({"DOTNET_GCgen0size": given} if given else {}) | ({"DOTNET_GCGen0MaxBudget": limit} if limit else {})
        got = subprocess.run([*boule, "-e", code], stdout=subprocess.PIPE, cwd=folder, env=env, text=True, timeout=60).stdout.splitlines()
        size = str(16 << 20) if limit is None else str(int(given, 16)) if given else str(16 << 20) if own and max(sizes, default=0) < 32 * 1024 else None
        if got[:2] != [f'"{given}"' if given else "nil"] * 2 or size and got[2:] != [size]:
            wrong.append((given, limit, got))
    return wrong

def profile(folder):
    """Boule's launcher tells .NET not to count what methods with native code do, because Boule's DLLs come with a profile. .NET must use it, the program must not see the variable, and what
    the user has set stays. Returns what is wrong, or None, also for a Boule without that launcher."""
    name = "DOTNET_TieredPGO_InstrumentOnlyHotCode"
    if name.encode() not in pathlib.Path(boule[0]).read_bytes():
        return None
    (folder / "warm.rb").write_text(f"""p ENV['{name}'], `"{'set' if os.name == 'nt' else 'env'}"`[/^{name}=(.*)/, 1]
require "fiddle"
getenv = Fiddle::Handle.new({'"ucrtbase.dll"' if os.name == 'nt' else ''})["getenv"]
p Fiddle::Function.new(getenv, [Fiddle::TYPE_VOIDP], Fiddle::TYPE_VOIDP).call("{name}").then {{ |value| value.null? ? nil : value.to_s }}
till = Process.clock_gettime(Process::CLOCK_MONOTONIC) + 2
[3, 1, 2].map {{ |x| "#{{x}}a".sub("a", "b") }}.sort.join(",") while Process.clock_gettime(Process::CLOCK_MONOTONIC) < till
""")
    for given in None, "1":
        compiled = folder / f"compiled{given}.txt"
        env = {n: v for n, v in os.environ.items() if n != name} | {"DOTNET_JitStdOutFile": str(compiled), "DOTNET_JitDisasmSummary": "1"} | ({name: given} if given else {})
        got = subprocess.run([*boule, "warm.rb"], stdout=subprocess.PIPE, cwd=folder, env=env, text=True, timeout=60).stdout.splitlines()
        own = [line for line in compiled.read_text().splitlines() if "Boule.Runtime." in line]
        counted = sum("[Instrumented Tier1" in line for line in own)
        used = sum("Tier1 with Static PGO" in line for line in own)
        if got != [f'"{given}"' if given else "nil"] * 3 or (not counted if given else counted or not used):
            return given, got, f"{counted} methods counted, {used} with the profile"

def large_objects(folder):
    """What the size of large objects is for .NET, in bytes: System.GC.LOHThreshold in boule.runtimeconfig.json, which .NET rounds down a little."""
    code = "DotNet::System::GC.get_configuration_variables.each { |name, value| puts value if name == 'LOHThreshold' }"
    env = {name: value for name, value in os.environ.items() if name != "DOTNET_GCLOHThreshold"}
    return int(subprocess.run([*boule, "-e", code], stdout=subprocess.PIPE, cwd=folder, env=env, text=True, timeout=60).stdout)

def kept(folder):
    """How many MB stay after things that a program throws away: classes with a method from a string, structs, blocks from symbols"""
    code = """def used = DotNet::System::GC.get_total_memory(true)
def measure(times)
  yield 0
  before = used
  times.times { |i| yield i }
  puts (used - before) >> 20
end
body = "[1, 2].map { |x| x + 1 }; " * 20
measure(100) { |i| c = Class.new; c.class_eval("def m#{i} = (#{body})"); c.new.send("m#{i}") }
measure(3000) { Struct.new(:a, :b).new(1, 2) }
measure(100_000) { [1].map(&"succ".to_sym) }
"""
    return [int(x) for x in subprocess.run([*boule, "-e", code], stdout=subprocess.PIPE, cwd=folder, text=True, timeout=60).stdout.split()]

def compiled_of_file(folder):
    """The same for a file with 100 classes that is required"""
    (folder / "classes.rb").write_text("".join(f"""
class Of{i} < Struct.new(:a)
  LIST = [1, 2, {i}].map {{ |x| x + 1 }}.freeze
  attr_reader :b
  def twice(x) = LIST.sum {{ |y| y * x }}
  begin; Integer("x{i}"); rescue ArgumentError => e; MESSAGE = e.message; end
  [:c, :d].each {{ |name| define_method(name) {{ name }} }}
end
Of{i}.new({i}).twice(2)
""" for i in range(100)))
    code = """def count = DotNet::System::Runtime::JitInfo.get_compiled_method_count(false)
class First < Struct.new(:a); A = [1].map { |x| x }.sum { |x| x }; attr_reader :b; define_method(:c) { 1 }; begin; Integer("x"); rescue ArgumentError => e; e.message; end; end
before = count
require "./classes"
puts count - before
"""
    return int(subprocess.run([*boule, "-e", code], stdout=subprocess.PIPE, cwd=folder, text=True, timeout=60, env={**os.environ, "BOULE_CACHE": "off"}).stdout)

def compiled(folder):
    """How many methods .NET compiles for 100 different strings that run once each: these run step by step"""
    code = """def count = DotNet::System::Runtime::JitInfo.get_compiled_method_count(false)
class Few; end
n = 0
work = proc do |i|
  Few.class_eval("def m#{i}(a, b = a) = [a, b, #{i}]")
  Few.new.send("m#{i}", 1)
  n += eval("n += #{i}; n > #{i} ? 1 : 2")
  n += eval("class Few#{i}; def self.x = #{i}; self; end").x
end
50.times(&work)
before = count
(50...150).each(&work)
puts count - before
"""
    return int(subprocess.run([*boule, "-e", code], stdout=subprocess.PIPE, cwd=folder, text=True, timeout=60).stdout)

with tempfile.TemporaryDirectory() as folder, cf.ThreadPoolExecutor(4) as pool:
    folder = pathlib.Path(folder)
    for name, text in FILES.items():
        (folder / name).parent.mkdir(exist_ok=True)
        (folder / name).write_text(text)
        (folder / name).chmod(0o755)
    (folder / "link.rb").symlink_to("s.rb")
    failed = 0
    for line, want, got in pool.map(lambda c: (c, run(ruby, c, folder), run(boule, c, folder)), COMMANDS):
        if want != got:
            failed += 1
            print(f"FAIL {line}\n  want {want}\n  got  {got}")
    run(boule, "build error_dll.rb -o error_dll.dll", folder)
    if (want := run(ruby, "error_dll.rb", folder)) != (got := run(boule, "error_dll.dll", folder)):
        failed += 1
        print(f"FAIL error_dll.rb from a DLL\n  want {want}\n  got  {got}")
    # the DLL can go into a directory that is not there yet
    run(boule, "build error_dll.rb -o new/deep/error_dll.dll", folder)
    if want != (got := run(boule, "new/deep/error_dll.dll", folder)):
        failed += 1
        print(f"FAIL error_dll.rb from a DLL in a new directory\n  want {want}\n  got  {got}")
    for line, want in {
        "build error_dll.rb -o data_dll.rb/x.dll": "boule build: cannot write data_dll.rb/x.dll: data_dll.rb is a file, not a directory\n",
        "build error_dll.rb -o new": "boule build: cannot write new: it is a directory\n",
        "build error_dll.rb -o new/": "boule build: name the file to write after -o, such as new/error_dll.dll\n",
        "build error_dll.rb -o .": "boule build: name the file to write after -o, such as ./error_dll.dll\n",
        "build nosuch.rb": "boule build: there is no file nosuch.rb\n",
    }.items():
        done = subprocess.run([*boule, *line.split()], cwd=folder, capture_output=True, text=True, timeout=60)
        if (done.returncode, done.stdout, done.stderr) != (1, "", want):
            failed += 1
            print(f"FAIL {line}\n  want {want!r}\n  got  {done}")
    # beside its source, and without it
    want = run(ruby, "data_dll.rb", folder)
    run(boule, "build data_dll.rb -o data_dll.dll", folder)
    for place in "beside", "without":
        if want != (got := run(boule, "data_dll.dll", folder)):
            failed += 1
            print(f"FAIL data_dll.rb from a DLL {place} its source\n  want {want}\n  got  {got}")
        (folder / "data_dll.rb").unlink(missing_ok=True)
    # a DLL that was moved finds what is next to it, also through a link, before what its source would find
    for name, text in {"src/moved.rb": "require_relative 'parts/a'\nrequire_relative 'only'\nFiber.new { require_relative 'parts/b.rb' }.resume\np __FILE__\n"
                       "begin; require_relative 'none'; rescue LoadError; puts $!.message; end\n",
                       "src/parts/a.rb": "p :old\n", "src/only.rb": "p :only_there\n", "app/parts/a.rb": "p :a\nrequire_relative 'c'\n", "app/parts/b.rb": "p :b\n", "app/parts/c.rb": "p :c\n"}.items():
        (folder / name).parent.mkdir(parents=True, exist_ok=True)
        (folder / name).write_text(text)
    run(boule, "build src/moved.rb -o app/moved.dll", folder)
    (folder / "moved_link.dll").symlink_to("app/moved.dll")
    for name in "app/moved.dll", "moved_link.dll":
        want = ":a\n:c\n:only_there\n:b\n\"src/moved.rb\"\n/src/none\n"
        if want not in (got := run(boule, name, folder))[0].replace("cannot load such file -- " + str(folder.resolve()), "") or got[1]:
            failed += 1
            print(f"FAIL {name}\n  want {want!r}\n  got  {got}")
    # as a shell script does for what it starts with &
    for number, name in ((signal.SIGINT, "ignored.rb"), (signal.SIGCHLD, "ignored_child.rb")):
        before = signal.signal(number, signal.SIG_IGN)
        if (want := run(ruby, name, folder)) != (got := run(boule, name, folder)):
            failed += 1
            print(f"FAIL {name}, started with {number.name} ignored\n  want {want}\n  got  {got}")
        signal.signal(number, before)
    # When a terminal is closed, a shell can send two signals. CRuby has long run a short at_exit block when the second one comes. But a program that
    # has rescued the first one ends because of the second
    for name, want in (("two_signals.rb", ("ready\nbegins\nends\n", -signal.SIGHUP)), ("rescued_signal.rb", ("ready\nbegins\n", -signal.SIGTERM))):
        with subprocess.Popen([*boule, name], stdout=subprocess.PIPE, cwd=folder, text=True) as p:
            lines = [p.stdout.readline()]
            p.send_signal(signal.SIGHUP)
            lines.append(p.stdout.readline())
            p.send_signal(signal.SIGTERM)
            got = "".join(lines) + p.stdout.read(), p.wait()
        if got != want:
            failed += 1
            print(f"FAIL {name}\n  want {want}\n  got  {got}")
    if os.name != "nt" and (lost := list(pool.map(lambda n: terminated_around_exec(n, folder), range(60))).count(False)):
        failed += 1
        print(f"FAIL exec lost {lost} of 60 SIGTERM")
    if wrong := profile(folder):
        failed += 1
        print(f"FAIL the profile of Boule's DLLs: {wrong}")
    if wrong := youngest_generation(folder):
        failed += 1
        print(f"FAIL the size of the youngest generation: {wrong}")
    if len(sizes := kept(folder)) != 3 or max(sizes) > 8:
        failed += 1
        print(f"FAIL classes, structs or blocks that nothing uses stay in memory: {sizes} MB")
    if (many := compiled(folder)) > 60:
        failed += 1
        print(f"FAIL strings that run once are compiled: {many} methods for 100")
    if (many := compiled_of_file(folder)) > 300:
        failed += 1
        print(f"FAIL a file that runs once is compiled: {many} methods for 100 classes")
    if not 4_000_000 < (size := large_objects(folder)) <= 4 << 20:
        failed += 1
        print(f"FAIL the size of large objects: {size}")
    count = len(COMMANDS) + 16
    print(f"{count - failed}/{count} commands")
    sys.exit(failed > 0)
