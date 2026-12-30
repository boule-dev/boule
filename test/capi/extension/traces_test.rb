# Uses traces_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
# TracePoint: files that name it are compiled with the events for lines and blocks
require "#{ARGV[0]}/traces_test"
T = TracesTest
T.path = __FILE__
LINE, CLASS, END_, CALL, RETURN, C_CALL, C_RETURN, RAISE, B_CALL, B_RETURN = 10.times.map { 1 << it }
RESCUE = 0x4000

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.gsub(/0x\h+/, "0x")}"
end

class Example
  def one(a) = two(a).size
  def two(a)
    b = a.to_s
    b
  end
  alias other two
  def fails
    raise ArgumentError, "no"
  rescue ArgumentError
    :rescued
  end
  def block = [3].each { |x| x.to_s }
end

def events(point)
  T.enable(point)
  yield
ensure
  T.disable(point)
  T.seen.reject { |e| e.include?(:enable) || e.include?(:disable) || e.include?(TracesTest.singleton_class) }.each { |e| p e }
end

x = Example.new
puts "calls"
events(T.new(CALL | RETURN, :data, nil)) { x.one(1); x.other(5) }
puts "calls of C"
events(T.new(C_CALL | C_RETURN, 5, nil)) { "abc".upcase; x.two(3) }
puts "raise"
events(T.new(RAISE | RESCUE, 5, nil)) { x.fails }
puts "class"
events(T.new(CLASS | END_, 5, nil)) { eval("class Example; end", binding, __FILE__, 100) }
puts "lines"
events(T.new(LINE, 5, nil)) do
  a = 1
  b = a + 1
end
puts "blocks"
events(T.new(B_CALL, 5, nil)) { x.block }
puts "events that never come"
events(T.new(0x100000, 5, nil)) { x.one(1) } if RUBY_ENGINE != "ruby"

point = T.new(CALL, 1, nil)
t { [T.enabled(point), T.enable(point), T.enable(point), T.enabled(point), point.enabled?, T.disable(point), T.disable(point), T.enabled(point), T.seen.clear] }
t { point.class }
t { point.enable { x.two(1) }; T.seen.map { _1[4] } }
t { T.outside(point) }
t { T.enable(1) }
t { T.new(CALL, 1, 5).class }
ruby = TracePoint.new(:call) { }
t { [T.enable(ruby), ruby.enabled?, T.disable(ruby), ruby.enabled?] }

# only one thread
here = T.new(CALL, :here, Thread.current)
T.enable(here)
x.two(1)
Thread.new { x.two(2) }.join # CRuby tells of this one as well
T.disable(here)
t { T.seen.first[4] }

# many that nobody keeps
200.times { |i| T.new(CALL, i, nil) }
GC.start
kept = 50.times.map { |i| T.new(CALL, i, nil).tap { T.enable(_1) } }
GC.start
x.two(1)
kept.each { T.disable(_1) }
t { T.seen.map(&:first).sort == (0...50).to_a }

# event hooks
def quiet = T.seen.reject { |e| e.include?(TracesTest.singleton_class) || e.include?(Module) }
T.hook(CALL | RETURN, "first")
x.one(1)
p T.unhook, quiet
T.hook(C_CALL | C_RETURN, "c")
"a".upcase
T.hook(CALL, ["other"])
x.two(1)
p T.unhook_data(["other"]), T.unhook, T.unhook
p quiet.reject { |e| e.include?(:to_s) }
T.raw_hook(CALL | RETURN, :raw)
x.two(1)
p T.unhook, T.unhook_raw, quiet
T.thread_hook(Thread.current, CALL, :mine)
x.two(1)
Thread.new { x.two(2) }.join
p T.unhook_thread(Thread.main), T.unhook_thread(Thread.main), quiet

t { [Example, Example.singleton_class, Comparable, Comparable.singleton_class, "a".singleton_class].map { T.singleton(_1) } }

# threads
Thread.report_on_exception = false
list = []
threads = 5.times.map { |i| T.thread(i * 100, list) }
t { threads.map(&:value).map { |th, to| [threads.include?(th), to.equal?(list)] }.uniq }
t { list.sort }
t { th = T.thread(-1, []); th.join }
t { [T.thread(1, []).group == ThreadGroup::Default, T.thread(1, []).value[1]] }
sleep 0.1
