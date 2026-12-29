#!/usr/bin/env python3
"""Checks Process.daemon with --allow-daemon: what a shell, a terminal and other programs see of the two processes must be what they see of CRuby.

usage: daemon.py [NAME...]
BOULE and RUBY override the commands, see test/common.py.
"""
import concurrent.futures, os, pathlib, pty, re, select, signal, subprocess, sys, tempfile, time
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
import common

DAEMON = [*common.BOULE, "--allow-daemon"]
SLOW = 40  # seconds, for a busy machine


def until(what, seconds=SLOW):
    end = time.time() + seconds
    while time.time() < end:
        if (found := what()) not in (None, False, ""):
            return found
        time.sleep(0.02)
    return None


class Program:
    """A running Ruby program, in a directory of its own. It writes its report into the file `out`."""

    def __init__(self, ruby, code, **options):
        self.directory = pathlib.Path(tempfile.mkdtemp(prefix="daemon-"))
        (self.directory / "main.rb").write_text(f"OUT = {str(self.directory / 'out')!r}\ndef tell(x) = File.write(OUT, \"#{{x}}\\n\", mode: 'a')\n" + code)
        self.command = [*ruby, str(self.directory / "main.rb")]
        self.started = None
        if options.pop("start", True):
            self.started = subprocess.Popen(self.command, stdout=options.pop("stdout", subprocess.PIPE), stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, text=True, **options)

    def told(self):
        out = self.directory / "out"
        return out.read_text() if out.exists() else ""

    def tells(self, text):
        """Waits until it has told that, and returns whether it did."""
        return bool(until(lambda: text in self.told()))

    def end(self):
        """What it printed, and how it ended."""
        said, _ = self.started.communicate(timeout=SLOW)
        return said, self.started.returncode


SCENARIOS = {}


def scenario(f):
    SCENARIOS[f.__name__] = f
    return f


@scenario
def becomes_a_daemon(ruby):
    p = Program(ruby, """
puts "before"
r = Process.daemon
puts "not seen"; warn "nor this"; system "echo nor this"
tell [r, Dir.pwd, Process.getsid == Process.getpgrp, $stdin.read, $stdout.tty?, Process.ppid == 1]
sleep 1.5
tell "still there"
""")
    said = p.end()
    return said, "still" in p.told(), p.tells("still"), p.told()


@scenario
def keeps_directory_and_streams(ruby):
    p = Program(ruby, "Dir.chdir(File.dirname(OUT))\nProcess.daemon(true, true)\nputs [Dir.pwd == File.realpath(File.dirname(OUT)), Process.daemon(nil, true), Dir.pwd].inspect\n")
    return p.end()


@scenario
def files_stay_open(ruby):
    p = Program(ruby, """
f = File.open(OUT + ".more", "w"); f.write "a"
r, w = IO.pipe; w.write "from the pipe"; w.close
Process.daemon
f.write "b"; f.close
tell [File.read(OUT + ".more"), r.read, IO.popen("echo child", &:read), Process.wait2(spawn("exit 4"))[1].exitstatus]
""")
    return p.end(), p.tells("]"), p.told()


@scenario
def ends_with_a_status(ruby):
    codes = ["exit 7", "exit", "abort 'no'", "raise 'x' rescue exit!(9)", "at_exit { puts 1 }; Process.kill(:TERM, $$); sleep", "Process.kill(:KILL, $$); sleep", "exec 'exit 5'",
        "exec 'kill -USR1 $$'", "Process.kill(:INT, $$); sleep"]
    return [re.sub(r"\S*main.rb.*", "", said) + str(status) for said, status in (Program(ruby, code).end() for code in codes)]


@scenario
def passes_signals_on(ruby):
    p = Program(ruby, "%w[HUP INT USR1 USR2 WINCH ALRM TERM].each { |s| trap(s) { tell s; exit 3 if s == 'TERM' } }\ntell 'ready'\nloop { sleep 1 }\n")
    p.tells("ready")
    for name in "HUP INT USR1 USR2 WINCH ALRM TERM".split():
        p.started.send_signal(getattr(signal, "SIG" + name))
        p.tells(name)
    return p.told(), p.end()


@scenario
def gets_each_signal_once(ruby):
    """Signals for the process group reach both processes."""
    code = "count = 0\n%w[HUP INT USR1 TSTP TERM].each { |s| trap(s) { tell s + (count += 1).to_s } }\ntell 'ready'\nloop { sleep 0.1 }\n"
    p = Program(ruby, code, start_new_session=True)
    p.tells("ready")
    count = 0
    for send in (os.killpg, os.kill, os.killpg, os.killpg, os.kill, os.kill):
        for name in "HUP INT USR1 TSTP TERM".split():
            count += 1
            send(p.started.pid, getattr(signal, "SIG" + name))
            p.tells(f"{name}{count}\n")
    time.sleep(0.5)
    os.killpg(p.started.pid, signal.SIGKILL)
    return p.told(), p.end()


@scenario
def does_something_after_a_signal(ruby):
    """A signal must come at once: what the program does shortly after it must not change what the signal does."""
    results = []
    for before, after in [
        ("", "exec 'sleep 2; exit 4'"),
        ("trap(:TERM) { tell 'TERM' }", "exit 3"),
        ("", "trap(:TERM) { tell 'too late' }; sleep 1"),
        ("", "trap(:TERM, 'IGNORE'); sleep 1"),
        ("trap(:TERM, 'IGNORE')", "trap(:TERM, 'DEFAULT'); sleep 0.5; exit 5"),
    ]:
        p = Program(ruby, f"{before}\ntell 'ready'\nsleep 0.2\n{after}\n")
        p.tells("ready")
        p.started.send_signal(signal.SIGTERM)
        results.append((p.end()[1], p.told()))
    return results


@scenario
def gets_several_at_once(ruby):
    p = Program(ruby, "%w[USR1 TTIN TTOU TERM].each { |s| trap(s) { tell s } }\ntell 'ready'\nThread.new { sleep 0.01 until File.exist?(OUT + '.self'); Process.kill(:USR1, $$); tell 'sent' }\nloop { sleep 0.1 }\n",
        start_new_session=True)
    p.tells("ready")
    for name in "TTIN TTIN TTOU TTIN".split() + ["USR1"] * 5:
        p.started.send_signal(getattr(signal, "SIG" + name))
        time.sleep(0.02)
    (p.directory / "out.self").touch()
    p.tells("sent")
    time.sleep(0.5)
    os.killpg(p.started.pid, signal.SIGKILL)
    p.end()
    return sorted(p.told().split())


@scenario
def ends_by_a_signal(ruby):
    ends = []
    for number in [signal.SIGTERM, signal.SIGHUP, signal.SIGUSR1]:
        p = Program(ruby, "at_exit { tell 'at_exit' }\ntell 'ready'\nsleep\n")
        p.tells("ready")
        p.started.send_signal(number)
        ends.append((p.end()[1], p.told()))
    return ends


@scenario
def is_killed(ruby):
    p = Program(ruby, "tell $$\nsleep 0.1 while true\n")
    number = int(until(p.told))
    p.started.kill()
    ended = p.end()

    def gone():
        try:
            os.kill(number, 0)
        except ProcessLookupError:
            return True
    return ended, bool(until(gone))


@scenario
def is_killed_while_it_starts(ruby):
    # at any time: nothing may go on without the process that was started
    programs = []
    for i in range(12):
        programs.append(Program(ruby, "sleep 0.5\ntell 'went on'\n"))
        time.sleep(0.01 * i)
        programs[-1].started.kill()
    time.sleep(3)
    return [p.told() for p in programs]


@scenario
def ignores_a_signal(ruby):
    p = Program(["sh", "-c", "trap '' HUP; exec \"$@\"", "sh", *ruby], "tell 'ready'\nsleep 1.5\nputs 'survived'\n")
    p.tells("ready")
    p.started.send_signal(signal.SIGHUP)
    return p.end()


@scenario
def closes_its_output(ruby):
    # whoever reads it waits for nothing more
    p = Program(ruby, "puts 1\n$stdout.flush\n$stdout.reopen(File::NULL); $stderr.reopen(File::NULL)\nProcess.daemon\nsleep 3\ntell 'end'\n")
    p.end()
    return p.told()


@scenario
def tells_who_it_is(ruby):
    p = Program(ruby, "p Process.ppid == ENV['STARTED_BY'].to_i, ENV.keys.grep(/outer/i), `env`.match?(/OUTER/), Process.respond_to?(:daemon)\nputs ARGV.map(&:b).inspect, $0 == __FILE__\n", start=False)
    done = subprocess.run([*p.command, b"\xff\n b", "", "ü"], capture_output=True, text=True, env=os.environ | {"STARTED_BY": str(os.getpid())})
    return done.stdout, done.stderr


@scenario
def reads_the_program_from_a_pipe(ruby):
    done = subprocess.run([*ruby, "-"], input="puts 1\np DATA.read\nProcess.daemon(true, true)\nputs 2\n__END__\nrest", capture_output=True, text=True, timeout=SLOW)
    return done.stdout, done.stderr, done.returncode


@scenario
def writes_a_pid_file(ruby):
    # as `rackup -D` and `rails server -d` do
    p = Program(ruby, "Process.daemon(true)\ntrap(:TERM) { tell 'stops'; exit }\ntell $$\nsleep\n")
    ended = p.end()
    until(lambda: "\n" in p.told())
    os.kill(int(p.told()), signal.SIGTERM)
    return ended, p.tells("stops")


@scenario
def works_in_a_terminal(ruby):
    """Ctrl-C and Ctrl-Z in a shell with job control, fg, and a pipeline."""
    # not puts, which a handler cannot call while the program is in it
    p = Program(ruby, "def say(x) = $stdout.syswrite(x + \"\\n\")\ncount = 0\ntrap(:INT) { count += 1; say \"INT #{count}\" }\ntrap(:TERM) { say 'TERM'; exit 6 }\nsay 'ready'\n"
        "Thread.new { loop { sleep 0.1; say 'goes on' if File.exist?(OUT) && File.delete(OUT) } }\nsleep 0.05 while true\n", start=False)
    shell, terminal = pty.fork()
    if shell == 0:
        os.environ.update(PS1="$ ", BASH_SILENCE_DEPRECATION_WARNING="1")
        os.execvp("bash", ["bash", "--norc", "--noprofile", "-i"])
    seen = ""

    def wait(text):
        nonlocal seen
        end = time.time() + SLOW
        while text not in seen and time.time() < end:
            if select.select([terminal], [], [], 0.1)[0]:
                try:
                    more = os.read(terminal, 4096)
                except OSError:  # its end, on Linux
                    more = b""
                if not more:
                    break
                seen += more.decode(errors="replace")
        found = text in seen
        seen = seen.partition(text)[2]
        return found

    def press(text):
        os.write(terminal, text.encode())
    results = []
    press("stty -echo; bind 'set enable-bracketed-paste off'; echo set''up\n")
    results.append(wait("setup"))
    press(" ".join(f"'{c}'" for c in p.command) + "\n")
    results.append(wait("ready"))
    press("\x03")
    results.append(wait("INT 1"))
    time.sleep(0.5)
    results.append("INT 2" in seen)  # not twice
    press("\x03")
    results.append(wait("INT 2"))
    for _ in range(2):
        press("\x1a")
        results.append(wait("Stopped"))
        (p.directory / "out").write_text("")
        time.sleep(0.4)
        results.append((p.directory / "out").exists())  # nothing runs while it is stopped
        press("fg\n")
        results.append(wait("goes on"))
    press("\x1a")
    results.append(wait("Stopped"))
    press("kill %1; fg; echo status $?\n")
    results += [wait("TERM"), wait("status 6")]
    press(" ".join(f"'{c}'" for c in [*ruby, "-e", "puts 1000 + 1; $stdout.flush; Process.daemon; sleep 2"]) + " | cat; echo piped $?\n")
    results += [wait("1001"), wait("piped 0")]
    press("exit\n")
    wait("never printed")  # on macOS it ends only when somebody has read what it wrote
    os.kill(shell, signal.SIGKILL)  # with a stopped job it does not want to end
    os.waitpid(shell, 0)
    return results


def only_boule():
    """What CRuby does not do."""
    def run(*options):
        done = subprocess.run([*common.BOULE, *options], capture_output=True, text=True)
        return done.stdout, done.stderr
    out, error = run("-e", "p Process.respond_to?(:daemon); Process.daemon")
    yield "without the option", out == "false\n" and "Start the program with boule --allow-daemon (NotImplementedError)" in error, (out, error)
    p = Program(DAEMON, "t = Thread.new { sleep 0.5; tell 'thread' }\nProcess.daemon\nt.join\n")
    yield "threads go on", p.end() == ("", 0) and p.tells("thread"), p.told()
    p = Program(DAEMON, "3.times.map { Thread.new { Process.daemon } }.each(&:value)\ntell 'done'\n")
    yield "several threads call it", p.end() == ("", 0) and p.tells("done"), p.told()
    p = Program(common.BOULE, "", start=False)
    file = pathlib.Path(p.command[-1])
    file.write_text("#!/usr/bin/env -S boule --allow-daemon\np Process.respond_to?(:daemon)\n")
    yield "in the first line of a script", run(str(file)) == ("true\n", ""), run(str(file))


def main():
    names = sys.argv[1:] or [*SCENARIOS, "only_boule"]
    failed = 0
    with concurrent.futures.ThreadPoolExecutor(6) as pool:
        both = {n: [pool.submit(SCENARIOS[n], ruby) for ruby in (common.RUBY, DAEMON)] for n in names if n in SCENARIOS}
        for name, runs in both.items():
            theirs, ours = [r.result() for r in runs]
            failed += theirs != ours
            print("ok  " if theirs == ours else "FAIL", name, *([] if theirs == ours else [f"\n  CRuby {theirs}\n  Boule {ours}"]), flush=True)
    for name, good, details in only_boule() if "only_boule" in names else []:
        failed += not good
        print("ok  " if good else "FAIL", name, *([] if good else [details]), flush=True)
    sys.exit(failed > 0)


main()
