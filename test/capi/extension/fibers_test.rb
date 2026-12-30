# Uses fibers_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/fibers_test"
require "tempfile"
F = FibersTest
$stderr = $stdout
Warning[:experimental] = false

class Scheduler
  def initialize = (@main, @ready, @sleeping, @files, @blocked, @lock, @wake = Fiber.current, [], {}, {}, {}, Mutex.new, IO.pipe)
  def fiber(&) = Fiber.new(blocking: false, &).tap(&:transfer)
  def now = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  def kernel_sleep(seconds) = block(nil, seconds)
  def fiber_interrupt(fiber, error) = fiber.raise(error)

  def io_wait(io, _, _)
    @files[io] = Fiber.current
    @main.transfer
  end

  def block(_, seconds = nil)
    (seconds ? @sleeping : @blocked)[Fiber.current] = seconds && now + seconds # which also keeps the Fiber from the GC
    @main.transfer
  end

  def unblock(_, fiber)
    @lock.synchronize { @ready << fiber }
    @wake[1].write "."
  end

  def scheduler_close
    until @sleeping.empty? && @files.empty? && @blocked.empty?
      seconds = @sleeping.values.min&.then { [it - now, 0].max }
      IO.select([@wake[0], *@files.keys], nil, nil, seconds)&.first&.each do |io|
        next @files.delete(io).transfer(IO::READABLE) if io != @wake[0]
        io.read_nonblock(100)
        fibers = @lock.synchronize { @ready.shift(@ready.size) }
        fibers.each { @blocked.delete(it) }
        fibers.each { it.transfer(true) }
      end
      due, @sleeping = @sleeping.partition { |_, time| time <= now }.map(&:to_h)
      due.each_key { it.transfer(true) }
    end
  end
end

def t(name)
  result = Thread.new do
    Fiber.set_scheduler(Scheduler.new)
    yield
  rescue Exception => e
    "#{e.class}: #{e.message}"
  end.value
  puts "#{name}: #{result.inspect}"
end

def all(fiber) = [].tap { |a| a << fiber.resume while fiber.alive? }

# ---- waiting

def two(log = [])
  Fiber.schedule { log << :a; log << yield; log << :b }
  Fiber.schedule { log << :c }
  log
end
order = nil
t("sleep") { order = two { F.call(->(s) { sleep s; :slept }, 0.01) } }
p order
t("queue") { q = Queue.new; order = two { F.call(->(x) { q.pop + x }, 1) }; Fiber.schedule { q << 4 }; nil }
p order
t("pipe") do
  next if RUBY_PLATFORM.include?("mingw") # there, CRuby waits for ever
  order = []
  r, w = IO.pipe
  Fiber.schedule { F.times(3) { order << r.gets } }
  Fiber.schedule { 3.times { |i| w.puts "line #{i}"; F.call(->(s) { sleep s }, 0.001) } }
  nil
end
p order
t("many") do
  order = []
  50.times { |i| Fiber.schedule { F.times(5) { |j| F.call(->(x) { sleep 0.0001 * (x % 3) }, i + j) }; order << i } }
end
p order.sort == [*0...50]
t("Mutex") do
  m = Mutex.new
  order = []
  4.times { |i| Fiber.schedule { m.synchronize { F.times(2) { order << [i, it]; sleep 0.001 } } } }
end
p order

# ---- Fiber.yield below C

t("yield") { all(Fiber.new { F.times(3) { Fiber.yield it } }) }
t("nested") { all(Fiber.new { F.times(2) { |i| F.times(2) { |j| F.call(->(x) { Fiber.yield x }, [i, j]) } } }) }
t("rescue") { all(Fiber.new { F.rescues(-> { Fiber.yield 1; raise "x" }) }) }
t("ensure") { all(Fiber.new { F.ensures(-> { Fiber.yield 1; 2 }, -> { Fiber.yield 3 }) }) }
t("protect") { all(Fiber.new { F.protects(-> { Fiber.yield 1; F.fails("y") }) }) }
t("error") { all(Fiber.new { begin; F.times(1) { Fiber.yield 1; F.fails("z") }; rescue => e; [e.class, e.message, $!.equal?(e)]; end }) }
t("throw") { all(Fiber.new { catch(:a) { F.times(3) { Fiber.yield it; throw :a, :thrown } } }) }
t("break") { all(Fiber.new { F.times(3) { Fiber.yield it; break :broken if it == 1 } }) }
t("objects of C") { fs = Array.new(20) { Fiber.new { F.holds(-> { Fiber.yield }) } }; fs.each(&:resume); GC.start; fs.reverse.map(&:resume).uniq }
t("Enumerator") { e = Enumerator.new { |y| F.times(3) { y << it } }; [e.next, e.peek, e.next, e.next, begin; e.next; rescue StopIteration; :end; end] }
t("raise") { f = Fiber.new { F.times(1) { begin; Fiber.yield; rescue => e; Fiber.yield e.message; end } }; f.resume; [f.raise("from outside"), f.resume] }
t("kill") { log = []; f = Fiber.new { F.ensures(-> { Fiber.yield }, -> { log << :ended }) }; f.resume; f.kill; [f.alive?, log] }
t("transfer") { main = Fiber.current; f = Fiber.new { F.times(2) { main.transfer it }; main.transfer :end }; Array.new(3) { f.transfer } }
t("a Fiber in a Fiber") { all(Fiber.new { F.times(2) { |i| Fiber.yield all(Fiber.new { F.times(2) { Fiber.yield [i, it] } }) } }) }
t("the Fiber, the Thread, $~") do
  thread = Thread.current
  f = Fiber.new do
    "abc" =~ /b/
    F.times(2) { "x#{it}" =~ /\d/; Fiber.yield $~[0], Fiber.current == f, Thread.current == thread }
    $~[0]
  end
  all(f)
end
t("$!") { f = Fiber.new { begin; raise "a"; rescue; F.times(1) { Fiber.yield $! }; $!; end }; [f.resume, $!, f.resume, $!] }
t("locals of a Fiber") { all(Fiber.new { Thread.current[:x] = 1; F.times(1) { Fiber.yield Thread.current[:x] += 1 }; Thread.current[:x] }) }
t("left behind") { 100.times { Fiber.new { F.times(1) { Fiber.yield } }.resume }; :end_of_the_thread }
t("Dir.chdir in Dir.chdir") { Fiber.new { Dir.chdir("/usr") { F.call(->(_) { Fiber.yield }, 1); Dir.chdir("/") { Dir.pwd } } }.then { it.resume; it.resume } }
t("a file that waits") do
  Tempfile.create(["waits", ".rb"]) do |file|
    file.write "Fiber.yield :in_the_file"
    file.close
    f = Fiber.new { F.call(->(path) { require path }, file.path) }
    [f.resume, begin; require file.path; rescue ThreadError => e; e.message; end, f.resume]
  end
end
t("backtraces for another Thread") do
  def in_ruby = Fiber.yield
  fibers = Array.new(3) { Fiber.new { loop { F.times(5) { in_ruby } } } }
  fibers.each(&:resume)
  stop = false
  seen = 0
  other = Thread.new { seen += 1 if fibers.sample.backtrace.any? { it.include? "in_ruby" } until stop }
  switches = 0
  fibers.each(&:resume) while (switches += 1) < 20_000 || seen < 10
  stop = true
  other.join
  :done
end

# ---- random programs, in which several Fibers take turns

def program(random, depth = 0) = Array.new(random.rand(1..3)) { [depth > 4 ? 0 : random.rand(14), random.rand(1..3), depth > 4 ? [] : program(random, depth + 1)] }

def run(program, out)
  program.each do |kind, n, inner|
    case kind
    when 0..2 then out << Fiber.yield
    when 3, 4 then F.times(n) { run(inner, out) }
    when 5 then out << F.rescues(-> { run(inner, out); :fine })
    when 6 then F.ensures(-> { run(inner, out) }, -> { out << :end })
    when 7 then out << F.protects(-> { run(inner, out); :fine })
    when 8 then F.call(->(x) { run(inner, out); x }, n)
    when 9 then n == 1 ? F.fails("C") : raise("Ruby #{n}")
    when 10 then begin; run(inner, out); rescue => e; out << e.message; ensure; out << :ensure; end
    when 11 then out << catch(:done) { run(inner, out); :fine }
    when 12 then throw :done, n
    when 13 then out << F.holds(-> { run(inner, out) }).size
    end
  end
end

60.times do |seed|
  t(seed) do
    random = Random.new(seed)
    out = []
    fibers = Array.new(random.rand(2..6)) { |i| program(random).then { |x| Fiber.new { run(x, out); out << [:last, i] } } }
    300.times do |i|
      f = fibers.sample(random:) or break
      begin
        f.resume(i)
      rescue StandardError => e
        out << e.message
      end
      fibers.delete(f) unless f.alive?
    end
    fibers.each(&:kill)
    out
  end
end
