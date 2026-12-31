# Uses signals_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "timeout"
ENV["SET_BEFORE"] = "1"
ENV.delete("LANG")
require "#{ARGV[0]}/signals_test"
T = SignalsTest

def t(name = nil)
  v = yield
  puts "#{name.inspect} #{v.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

# Another thread runs a function until it is told to do something else. Says whether that took less than 3 seconds
def interrupted(name)
  start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  seen = []
  thread = Thread.new do
    Thread.current.report_on_exception = false
    seen << (yield)
  rescue Exception => e
    seen << e.class << e.message
    raise
  ensure
    seen << :ensure
  end
  Thread.pass until T.has_started || !thread.alive?
  sleep 0.02
  puts "#{name}: #{yield_to(thread)}"
  result = (thread.value rescue $!.message)
  puts "#{name}: #{seen.inspect} #{result.inspect} #{Process.clock_gettime(Process::CLOCK_MONOTONIC) - start < 3}"
end
def yield_to(thread) = $act.call(thread).then { |x| x.equal?(thread) ? :thread : x }.inspect

$act = ->(x) { x.raise("stop"); nil }
interrupted("raise signal") { T.wait_with_signal(8000) }
interrupted("raise twice") { T.poll_twice(8000) }
$act = ->(x) { x.kill }
interrupted("kill signal") { T.wait_with_signal(8000) }
interrupted("wakes on its own") { T.wait_with_signal(1) }
10.times { |i| t([:timeout, i]) { Timeout.timeout(0.02) { T.wait_with_signal(8000) } } }
t(:masked) do
  Thread.handle_interrupt(Timeout::ExitException => :never, RuntimeError => :never) do
    x = Thread.current
    Thread.new { sleep 0.03; x.raise("later") }
    r = T.wait_with_signal(100)
    puts "result #{r}"
  end
  :not_here
end
t(:on_blocking) do
  Thread.handle_interrupt(RuntimeError => :on_blocking) do
    x = Thread.current
    Thread.new { x.raise("when it waits") }.join
    puts "before"
    T.wait_with_signal(8000)
  end
end
t(:trap) do
  trap("USR1") { puts "trapped" }
  Thread.new { sleep 0.05; Process.kill("USR1", $$) }
  T.wait_with_signal(8000) == Errno::EINTR::Errno
end
t(:others_run) { n = 0; x = Thread.new { loop { n += 1; sleep 0.001 } }; T.wait_with_signal(100); x.kill; n > 3 }
t(:select) do
  Process.setrlimit(:NOFILE, 3000)
  r, w = IO.pipe
  files = [r, IO.for_fd(r.fcntl(0, 2500))] # F_DUPFD, after FD_SETSIZE
  before = files.map { |x| T.select_file(x.fileno) }
  w << "a"
  [before, files.map { |x| T.select_file(x.fileno) }]
end

# C sees what Ruby does to ENV
t { [T.variable("SET_BEFORE"), T.variable("LANG"), T.variable("PATH") == ENV["PATH"]] }
t { ENV["SET_AFTER"] = "\u3042"; [T.variable("SET_AFTER"), T.variable("NOT_SET")] }
t { ENV.delete("SET_AFTER"); T.variable("SET_AFTER") }
t { ENV.update("SET_BEFORE" => nil, "ANOTHER" => ""); [T.variable("SET_BEFORE"), T.variable("ANOTHER")] }

# The handler of an extension runs in the middle of anything, where it can call nothing of .NET
t(:handler) do
  T.handle
  x = Thread.new { 100.times { T.send_signal; sleep 0.002 } }
  a = nil
  a = [x, x.to_s] while x.alive?
  T.handled_all > 50
end
