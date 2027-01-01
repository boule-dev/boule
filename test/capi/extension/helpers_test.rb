# Uses helpers_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/helpers_test"
T = HelpersTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.gsub(/0x\h+/, "0x")}"
end

# structs without a type
Counter = T::Counter
c = Counter.new
t { [c.next, c.next, Counter.wrap.next, Counter.empty.empty?, c.empty?] }
t { T.as_typed(c) }
t { T.as_typed(1) }
t { [T.is_typed(c), T.is_typed(1)] }
[c, Counter.wrap, T.typed_new].each { |v| t { T.has_type(v) }; t { T.untyped_get(v) }; t { T.check_type(v) } }
t { T.as_typed(T.typed_new) }
[1, nil, "a", proc {}].each { |v| t { T.untyped_get(v) }; t { T.check_type(v) } }
[Counter.new, Counter.wrap].each do |v|
  30.times { v.keep(Counter.wrap) }
  t { v.take { v.keep(nil); 3.times { GC.start; 100.times { Counter.wrap } } } }
end
def many = 200.times { Counter.new; Counter.wrap; Counter.empty }
many
5.times { GC.start; many }
t { T.count_freed.divmod(10_000).map { |n| n > 100 } } # how many of wrap and of new
t { c.next }

# classes
module Extra
  def extra = "extra #{super() rescue "alone"}"
  def self.extended(x) = puts("never")
  def self.included(x) = puts("never")
  def self.prepended(x) = puts("never")
end
class Base
  @@shared = 1
  LIMIT = 5
  def extra = "own"
  def one = 1
  def gone = 2
  private def secret = 3
  protected def guarded = 4
  def self.method_undefined(n) = puts("undefined #{n}")
  def self.method_added(n) = puts("added #{n}")
  def self.inherited(c) = puts("inherited")
end
t { o = Object.new; T.extend(o, Extra).extra }
t { T.extend(Object.new, String) }
[1, nil, "a"].each { |v| t { T.include(Class.new, v) }; t { T.prepend(Class.new, v) } }
t { T.extend("a".freeze, Extra) }
t { T.prepend(Base, Extra) == Base.ancestors && Base.new.extra }
t { T.prepend(Base, String) }
t { T.alias(Base, :uno, :one); Base.new.uno }
t { T.alias(Base, :uno, :nothing) }
t { T.alias(nil, :uno, :one) }
t { T.undef(Base, :gone); Base.new.respond_to?(:gone) }
t { T.undef(Base, :nothing) }
t { T.undef(nil, :one) }
%i[one secret guarded gone nothing].each { |n| t(n) { T.bound(Base, n) } }
t { T.bound(T.singleton_class, :nowhere) }
[Base, Object, BasicObject, Class, Extra, 1, nil, Base.singleton_class].each { |s| t(s) { k = T.class_new(s); [k.superclass, k.name, k.instance_of?(Class)] } }
t { m = T.module_new; [m.class, m.name, m.instance_methods] }
t { k = T.class_id(Base); Named = k; [k.name, k.superclass, k.respond_to?(:method_undefined)] }
t { k = T.class_id_under(Extra, String); [k, k.superclass, T.class_id_under(Extra, String).equal?(k)] }
t { T.module_id.class }
t { [T.mod_name(Base), T.mod_name(Class.new), T.mod_name(Extra::Under), T.mod_name(Extra)] }
t { T.mod_name(Base.singleton_class) }
t { [T.cvar_get(Base, :@@shared), T.cvar_get(Named, :@@shared)] }
t { T.cvar_get(Base, :@@nothing) }
t { T.cvar_set(Named, :@@shared, 2); T.cvar_set(Named, :@@mine, 3); [Base.class_variables, Named.class_variables.sort, T.cv_get(Base, "@@shared")] }
t { T.cv_set(Base, "@@new", 4); T.cv_get(Named, "@@new") }
["new", "@new", "@@", "@@1"].each { |n| t(n) { T.cv_get(Base, n) } }
t { [T.remove_const(Base, :LIMIT), Base.const_defined?(:LIMIT)] }
t { T.remove_const(Base, :LIMIT) }
t { [T.allocators(Counter), T.allocators(Class.new(Counter))] }
# an allocator that comes after the first objects
class Late; end; class Other; end
t { [Late, Other].map { |c| 3.times.map { T.is_data(c.new) } } }
t { T.allocate_later(Late); [Late, Class.new(Late), Other].map { |c| 3.times.map { T.is_data(c.new) } } }

# objects
class Thing
  attr_accessor :a, :b
  def initialize(a, b) = (@a, @b = a, b)
  def initialize_copy(o) = puts("copies")
end
x = Thing.new(1, "b").freeze
t { x = T.clone_it(x); [x.a, x.b, x.frozen?] }
t { s = "a".dup; def s.own = 5; s = T.clone_it(s); [s, s.own, s.frozen?] }
t { [T.clone_it(1), T.clone_it(nil), T.clone_it(:a), T.clone_it([1].freeze).frozen?] }
t { [T.init_copy([1], [2]), T.init_copy(c, c).equal?(c)] }
t { T.init_copy([1], "a") }
t { T.init_copy([1].freeze, [2]) }
t { [x, [1], Class.new.new].map { |v| T.any_to_s(v).gsub(/0x\h+/, "0x") } }
t { [x, "a", 1, nil, true, :a].map { |v| T.obj_id(v) == v.object_id } }
class Same
  def ==(o) = 5
  def eql?(o) = nil
end
[[1, 1], [1, 1.0], ["a", "a"], [Same.new, 1], [Float::NAN, 1.0], [2**70, 2**70], [nil, false]].each { |a, b| t { T.equal(a, b) } }
t { T.variables(x) }
t { T.variables(Thing.new(nil, 2)) }
t { s = +"a"; s.instance_variable_set(:@s, 1); T.variables(s) }
t { [T.variables(1), T.variables(nil), T.variables([])] }
Pair = Struct.new(:left, :right)
t { [T.members(Pair), T.noinit(Pair), T.members(Struct.new(:a, keyword_init: true))] }

[Pair.new(1, 2), 1..2, ("a"...), (..2)].each { |s| (-4..3).each { |i| t([s, i]) { T.part(s, i) } } }

# conversions
class Converts
  def initialize(v) = @v = v
  %i[to_int to_str to_ary to_hash].each { |n| define_method(n) { @v } }
end
values = [1, 2**70, 1.9, -1.9, 1e30, Float::NAN, nil, true, "1", :a, [1], { a: 1 }, 3r, Converts.new(nil), Converts.new(1), Converts.new("s"), Converts.new([1]), Converts.new({ b: 1 }), Object.new]
values.each_with_index { |v, i| %i[to_int to_str to_ary check_convert to_ushort].each { |n| t([i, n]) { r = T.public_send(n, v); r == [v] ? :itself : r } } }
[0, 65535, 65536, -1, -32768, -32769, 65535.9, -0.5, -1.5, -32769.0, 2**64, -2**64, 2**63, -2**63].each { |v| t(v) { T.to_ushort(v) } }
[[255, 16], [-255, 2], [0, 36], [35, 36], [5, 1], [5, 37]].each { |a| t(a) { s = T.fix2str(*a); [s, s.encoding] } }
[1.5, -1e30, 0.0, 1e300, Float::INFINITY, -Float::INFINITY, Float::NAN].each { |d| t(d) { T.dbl2big(d) } }
[[1, 2], [1, 0], [1.5, 2r]].each { |a| t(a) { T.complex(*a) } }
[[1, 2, false], [1, nil, true], ["a", "b", true], [1, "a", false]].each { |a| t(a) { T.range(*a) } }
data = [*1..200].pack("C*") + "\xFF".b * 24 + "\0" * 32
strings = [data, data[0, 8], data[208, 8], data[200, 24], data[160, 16], data[224, 32], "\0" * 7 + "\x80", "\x80" + "\0" * 15, "\xFF" * 8, ""]
flags = [1, 2].product([0x10, 0x20, 0x40], [0, 0x80, 0x200, 0x280], [0, 0x100]).map(&:sum)
strings.each_with_index do |s, i|
  [1, 2, 4, 8].each do |size|
    [0, 1, size * 8 - 1].each { |nails| t([i, size, nails]) { flags.map { |f| T.unpack(s, size, nails, f) }.then { |all| all.size > 0 && all.map { |k, n| [k, n.to_s(36)] } } } }
  end
end

["0", "1.5", "-2.5e3x", "+.5", " \t\n7", "1.", "1.x", "1e", "1e+", "1.5e-400", "1e400", "", ".", "-", "-.", "e5", "inf", "nan", "-Infinity", "0x", "0x1F", "-0x1.8p3", "0xg", "0x.", "-0x..", "+0x.p1", "0x.p", "0x.8", "0x1.", "0x1p", "0xeP", "-0x1.8p+", "0x1.8p-1z", "0xp1", "1,5", "1_000",
  "123456789012345678901234567890", "0.1" + "0" * 50 + "1", "2.2250738585072014e-308", "9007199254740993", "abc"].each { |s| t(s) { T.to_double(s) } }

# strings
[["a", "b"], ["b", "a"], ["a", "a"], ["a", "ab"], ["é", "é".b], ["é".b, "é"]].each { |a| t(a) { T.compare(*a) } }
class OwnString < String; end
["aé\n\"\#{", "é".encode("UTF-16LE"), "\xff", ""].each { |s| t { T.describe(s) } }
t { [OwnString.new("a"), "a".b].map { |s| T.like(s).then { |l| [l.bytes, l.class, l.encoding] } } }
["a", :a, /a/, Encoding::UTF_8, "a".encode("UTF-16BE"), 1, nil, []].each { |v| t(v) { T.encoding(v) }; t(v) { T.compatible(v) } }

# arrays, hashes, sets
t { a = [1, 2]; [T.shift(a), a, T.shift(a), T.shift(a), a] }
t { a = [1]; [T.unshift(a, 2).equal?(a), a, T.clear(a).equal?(a), a] }
t { a = [1, 2, 3]; [T.reverse(a).equal?(a), a, T.replace(a, [4, 5]).equal?(a), a, T.replace(a, a)] }
t { T.replace([1], Converts.new([7])) }
t { T.replace([1], 1) }
t { [0, 1, 3, 6].map { |n| T.resize([1, 2, 3], n) } }
t { T.resize([1], 2**61) }
t { a = [0]; [T.cat(a).equal?(a), a] }
f = [1, 2].freeze
t { T.shift(f) }
t { T.shift([].freeze) }
t { T.unshift(f, 1) }
t { T.clear(f) }
t { T.reverse(f) }
t { T.replace(f, f) }
t { T.resize(f, 2) }
t { T.cat(f) }
t { T.shift(1) if false; [T.aref([1, 2, 3], 1), T.aref([1, 2, 3], 1, 2), T.aref([1, 2, 3], 0..1), T.aref([1], 5)] }
t { T.aref([1]) }
t { T.fetch({ a: 1 }, :a) }
t { T.fetch({ a: 1 }, :b) }
t { T.hash_start }
t { T.set }

# time
ENV["TZ"] = "Asia/Tokyo"
[[0, 0], [1, 1_500_000], [1, -1], [-5, 999], [10**10, 2_000_000_001], [5, -3_000_000_000]].each { |a| t(a) { T.time_new(*a).map { |x| [x.to_i, x.nsec, x.utc_offset] } } }
[[0, nil], [1.5, nil], [3r / 2, 3600], [0, "+09:00"], [0, "UTC"], [0, "nonsense"], [0, 100_000]].each { |a| t(a) { x = T.time_num_new(*a); [x.to_i, x.subsec, x.utc_offset, x.utc?] } }
t { [T.time_offset(Time.at(0)), T.time_offset(Time.at(0).utc), T.time_offset(Time.at(0, in: "-02:30"))] }
[Time.at(5, 1234567, :nsec), 1, 1.25, -1.25, 5r / 4, -1, -5r / 4, nil, "a", 2**70, 1e30].each { |v| t(v) { T.timeval(v) }; t(v) { T.interval(v) } }

# the garbage collector, threads, the end of the program
t { T.collect }
t { T.disable }
m = T.mutex_new
t { [m.class, T.locks(m)] }
[1, nil, Object.new, T.typed_new].each { |v| t { T.locks(v) }; t { T.synchronize(v) { 1 } } }
t { T.synchronize(m) { |x| [x.equal?(m), m.locked?, m.owned?] } }
t { T.synchronize(m) { raise "inside" } }
t { m.locked? }
t { m.synchronize { T.synchronize(m) { 1 } } }
n = 0
4.times.map { Thread.new { 200.times { T.synchronize(m) { v = n; Thread.pass; n = v + 1 } } } }.each(&:join)
t { n }
t { [T.alone, Thread.new { T.alone }.value] }
at_exit { puts "first" }
T.at_end("one")
T.at_end("two")
at_exit { GC.start; puts "last" }
