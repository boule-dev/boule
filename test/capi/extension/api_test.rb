# Uses api_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/api_test.so"
$stdout.sync = true
T = ApiTest

def t(name = nil)
  r = yield
  puts "#{name}#{" " if name}#{r.inspect}#{" #{r.encoding}" if r.is_a?(String)}"
rescue Exception => e
  puts "#{name}#{" " if name}#{e.class}: #{e.message}"
end

numbers = [0, -1, 5, 2**31 - 1, 2**31, -2**31, -2**31 - 1, 2**61, 2**62 - 1, 2**62, -2**62, -2**62 - 1, 2**63 - 1, 2**63, -2**63, -2**63 - 1, 2**64 - 1, 2**64, 1.9, -1.9, 1e30, Float::NAN, nil, "5", true, 3r, Object]
%i[to_long to_ulong to_int to_ll to_double].each { |m| numbers.each { |n| t("#{m} #{n.inspect}") { T.send(m, n) } } }
with_to_int = Object.new
def with_to_int.to_int = 12
t { T.to_long(with_to_int) }
t { T.bigs }
floats = [0.0, -0.0, 1.0, -1.5, 1e300, 1e-300, 5e-324, Float::MAX, Float::MIN, Float::INFINITY, -Float::INFINITY, Float::NAN, 1.72723e-77, 1.15792e+77, 2.0**-255, 2.0**-256, 2.0**256, 2.0**257]
floats.each { |f| t { [T.fixable(f), T.arity_all(f)] } }
t { [1, 2**62, 2**64, "", nil].map { T.fixable(_1) } }

S = Struct.new(:a)
objects = [nil, true, false, 1, 2**70, 1.5, 1e300, :a, "a", /a/, "a".match(/a/), [], {}, S.new(1), Object.new, Object, Kernel, 2r, 1i, 1..2, $stdout, Exception.new("e"), T::Counter.new, proc {}, Time.now, Thread.current, Encoding::UTF_8,
  method(:puts), [].each, Random.new(1)]
objects.each { |o| t(o.class) { T.type_of(o) } }
objects.each { |o| t("#{o.class} as String") { T.check_type(o, 5) } }
[1, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 17, 18, 19, 20, 21].each { |n| t("type #{n}") { T.check_type("x", n) } }
single = +"s"
def single.x = 1
t { T.class_of(single).map(&:inspect).map { _1.sub(/0x\h+/, "0x") } }
t { [T.class_of(1), T.class_of(nil), T.class_of(:a), T.class_of(Object).first] }
t { [T.kind_of([], Enumerable), T.kind_of([], Hash), T.kind_of(1, Comparable)] }
t { T.kind_of(1, 2) }
t { [1, :a, "a", "a".freeze, nil, [], [].freeze, Object.new].map { T.frozen(_1) } }
a = [1]
t { [T.frozen(a), a.freeze && T.frozen(a), T.freeze_it(+"x"), T.freeze_it(5)] }
t { T.check_frozen(a) }
t { T.check_frozen("lit".freeze) }
t { T.check_frozen(:a) }
t { T.check_frozen([]) }

t { T.names(:abc) }
t { T.names(:"with space é") }
t { T.names(:+) }
t { T.names("abc") }

t { T.str_info("hello") }
t { T.str_info("") }
t { T.str_info("héllo\0x"[1..]) }

s = +"hello"
part = s[0, 3]
t { [T.str_upcase(s), s, part, s << "x", T.str_upcase(s)] }
t { T.str_upcase("abc".freeze) }
t { s = "é" * 3; T.str_upcase(s << "abc"); [s, s.length, s.valid_encoding?] }
t { T.str_build.map { [_1, _1.encoding] } }
t { T.str_negative(-1) }
t { T.str_cat(+"é", "ü") }
t { T.str_cat("a".freeze, "b") }
t { T.str_copies(+"abc") }
t { T.str_copies("abc".freeze) }
class Sub < String; end
t { T.str_copies(Sub.new("x")).first(2).map(&:class) }
with_to_str = Object.new
def with_to_str.to_str = "from to_str"
[:str_value, :str_value_ptr, :str_value_cstr].each { |m| ["a", with_to_str, 1, nil, :a, "a\0b"].each { |v| t("#{m}") { T.send(m, v) } } }
[1, nil, "a", :a, [1, "x"], 1.5].each { |v| t { T.as_string(v) } }
bad = Object.new
def bad.to_s = 5
def bad.inspect = "bad!"
t { T.as_string(bad).last }
t { T.as_string(bad).first.start_with?("#<Object:0x") }
t { T.format("wörld") }
t { T.format([1, :b]) }
t { T.format_long.size }
["é", "a".b, "x".encode("US-ASCII"), "é".encode("ISO-8859-1"), "é".encode("UTF-16LE")].each { |v| t { T.encodings(v) } }

t { T.ary_build }
t { T.ary_read([1, 2, 3, 2**70]) }
t { T.ary_store([], 2, :x) }
t { T.ary_store([1], -3, :x) }
t { T.ary_store([].freeze, 0, :x) }
t { T.ary_push([].freeze, 0) }
t { T.hash_build(:a) }
t { h = T.hash_build(k = +"key"); [h, h.keys[0].frozen?, h.keys[0].equal?(k)] }
t { T.hash_get(Hash.new { |_, k| [k] }, 1) }
t { T.hash_get(Hash.new(7), 1) }
t { T.hash_get({}, 1) }
t { h = {}; [T.hash_set(h, 1, 2), h] }
t { T.hash_set({}.freeze, 1, 2) }

t { T.arity0.equal?(T) }
t { T.arity0(1) }
t { T.arity3(1, 2, 3) }
t { T.arity3(1, 2) }
t { T.arity_all }
t { T.arity_all(1, *[2, 3], a: 4) }
t { T.arity_all(**{}) }
t { T.arity_array(1, 2) }
t { T.arity15(*1..15) }
t { %i[arity0 arity3 arity_all arity_array arity15].map { [T.method(_1).arity, T.method(_1).parameters] } }
t { T.method(:arity3).owner == T.singleton_class }
t { T.call([3, 1, 2], :sort, []) }
t { T.call("abc", :sub, ["b", "x"]) }
t { T.call(Object.new, :initialize, []) }
t { T.call(1, :nope, []) }
t { T.yields(1) }
t { T.yields(1) { |a, b| [a, b] } }
t { T.yields([5, 6]) { |a, b| [a, b] } }
t { T.yields(1) { |*a| a } }
t { T.yields(1) { break :broken } }
t { T.yields(1) { next 4 } }
t { T.yields(1) { raise "in block" } }
t { T.yield_only }
def returns = T.yields(1) { return :returned }
t { returns }
t { T.block_call([1, 2], :map) }
t { T.block_call(3, :times) }
t { T.block_break([1, 2, 3], 2) }
t { T.block_break([1, nil, 3], 2) }
t { T.block_break([1], 2) }
t { T.catches }
t { catch(:x) { T.call(self, :throw, [:x, 5]) } }

t { T.raises(ArgumentError, :sym) }
t { T.raises(Class.new(StandardError) { def self.name = "Own"; def self.to_s = "Own" }, nil) }
t { T.raise_object(IOError.new("made")) }
t { T.raise_object(5) }
begin
  T.raises(KeyError, 1)
rescue => e
  t { e.message }
ensure
  puts "ensure"
end

t { T.define_things }
t { d = T::Defined.new; [d.public_one.equal?(d), T::Defined.single, T::Mixin.both, T::Defined::FIRST, T::Defined::SECOND] }
t { T::Defined.new.private_one }.to_s
t { T::Defined.private_instance_methods(false) + T::Defined.protected_instance_methods(false) + T::Defined.public_instance_methods(false) }
t { T::Defined.instance_method(:to_s) }
t { T::NoNew.new }
t { api_test_global }
t { T.define_class("Again", Array) }
t { T.define_class("Again", Hash) }
t { T.define_class("Mixin", Hash) }
t { T.define_module("Again") }
t { T.define_module("Mixin") }
class Watched; def self.inherited(k) = puts("inherited #{k.inspect}"); end
t { T.define_class("Child", Watched).superclass }
t { T.constants(T::Defined, :FIRST) }
t { T.constants(T::Defined, :String) }
t { T.constants(T::Defined, :Nope) }
t { o = Object.new; [T.variables(o), o.instance_variables] }
t { T.variables(Object.new.freeze) rescue $!.message.include?("frozen Object: #<Object:0x") }
t { T.variables(+"str") }

c = T::Counter.new
t { [c.add, c.add, c.object] }
t { c.object = [1, 2, 3].map(&:to_s); GC.start; [c.object, T.as_parent(c), T.is_counter(c), T.is_counter(5), T.is_counter(T.other_new)] }
t { d = c.dup; [d.add, c.add, d.object.equal?(c.object), d.class] }
t { T.as_other(c) }
t { T.as_other(5) }
t { T.as_parent(T.other_new) }
t { Class.new(T::Counter).new.add }
require "objspace"
t { c = T::Counter.new; size = ObjectSpace.memsize_of(c); 3.times { c.add }; ObjectSpace.memsize_of(c) - size } # its type tells the size
t { T::Counter.allocate.add }
t { T::Counter.instance_method(:add).bind_call(Object.new) }
t { c.add(1) }
count = ENV["BOULE_CAPI_STRESS"] ? 200 : 10_000
count.times { x = T::Counter.new; x.object = "#{x.add}"; x.object = x }
50.times { |i| GC.start; T.memory; break if i > 1 && T.counter_count < count * 0.9; sleep 0.01 } # on a busy machine, finalizers run later
t("freed") { T.counter_count < count * 0.9 }
t { T.memory }
t { T.memory_overflow }
t { T.keep(Object.new.then { "#{1} kept" }); 1000.times { +"garbage" }; GC.start; T.keep(nil) }
t { T.without_gvl(-> { Thread.new { T.to_long(5) }.value }) }
t { 4.times.map { |i| Thread.new { (1..500).sum { |j| T.call([i, j], :sum, []) + T.yields(j) { 1 }.sum } } }.map(&:value) }

t { a = []; T.each_wrapped([1, 2]) { |x| a << x }; a }
t { T.each_wrapped([1, 2]) { |x| break x } }
t { T.each_wrapped([1]) }
t { catch(:z) { T.each_wrapped([1]) { throw :z, 9 } } }
t { [T.given_in_block([1]) { }, T.given_in_block([1])] }
class Collection
  def initialize(a) = @a = a
  def each(&b) = ApiTest.inner_each(@a, b)
end
t { T.outer_break(Collection.new([1, 2, 3])) }
class SavesBlock
  attr_reader :block
  def each(&b) = @block = b
end
t { s = SavesBlock.new; [T.outer_break(s)[0], s.block.call(1)] }
class OwnError < StandardError
  attr_reader :more
  def initialize(m = "x", more = 2) = (@more = more; super("own #{m}"))
end
t { T.raises(OwnError, 1) }
t { [T.exception_new(OwnError).more, T.exception_new(OwnError)] }
t { T.exception_new(Class.new(StandardError) { def initialize(*) = raise("in initialize") }) }
t { begin; begin; raise "first"; rescue; T.raises(IOError, 1); end; rescue => e; e.cause; end }
t { [T.frozen_after(+"a"), T.encoding_after(+"a"), T.class_after(+"a"), T.yield_freezes(+"a", &:freeze), T.yield_freezes(+"a") { }] }

class OwnHash < Hash
  def []=(k, v)
    super(k.to_s, [v])
  end
  def [](k) = "own"
  def default(k = nil) = [:default, k]
end
t { h = T.hash_set(OwnHash.new.freeze, 1, 2) }
t { h = OwnHash.new; T.hash_set(h, 1, 2); [h.to_a, T.hash_get(h, 1), T.hash_get(h, 2)] }
t { [T.hash_get(Hash.new(3), 1), T.hash_get(Hash.new { |h, k| h[k] = [k] }, 1)] }
t { h = {}.compare_by_identity; k = +"a"; T.hash_set(h, k, 1); [h[k], T.hash_get(h, "a".dup), h.keys[0].equal?(k)] }
t { h = {}; k = +"a"; T.hash_set(h, k, 1); [h.keys[0].equal?(k), h.keys[0].frozen?] }
t { h = { 1 => 2 }; h.each { T.hash_set(h, 2, 3) } }

t { s = +"HELLO"; s =~ /L+/; m = $~; T.downcase(s); [s, m[0], m.pre_match, m.string] }
t { s = +"hello"; T.downcase(s); s.upcase!; T.downcase(s); s.upcase!; s =~ /L+/; m = $~; T.downcase(s); [s, m[0], m.pre_match, m.string] }
t { s = +"HELLO"; d = s.dup; e = s[0, 4]; h = { s => 1 }; T.downcase(s); [s, d, e, h] }
t { T.widths("ab") }
t { T.widths("\u00e9\u00fc") }
t { T.widths(nil) }
Encoding.list.each { |e| t(e) { T.char_lengths("".dup.force_encoding(e)) } }
t { [:"\0", :"\n", :_, :+, :"=", :"\u00e9", :"?"].map { T.symbol(_1) } }
t { T.standard.map(&:fileno) }
t { T.type_of(ENV) }
t { T.ary_sum(Array.new(3000) { _1 }) }
t { T.ary_doubled((1..300).to_a).sum(&:to_i) }
t { T.ary_doubled(%w[a b c]) }
t { o = T.edges_new("abc"); 1000.times { T.edges_new("d") }; GC.start; T.edges_get(o) }
t { o = Object.new; [T.variables_defined(o), T.variables(o), T.variables_defined(o), o.instance_variable_set(:@a, nil), T.variables_defined(o)] }
t { o = Object.new; T.variables(o); o.remove_instance_variable(:@a); T.variables_defined(o) }
t { [T.variables_defined("a"), T.variables_defined(1), T.variables_defined(Class.new { @a = 1 })] }
t { [T.apply([3, 1], :push, [2, 5]), T.apply([3, 1], :sort, []), T.apply(self, :format, ["%d-%s", 1, "x"])] }
t { T.apply([1], :first, [1, 2]) }
t { T.apply([1], :nothing, []) }
t { a = +"a"; b = T.str_plus(a, "\u00e9"); [a, b, b.encoding, b.frozen?] }
t { T.str_plus("a", 1) }
t { s = Class.new(String) { def +(other) = :own }; r = T.str_plus(s.new("a"), s.new("b")); [r, r.class] }
t { T.str_plus("a", Struct.new(:to_str).new("b")) }
t { T.str_plus("\u00e9", "\xE9".b) }
t { ["", "abc", "\u00e9", "a".encode("UTF-16LE"), "a".b, "\xFF".b, "a".dup.force_encoding("ISO-2022-JP")].map { T.str_ascii_only(_1) } }
