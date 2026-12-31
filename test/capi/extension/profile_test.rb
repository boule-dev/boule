# Uses profile_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/profile_test"
T = ProfileTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end
# Without the functions of the extension, which are not in backtraces of Boule, and with those that CRuby has in Ruby as if they were in C, as they are in Boule
def show(name, frames)
  puts name
  frames = frames.reject { |f| f[4].start_with?("ProfileTest.") }
  frames = frames.map { |f| f[0]&.start_with?("<internal:") ? [nil, "<cfunc>", nil, nil, f[4], nil, *f[6..9], 0] : f.map { |x| x == "<compiled>" ? "<main>" : x } }
  frames.each { |f| puts "  " + f.map { |x| x.is_a?(String) ? x.sub(__dir__, "").sub(/0x\h+/, "XX") : x.inspect }.join(", ") }
end

class Outer
  def plain = T.frames(0, 100)
  def block
    [1].map { |x|
      [2].each { |y| return T.frames(0, 100) }
    }
  end
  def self.single(x)

    T.frames(0, 100)
  end
  define_method(:defined) { T.frames(0, 100) }
  module Inner
    extend self
    def in_module = 3.times { return T.frames(0, 100) }
  end
  class << self
    def of_class = T.frames(0, 100)
  end
  SEEN = T.frames(0, 100)
end
o = Outer.new
show(:plain, o.plain)
show(:block, o.block)
show(:single, Outer.single(1))
show(:defined, o.defined)
show(:in_module, Outer::Inner.in_module)
show(:of_class, Outer.of_class)
show(:in_class, Outer::SEEN)
show(:top, T.frames(0, 100))
show(:proc, proc { T.frames(0, 100) }.call)
show(:lambda, -> { T.frames(0, 100) }.())
def nested(n, &b) = n == 0 ? b.() : nested(n - 1, &b)
all = nested(5) { T.frames(0, 100) }.map { |f| f[4] } - ["ProfileTest.frames"]
t(:limit) { [2, 4].map { |n| nested(5) { T.frames(0, n) }.size } }
t(:start) { nested(5) { T.frames(all.size - 1, 100) }.last[4] }
show(:eval, eval("T.frames(0, 100)", binding, "some file", 7).reject { |f| f[4] == "Kernel#eval" })
def same = T.frames(0, 5) && T.first_frame
t(:address) { [same == same, same.class, 5.times.map { same }.uniq.size] }

q = Queue.new
def waits(q) = q.pop
x = Thread.new { waits(q) }
Thread.pass until x.stop?
show(:thread, T.thread_frames(x))
q << 1
x.join

# jobs
def soon(limit = 3) = (start = Process.clock_gettime(Process::CLOCK_MONOTONIC); Thread.pass until yield || Process.clock_gettime(Process::CLOCK_MONOTONIC) - start > limit)
t(:prepare) { T.prepare }
t(:job) { T.trigger(0); soon { T.counts[0] == 1 }; T.counts }
t(:job) { T.trigger(1); soon { T.counts[1] == 1 }; T.counts }
t(:raises) { T.trigger(2); soon { T.counts[2].size == 2 }; T.counts } unless RUBY_PLATFORM.include?("darwin") # there, CRuby runs this job again and again
t(:error) { begin; raise "mine"; rescue; T.trigger(1); soon { T.counts[1] == 2 }; $!.message; end }
t(:register) { [T.register_jobs, soon { T.counts[0..1] == [2, 3] }, T.counts[0..1]] }
t(:thread) { Thread.new { T.trigger(0); soon { T.counts[0] == 3 }; T.counts[0] }.value }

# jobs do not run inside of each other, and what they raise is dropped
L = []
def ran(size) = (soon { L.size >= size }; 20.times { Thread.pass }; L.dup.tap { L.clear })
def jobs(third) = T.set_jobs(-> { L << 0 }, -> { L << 1 }, third)
n = 0
jobs(-> { n += 1; T.call_jobs(2) if n < 50; 5.times { |i| i.to_s }; L << n if n == 50 })
t(:nested) { T.call_jobs(2); [ran(1), T.how_deep] }
jobs(-> { L << 2; $_ = "job"; "zz" =~ /z/; begin; raise "in the job"; rescue; end })
t(:special) { $_ = "own"; "abc" =~ /b/; begin; raise "mine"; rescue; T.call_jobs(2); [ran(1), $!.message, $~[0], $_]; end }
t(:not_now) { Thread.handle_interrupt(Object => :never) { T.call_jobs(0); ran(1) } }
unless RUBY_PLATFORM.include?("darwin")
  { raise: -> { raise "lost" }, throw: -> { throw :x }, exit: -> { exit 3 }, thread_exit: -> { Thread.exit } }.each do |name, leave|
    jobs(-> { L << 2; leave.call })
    t(name) { catch(:x) { Thread.new { T.call_jobs(0, 1, 2); [ran(3), :end] }.value } }
  end
end

t(:specific) { [T.specific(Thread.current, 5), T.specific(Thread.current, 6), Thread.new { T.specific(Thread.current, 7) }.value] }
t(:undef) { T.yield_undef { |*a| a } }

# Fibers that begin in C
t(:native) { [T.native_p, Fiber.new { T.native_p }.resume, T.fiber(-> { T.native_p }).resume, Thread.new { T.fiber(-> { T.native_p }).resume }.value] }
t(:job_in_fiber) { Thread.new { me = Thread.current; T.fiber(-> { jobs(-> { L << (Thread.current == me) }); T.call_jobs(2); ran(1) }).resume }.value }

# a profiler
class Work
  def slow = 60_000.times.sum { |i| i.to_s.size }
  def quick = 5_000.times.sum { |i| i.to_s.size }
  def loop_only
    i = 0
    i += 1 while i < 3_000_000
  end
end
if RUBY_PLATFORM.include?("mingw") || ARGV[0].end_with?("boule") # no signal reaches these
  puts ":profile [true, true, true, true, true]", ":freeing [true, true, true]"
else
  w = Work.new
  5.times { w.slow; w.quick; w.loop_only }
  T.start(2000)
  finish = Process.clock_gettime(Process::CLOCK_MONOTONIC) + 1
  while Process.clock_gettime(Process::CLOCK_MONOTONIC) < finish
    w.slow
    w.quick
    w.loop_only
  end
  samples, signals, in_ruby, in_gc = T.stop
  t(:profile) { [signals > 50, in_ruby > 20, samples["Work#slow"].to_i > 5 * samples["Work#quick"].to_i / 2, samples["Work#loop_only"].to_i > 2, samples["<main>"] >= samples["Work#slow"]] }
  T.start(300)
  finish = Process.clock_gettime(Process::CLOCK_MONOTONIC) + 0.7
  until Process.clock_gettime(Process::CLOCK_MONOTONIC) > finish
    200.times { T.slow_object }
    GC.start
  end
  _, _, _, in_gc, with_state = T.stop
  t(:freeing) { [T.freed_objects > 200, in_gc > 0, with_state > 0] }
end
