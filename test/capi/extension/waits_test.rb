# Uses waits_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
ENV["TZ"] = "Asia/Tokyo"
require "timeout"
require "#{ARGV[0]}/waits_test"
T = WaitsTest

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

%i[wait_with_function wait_without_check busy].each do |f|
  $act = ->(x) { x.raise(ArgumentError, "stop"); nil }
  interrupted("raise #{f}") { T.__send__(f) }
  $act = ->(x) { x.kill }
  interrupted("kill #{f}") { T.__send__(f) }
end
# What C returns is lost if the error came while it waited, but not if C had the lock all the time
%i[hold wait_without_check].each do |f|
  t(f) do
    seen = []
    begin
      T.start_over
      seen.clear
      x = Thread.new do
        seen << (f == :hold ? T.hold(50) : T.wait_without_check)
        sleep
      rescue => e
        seen << e.message
      end
      sleep 0.01
      x.raise("stop")
      x.join
    end until T.has_started # otherwise the error came too early
    seen
  end
end
%i[never on_blocking].each do |w|
  t(w) do
    seen = []
    begin
      Thread.handle_interrupt(ArgumentError => w) do
        me = Thread.current
        Thread.new { me.raise(ArgumentError, "later") }.join
        seen << Thread.pending_interrupt? << T.until_run
      end
    rescue ArgumentError => e
      seen << e.message
    end
    seen
  end
end
t(:status) do
  T.start_over
  x = Thread.new { T.wait_with_function }
  Thread.pass until T.has_started && x.stop?
  [x.status, x.wakeup.equal?(x), x.value]
end
20.times { |i| t([:timeout, i]) { Timeout.timeout(0.001 * i + 0.001) { T.wait_with_function } } }
t(:nested) do
  seen = []
  x = Thread.new { r = T.nested(1) { |n| seen << n; sleep 0.01 }; [r, seen] }
  Thread.pass until seen.size == 2
  sleep 0.05
  x.raise("stop nested")
  x.report_on_exception = false
  x.value
end
t { T.keeps_errno }

IO.pipe do |r, w|
  t(:nothing) { T.wait_for(r, IO::READABLE, 0.01) }
  t(:writable) { T.wait_for(w, IO::WRITABLE, nil) }
  t(:fd_nothing) { T.wait_for_descriptor(r, IO::READABLE, 10) }
  t(:fd_writable) { T.wait_for_descriptor(w, IO::WRITABLE, 10) }
  Thread.new { sleep 0.02; w << "a" }
  t(:readable) { T.wait_for(r, IO::READABLE, nil) }
  t(:fd_readable) { T.wait_for_descriptor(r, IO::READABLE, 1000) }
  GC.start
  t(:still_open) { r.readpartial(9) }
  t(:timeout) { Timeout.timeout(0.05) { T.wait_for(r, IO::READABLE, nil) } }
end
t(:no_event) { T.wait_for(IO.pipe[0], 0, 0) }
# CRuby on macOS does not notice that 987 is not open, and waits
t(:bad_descriptor) { [(T.wait_for_number(987, 1, 10) unless RUBY_PLATFORM.include?("darwin")), T.wait_for_number(-1, 1, 1)] }
t { T.wait_for_descriptor(5, 1, 1) }
t(:closed) { r, w = IO.pipe; r.close; w.close; T.wait_for(r, IO::READABLE, 1) }

c = Class.new { private; T.attributes(self) }
t { [c.public_instance_methods(false).sort, c.private_instance_methods(false)] }
t { o = c.new; o.both = 1; o.writes = 2; [o.both, o.reads, o.instance_variables] }
t { T.eval_string("[self.to_s, 1 + 2, __FILE__.class]") }
t { T.eval_string("1 +") } if false # the message has the code with colours
t { T.eval_string("only_here = 3; __FILE__") }
t { T.eval_string("defined?(only_here).inspect") }
t { T.eval_string("raise 'inside'") }
t { T.eval_string("\"\u3042\".encoding") }
seen = []
t { T.each_of([1, 2, 3]) { |x| seen << x; seen.size } }
t { a = [1, 2]; T.each_of(a) { |x| a << 9 if a.size < 4; seen << x }; [a, seen] }
t { a = [1]; [T.concat(a, [2, 3]).equal?(a), a] }
t { T.concat([1].freeze, [2]) }
t { T.concat([1], 2) }
t { T.ancestors(Integer).first(3) }
t { s = "a".freeze; [T.copy(s), T.copy(s).frozen?, T.copy(1), T.copy(nil)] }
class Own < Array
  def self.ancestors = :mine
  def concat(*) = :mine
  def dup = :mine
  def method(*) = :mine
  def one(a) = a
end
t { o = Own[1]; [T.concat(o, [2]), T.copy(o), T.copy(o).class, T.ancestors(Own).first(2), T.method_of(o, :one)[1]] }
t { m, n = T.method_of("abc", :sub); [m.name, m.receiver, n] }
t { T.method_of(1, :no_such) }
t { s = T.sym_to_s(:abc); [s, s.frozen?, s.encoding] }
t { [T.big_cmp(2**70, 2**71), T.big_cmp(2**70, 1), T.big_cmp(2**70, 2**70), T.big_cmp(2**70, 1.5), T.big_cmp(2**70, "a")] }
[0, 1, 2, 3, 4, 6, -1, -2, -3, -4, 2**62, -2**62, 2**63, -2**63, 2**64, 2**64 + 1, -2**100, -2**100 - 1].each { |n| t(n) { T.single_bit(n) } }
t { [T.known_symbol("to_s"), T.known_symbol("a name that nobody " + "has used"), T.known_symbol("\u3042".b)] }
t { T.locale }
t { [T.fiber.equal?(Fiber.current), Fiber.new { T.fiber.equal?(Fiber.current) }.resume] }
t { T.memory }
["", "abc", "\u3042" * 10].product([0, 1, 30, 1000]).each { |s, n| t([s, n]) { T.capacity(s.dup, n) == s + "x" * n } }
t { T.capacity("a".freeze, 1) }
[Time.at(1), Time.at(1.5r), Time.at(-1, 999_999_999, :nsec), Time.at(2**33, 123456789, :nsec)].each { |x| t(x.to_r) { T.timespec_of(x) } }
[5, -5, 1.5, -1.5, -0.25, 1.9999999999, 3r, -3/2r, 2**62, 2**70, 1e30, nil, "a"].each { |x| t(x) { T.timespec_of(x) } }
[0x7fffffff, 0x7ffffffe, 0, 3600, -5400, 86399, 86400, -86400].each { |o| t(o) { x = T.time_of(1_700_000_000, 123_456_789, o); [x.inspect, x.utc?, x.utc_offset, x.zone] } }
t { T.time_of(-1, 5, 0).inspect }
t { [T.error_of("abc"), T.error_of("abc").class] }
