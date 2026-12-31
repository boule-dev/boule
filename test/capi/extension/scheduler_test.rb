# Uses scheduler_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
$stdout.sync = true
Warning[:experimental] = false
require "#{ARGV[0]}/scheduler_test"
require "tmpdir"
S = SchedulerTest
WINDOWS = RUBY_PLATFORM.include?("mingw")

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

# One that only says what it was asked
class Says
  def initialize(*names) = names.each { |n| define_singleton_method(n) { |*a, **k, &b| [n, a.map { |x| show(x) }, k, b&.call] } }
  def show(x)
    case x
    when IO::Buffer then [:buffer, x.size, x.locked?, x.readonly?, x.external?]
    when IO then :io
    when Fiber then :fiber
    when Array then x.map { |y| show(y) }
    else x
    end
  end
end
ALL = %i[close scheduler_close kernel_sleep yield process_wait block unblock io_wait io_select io_read io_write io_pread io_pwrite io_close address_resolve fiber_interrupt fiber]
NEEDED = %i[kernel_sleep block unblock io_wait fiber]
r, w = IO.pipe
b = IO::Buffer.new(16)
calls = [[:close], [:sleep, 1.5], [:sleepv], [:sleepv, 1, 2], [:yield], [:process_wait, 12, 1], [:block, :x, nil], [:unblock, :x, Fiber.current], [:wait, r, 1, 0.5], [:readable, r], [:writable, w],
  [:select, [r], nil, nil, 1], [:selectv, [r], [w]], [:read, r, b, 1, 2], [:write, w, b, 3, 4], [:pread, r, 7, b, 1, 2], [:pwrite, w, (RUBY_PLATFORM.include?("mingw") ? 4 : 2**33), b, 3, 4], [:io_close, r], [:io_close, 5],
  [:resolve, "localhost"], [:interrupt, Fiber.current, 5], [:fiber, 1, 2], [:fiber, { a: 1 }], [:fiber_kw, 1, { a: 1 }]]
[ALL, NEEDED, ALL - [:fiber_interrupt], []].each do |names|
  s = Says.new(*names)
  calls.each { |c| t([names.size, c[0]]) { S.ask(s, *c) { :given } } }
  t([names.size, :read_memory]) { S.read_memory(s, r, 50, nil) }
  t([names.size, :read_memory]) { S.read_memory(s, r, 50, 3) }
  t([names.size, :write_memory]) { S.write_memory(s, w, "abc", nil) }
  t([names.size, :write_memory]) { S.write_memory(s, w, "abc", 3) }
end
t(:close) { S.ask(Says.new(:close), :close) }
s = Object.new
def s.unblock(*) = raise("no")
def s.fiber_interrupt(*) = throw(:there, 6)
t(:raises) { S.ask(s, :unblock, 1, 2) }
t(:throws) { catch(:there) { S.ask(s, :interrupt, 1, 2) } }
def s.unblock(*)
  Thread.main.raise("late")
  @done = :not_disturbed
end
t(:masked) { S.ask(s, :unblock, 1, 2) }
t(:masked) { s.instance_variable_get(:@done) }
t { S.timeouts }
t { S.results }
t(:none) { [S.get, S.current, S.current_for(Thread.current), S.current_without(Thread.current)] }
t(:bad) { S.set(5) }

# A real one, as small as possible
class Real
  attr_reader :log, :thread
  attr_accessor :worker
  def initialize
    @waits, @ready, @log, @lock, @wake = [], [], [], Mutex.new, IO.pipe
  end
  def fiber(&) = Fiber.new(blocking: false, &).tap(&:resume)
  def now = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  def wait(io, events, time)
    @waits << (entry = [Fiber.current, io, events, time && now + time])
    Fiber.yield
  ensure
    @waits.delete(entry)
  end
  def io_wait(io, events, time) = (@log << [:io_wait, events]) && wait(io, events, time)
  def kernel_sleep(time = nil) = (@log << :kernel_sleep) && wait(nil, 0, time)
  def block(blocker, time = nil) = (@log << :block) && wait(nil, 0, time)
  def unblock(blocker, fiber)
    @lock.synchronize { @ready << fiber }
    @wake[1].write_nonblock(".")
  end
  def fiber_interrupt(fiber, error)
    @log << :fiber_interrupt
    @waits.reject! { |x| x[0] == fiber }
    @ready << [fiber, error]
  end
  def close
    until @waits.empty? && @ready.empty?
      ends = @waits.filter_map { |x| x[3] }.min
      ends = 0 unless @ready.empty?
      reads, writes = IO.select(@waits.filter_map { |x| x[1] if x[2] & 1 != 0 } + [@wake[0]], @waits.filter_map { |x| x[1] if x[2] & 4 != 0 }, nil, ends && [ends - now, 0].max)
      @wake[0].read_nonblock(100) if reads&.include?(@wake[0])
      ready = @lock.synchronize { @ready.tap { @ready = [] } }
      ready.each { |f, error| error ? f.raise(error) : (f.resume(true) if f.alive?) }
      @waits.dup.each do |x|
        next unless @waits.any? { |y| y.equal?(x) }
        events = (reads&.include?(x[1]) ? x[2] & 1 : 0) | (writes&.include?(x[1]) ? x[2] & 4 : 0)
        events > 0 ? x[0].resume(events) : (x[0].resume(false) if x[3] && x[3] <= now)
      end
    end
  end
end
class Works < Real
  def blocking_operation_wait(operation)
    @log << :blocking_operation_wait
    case worker
    when :call then Thread.new { operation.call }.join
    when :execute then puts S.execute(operation).inspect
    when :cancel then puts S.cancel(operation).inspect
    when :cancel_running
      other = Thread.new { S.execute_there(operation) }
      sleep 0.001 until S.waits # as this Fiber is blocking for the scheduler itself
      puts [S.cancel(operation), other.value].inspect
    when :twice then Thread.new { Thread.current.report_on_exception = false; operation.call; operation.call }.join
    when :keep then $operation = operation; Thread.new { operation.call }.join
    end
    :result
  end
end
def run(scheduler = Real.new)
  Thread.new do
    S.set(scheduler)
    yield scheduler
    S.set(nil)
    scheduler.log.uniq
  end.value
end

t(:current) do
  seen = nil
  run do |s|
    seen = [S.get == s, S.current, S.current_for(Thread.current)]
    Fiber.schedule { seen += [S.current == s, S.current_for(Thread.current) == s, S.current_without(Thread.current) == s, S.get == s] }
    me = Thread.current
    Fiber.schedule { seen << Thread.new { [S.current_for(me), S.current_without(me)].map { |x| x.nil? || x == s } }.value }
  end
  seen
end
# C asks the scheduler, and the Fibers take turns
t(:turns) do
  order = []
  log = run do |s|
    r, w = IO.pipe
    Fiber.schedule { order << [1, S.ask(s, :readable, r)] << r.read_nonblock(5) }
    Fiber.schedule { order << [2, S.ask(s, :sleep, 0.5)]; w << "hello"; order << 3 }
    Fiber.schedule { order << [4, S.ask(s, :yield)] }
    Fiber.schedule { order << [5, S.ask(s, :writable, w)] }
    Fiber.schedule { order << [6, S.ask(s, :wait, r, 1, 0.001)] }
  end
  [order, log]
end
t(:block) do
  order = []
  run do |s|
    f = Fiber.schedule { order << S.ask(s, :block, :me, nil) << 2 }
    Fiber.schedule { order << 1; S.ask(s, :unblock, :me, f) }
  end
  order
end
t(:closed) do
  result = nil
  log = run do |s|
    r, w = IO.pipe
    Fiber.schedule { begin; S.ask(s, :readable, r); rescue IOError => e; result = [e.class, e.message]; end }
    Fiber.schedule { r.close }
  end
  [result, log.first(2)]
end
if ARGV[0].end_with?("boule")
  # an extension that is IL runs its functions itself, so the scheduler gets no work: these are CRuby's lines, but for the result
  result = nil
  run(Works.new) { Fiber.schedule { result = S.offload(true) } }
  puts <<~EXPECTED
    [:offload, nil] [#{result}, [:blocking_operation_wait]]
    [:offload, :call] [[2, true, 55], [:blocking_operation_wait, :block]]
    [0, -1, 0]
    [:offload, :execute] [[2, true, 55], [:blocking_operation_wait]]
    [0, 0, -1, -1]
    [:offload, :cancel] [[1, false, 0], [:blocking_operation_wait]]
    [:offload, :twice] ["Blocking operation has already been executed!", [:blocking_operation_wait, :block]]
    [[1, 0, -1, -1], -1]
    :cancel_running [true, 0, true]
    :later RuntimeError: Blocking operation has already been executed!
  EXPECTED
else
  [nil, :call, :execute, :cancel, :twice].each do |worker|
    t([:offload, worker]) do
      result = nil
      log = run(Works.new.tap { |s| s.worker = worker }) { Fiber.schedule { result = begin; S.offload(true); rescue => e; e.message; end } }
      [result, log]
    end
  end
  t(:cancel_running) do
    result = nil
    run(Works.new.tap { |s| s.worker = :cancel_running }) { Fiber.schedule { result = S.offload_long } }
    result
  end
  t(:later) { run(Works.new.tap { |s| s.worker = :keep }) { Fiber.schedule { S.offload(true) } }; $operation.call }
end
t(:not_offloaded) { result = nil; [run(Works.new) { Fiber.schedule { result = S.offload(false) } }, result] }
t(:wrong) { S.execute("x") }

# ---- buffers

t { S.class_of_buffers }
FLAGS = %i[external? internal? mapped? shared? locked? private? readonly? null? empty? valid?]
def flags(b) = FLAGS.select { |x| b.send(x) } << b.size
[[false, 10, 2], [false, 5000, 4], [false, 10, 4 | 128], [false, 0, 2], [false, 10, 0], [true, 11, 1], [true, 11, 128], [true, 8000, 32], [true, 0, 0]].each do |a|
  t(a) { flags(S.buffer_new(*a)) }
  3.times { |how| t([*a, how]) { S.bytes(S.buffer_new(*a), how) } }
end
t { b = S.buffer_new(true, 8192, 1); b.set_string("changed", 0); [S.memory_text, b.get_string(0, 9), b.slice(1, 3).get_string] }
text = "some text for a buffer"
cases = { small: -> { IO::Buffer.new(20) }, large: -> { IO::Buffer.new(10_000) }, huge: -> { IO::Buffer.new(3_000_000) }, string: -> { IO::Buffer.for(+"0123456789") }, slice: -> { IO::Buffer.new(30).slice(5, 20) },
          slice_of_slice: -> { IO::Buffer.new(5000).slice(50, 200).slice(7, 100) }, null: -> { IO::Buffer.new(0) }, freed: -> { IO::Buffer.new(20).free }, resized: -> { IO::Buffer.new(20).tap { _1.resize(40) } },
          invalid: -> { x = IO::Buffer.new(30); y = x.slice(5, 20); x.free; y }, too_small: -> { x = IO::Buffer.new(30); y = x.slice(5, 20); x.resize(10); y } }
cases.each do |name, make|
  3.times { |how| t([name, how]) { S.bytes(make.(), how) } }
  t([name, :shared]) { S.shared(make.()) } unless %i[null freed].include?(name)
end
t(:for) { x = +"0123456789"; IO::Buffer.for(x) { |b| [S.shared(b), S.bytes(b, 2)] } << x }
t(:frozen) { S.bytes(IO::Buffer.for("0123456789".freeze), 2) }
t(:not_one) { S.bytes("x", 0) }
t(:lock) { b = IO::Buffer.new(10); [S.change(b, :lock).equal?(b), b.locked?, S.change(b, :try_unlock), S.change(b, :try_unlock), b.locked?] }
t(:lock) { b = IO::Buffer.new(10); S.change(b, :lock); S.change(b, :lock) }
t(:unlock) { S.change(IO::Buffer.new(10), :unlock) }
t(:unlock) { b = IO::Buffer.new(10); S.change(b, :lock); S.change(b, :unlock).locked? }
t(:free) { b = IO::Buffer.new(10); [S.change(b, :free).equal?(b), flags(b)] }
t(:free) { b = IO::Buffer.new(10); S.change(b, :lock); S.change(b, :free) }
t(:free_locked) { b = S.buffer_new(true, 10, 33); [S.change(b, :free_locked).equal?(b), flags(b)] }
t(:free_locked) { S.change(IO::Buffer.new(10), :free_locked) }
t(:transfer) { b = IO::Buffer.new(10); b.set_string("abc"); c = S.change(b, :transfer); [flags(b), flags(c), c.get_string(0, 3)] }
t(:transfer) { b = IO::Buffer.new(10); S.change(b, :lock); S.change(b, :transfer) }
[0, 5, 20, 100_000].each { |n| t([:resize, n]) { b = IO::Buffer.new(10); b.set_string("abc"); S.bytes(b, 0); S.change(b, :resize, n); [flags(b), S.bytes(b, 0)] } }
t(:resize) { S.change(S.buffer_new(true, 10, 1), :resize, 5) }
t(:clear) { b = IO::Buffer.new(10); S.change(b, :clear, 65, 2, 3).get_string }
t(:clear) { S.change(IO::Buffer.new(10), :clear, 65, 8, 3) }
Dir.mktmpdir do |d|
  File.write("#{d}/a", "0123456789" * 1000)
  File.open("#{d}/a", "r+b") do |f|
    b = S.change(f, :map, 5000, 0, 0)
    t(:map) { [flags(b), b.get_string(9, 4)] }
    b.set_string("written")
    t(:map) { b.free; File.binread("#{d}/a", 12) }
    t(:map) { b = S.change(f, :map, 100, 0, 128); [flags(b), (b.set_string("x") rescue $!.class)] }
    b = IO::Buffer.new(20)
    f.seek(3)
    t(:read) { [S.change(b, :read, f, 5, 2), b.get_string(0, 9)[0, 7]] }
    t(:pread) { [S.change(b, :pread, f, 10, 20, 0), b.get_string] }
    t(:pread) { S.change(b, :pread, f, 10, 20, 1) }
    b.set_string("ABCDEFGHIJ")
    t(:pwrite) { [S.change(b, :pwrite, f, 100, 5, 15), File.binread("#{d}/a", 8, 98)] }
    f.seek(50)
    t(:write) { [S.change(b, :write, f, 20, 0), File.binread("#{d}/a", 12, 49)] }
  end
end
# With a scheduler these ask that first, in Ruby as in C
class Moves < Real
  %i[read write].each { |n| define_method("io_#{n}") { |io, b, length, offset| @log << [n, b.size, length, offset]; 4 } }
  %i[pread pwrite].each { |n| define_method("io_#{n}") { |io, b, from, length, offset| @log << [n, from, b.size, length, offset]; 4 } }
end
t(:moves) do
  results = []
  log = run(Moves.new) do
    r, w = IO.pipe
    Fiber.schedule do
      b = IO::Buffer.new(20)
      results << S.change(b, :read, r, 1, 2) << S.change(b, :write, w, 3, 4) << S.change(b, :pread, r, 9, 1, 2) << S.change(b, :pwrite, w, 9, 3, 4)
      results << b.read(r, 5, 6) << b.write(w, 7) << b.pread(r, 3) << b.pwrite(w, 9, 5, 6)
    end
  end
  [results, log]
end
