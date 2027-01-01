# Errors raised in many ways, as often as programs do that use raise to return from several methods at once. run.py compares the backtraces with those
# that .NET's StackTrace gives (BOULE_STACK=0).
require "fiddle"
class Out < StandardError; end
LIBC = Fiddle.dlopen(nil)
QSORT = Fiddle::Function.new(LIBC["qsort"], [Fiddle::TYPE_VOIDP, Fiddle::TYPE_SIZE_T, Fiddle::TYPE_SIZE_T, Fiddle::TYPE_VOIDP], Fiddle::TYPE_VOID)
Two = Struct.new(:n) { def <=>(other) = leave }
def leave(n = 1) = raise(Out, "left")
def down(n, &b) = n == 0 ? b.call : down(n - 1, &b)
def found(tree, x) = tree.each { |y| y.is_a?(Array) ? found(y, x) : (raise Out if x == y) }
def after = begin; yield; nil; ensure; $after = 1; end
def again = (begin; leave; rescue Out; leave; end)
def method_missing(name, *) = name == :nothing ? leave : super
def respond_to_missing?(*) = false
define_method(:defined) { leave }
def self.to_str = leave
eval "def evaled = [1].each { leave }", nil, "eval.rb", 7
def suspended = Fiber.new { Fiber.yield(1); down(3) { leave } }.tap(&:resume).resume

WAYS = {
  # first, as such code belongs to a DynamicMethod, which .NET tells little about
  callback: -> {
    compare = Fiddle::Closure::BlockCaller.new(Fiddle::TYPE_INT, [Fiddle::TYPE_VOIDP, Fiddle::TYPE_VOIDP]) { begin; down(2) { leave }; rescue Out => e; $inner = e; end; 0 }
    QSORT.call(Fiddle::Pointer["bac" + ""], 3, 1, compare)
    raise $inner
  },
  net: -> { DotNet::System::Text::RegularExpressions::Regex.Replace("abc", "b") { leave } },
  plain: -> { leave }, deep: -> { down(200) { leave } }, tree: -> { found([1, [2, [3, [4, [5]]]]], 5) }, after: -> { after { leave } }, again: -> { again },
  missing: -> { nothing }, define: -> { defined }, send: -> { send(:leave) }, evaled: -> { evaled }, eval: -> { eval("leave") }, tap: -> { 1.tap { leave } },
  sort: -> { [3, 2, 1].sort { leave } }, sort_by: -> { [3, 2, 1].sort_by { leave } }, compare: -> { [Two.new(1), Two.new(2)].sort }, max: -> { [Two.new(1), Two.new(2)].max },
  inject: -> { (1..3).inject { leave } }, map: -> { [1].map(&:leave2) }, hash: -> { Hash.new { leave }[1] }, gsub: -> { "abc".gsub(/b/) { leave } },
  convert: -> { "a" + self }, integer: -> { Integer("z") }, divide: -> { 1 / 0 }, frozen: -> { "a".freeze << "b" }, fetch: -> { {}.fetch(:a) }, pattern: -> { 1 => String },
  enumerator: -> { [1].each.tap(&:next).next }, lazy: -> { (1..).lazy.map { leave }.first }, external: -> { Enumerator.new { leave }.next },
  fiber: -> { Fiber.new { leave }.resume }, suspended: -> { suspended }, thread: -> { Thread.new { Thread.current.report_on_exception = false; down(2) { leave } }.join },
  block_to_proc: -> { proc { leave }.call }, method: -> { method(:leave).to_proc.call(1) }, instance: -> { Object.new.instance_exec { raise Out } },
  regexp: -> { Regexp.new("(") }, catch: -> { catch(:x) { leave } },
}

times = (ARGV[0] || 300).to_i
kept = WAYS.to_h { |name, way| [name, []] }
WAYS.each do |name, way|
  times.times do |i|
    way.call
    raise "#{name} raises nothing"
  rescue Out, StandardError => e
    kept[name] << e if i < 3 || i % 50 == 0 || i == times - 1
  end
end
# Long after: the methods were compiled again meanwhile, and some code is garbage
200.times { |i| eval("def gone#{i} = [#{i}].map { it + 1 }; gone#{i}") }
3.times { GC.start }
kept.each do |name, errors|
  shown = errors.map { |e| [e.class, e.message[0, 60], e.backtrace.size, e.backtrace.first(12), e.backtrace.last(2)] }
  shown.tally.each { |x, n| puts "#{name} #{n} #{x.inspect}" }
end
