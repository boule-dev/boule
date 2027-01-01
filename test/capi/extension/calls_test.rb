# Uses calls_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/calls_test.so"
$stdout.sync = true
$stderr = $stdout
T = CallsTest

def t(name = nil)
  r = yield
  puts "#{name}#{" " if name}#{r.inspect}#{" #{r.encoding}" if r.is_a?(String)}"
rescue Exception => e
  puts "#{name}#{" " if name}#{e.class}: #{e.message}#{" cause #{e.cause.inspect}" if e.cause}"
end

raising = -> { raise KeyError, "no key" }
value = -> { 5 }
%i[ensures rescues rescues2 rescues_none rescue_raises protects passes_on protects_null].each do |m|
  t(m) { T.send(m, value) }
  t(m) { T.send(m, raising) }
  t(m) { T.send(m, -> { raise ArgumentError, "bad" }) }
  t(m) { T.send(m, -> { exit 3 }) }
  t(m) { catch(:x) { T.send(m, -> { throw :x, 6 }) } }
  t(m) { [1].each { T.send(m, proc { break 7 }) } }
  t(m) { def jumps(m) = T.send(m, proc { return 8 }); jumps(m) }
  t { T.logged }
  t { $! }
end
t { begin; raise "outer"; rescue; T.rescues(raising); $!; end }
t { begin; raise "outer"; rescue; T.protects(value).last; end }
t { begin; raise "outer"; rescue; T.passes_on(raising); end }
t { T.set_errinfo(5) }
t { T.set_errinfo(nil) }
t { T.many(3000) }
t { T.raise_exc(IOError, "é") }
t { T.raise_new }
t { T.raise_enc }
t { T.raise_part }
t { [T.arity(1), T.arity(1, 2), T.arity_open(1, 2, 3)] }
t { T.arity }
t { T.arity(1, 2, 3) }
t { T.arity_open }
t { T.warns }

class Checks
  def there = 1
  def respond_to_missing?(name, all) = name == :ghost
  def method_missing(name, *) = name == :ghost ? :boo : super
  private def hidden = 2
end
%i[there ghost hidden nowhere].each { |m| t(m) { [T.check_call(Checks.new, m), T.responds(Checks.new, m)] } }
t { T.check_call(5, :zero?) }
t { T.new_instance(String, "abc") }
t { T.new_instance(Range, 1, 2, true) }
t { T.new_instance_kw(Struct.new(:a, :b), { a: 1, b: 2 }).to_a }
t { T.new_instance(Class.new { def initialize(*a, **k, &b) = (@a = [a, k, b]); def a = @a }, 1, { b: 2 }) { 3 }.a.then { |a, k, b| [a, k, b.call] } }
t { T.this_func }
include T
t { name_in_c }
alias another_name name_in_c
t { another_name }
t { T.requires }
a_proc = T.proc_new(:data)
t { [a_proc.call(1, 2), a_proc.(), a_proc.lambda?, a_proc.arity, [1, 2].map(&a_proc)] }
t { T.proc_call(->(a, b) { [b, a] }, [1, 2]) }
t { T.block_proc { 9 }.call }
t { T.block_proc }
t { T.yields_values { |a, b| [a, b] } }
t { T.yields_values }
class Own
  def inside = T.yields_values { [self.class, [1].map { self.class }] }
end
t { Own.new.inside }

class Swallows
  def each
    yield 1
    yield 2
    :end
  rescue => e
    [:rescued, e]
  ensure
    puts "left"
  end
end
t { T.stops(Swallows.new, 2) }
t { T.stops(Swallows.new, 3) }
t { T.stops([1, 2, 3], 2) }

t { [T.sized(1, 2).size, T.sized(1) { |n| n }] }
t { [T.unsized.size, T.unsized.to_a, T.unsized.inspect] }

5.times { |how| t("foreach #{how}") { T.foreach({ a: 1, "b" => 2, 3 => 3, nil => 4 }, how) } }
t { T.foreach({}, 0) }
t { T.hash_all({ a: 1, b: 2 }, :a) }
t { T.hash_all(Hash.new { 5 }.merge(b: 2), :a) }
t { T.hash_all(Hash.new(5), nil) }

["def", "é", "", "\xff"].each { |s| t { T.str_all(s) } }
t { T.interned.map { [_1, _1.encoding] unless _1 == true } }
["", "a", "é", "\xff"].each { |x| t(x.bytes) { T.interned_bytes(x).map { [_1, _1.encoding] } } }
t { [T.interned[0].equal?(-"a"), T.interned[2].equal?(T.interned[2]), T.interned[2].equal?(-"c\u00e9")] }
t { T.formats("a\"é") }
t { ["aéあ", "\xffa", "aé".encode("UTF-16LE"), "é".b].map { T.lengths(_1) } }
t { T.formats(nil) }
t { T.formats(:sym) }
t { T.encode("é", "UTF-16LE", 0) }
t { T.encode("é", Encoding::US_ASCII, 0).encoding }
t { T.encode("é\xff", "ISO-8859-1", 0) }
t { T.encode("a\xffb", "UTF-16BE", 2) }
t { T.encode("aあb", "ISO-8859-1", 0x20) }
t { T.enc_index(+"abc", "ISO-8859-1") }
t { T.enc_index(+"abc", Encoding::BINARY) }
[["12", 10, true], ["0x1f", 16, true], ["1_000", 10, true], ["12x", 10, false], ["12x", 10, true], ["", 10, false], ["z", 36, true], ["-5", 0, true], ["1" * 30, 10, true], ["  7 ", 10, true]].each { |a| t(a) { T.numbers(*a) } }
[["1.5", true], ["1.5x", false], ["1.5x", true], ["", false], ["", true], ["1e3", true], ["1_0.5", true], ["  2 ", true]].each { |a| t(a) { T.floats(*a) } }
[2**64, -2**64, 2**100, 2**62].each { |n| t { T.big(n) } }
[2**62, 2**63 - 1, 2**63, -2**63, 2**64 - 1, 2**64, -2**62 - 1].each { |n| t(n) { T.big_ll(n) }; t(n) { T.big_ull(n) } }

converts = Class.new { def to_str = "str"; def to_ary = [1]; def to_hash = { a: 1 }; def self.name = "Converts" }
t { T.checked(converts.new) }
t { T.checked("x") }
t { T.checked(5) }
class Wrong; def to_str = 5; end
t { T.checked(Wrong.new) }
t { [T.converts("a"), T.converts(converts.new)] }
t { T.converts(5) }
t { T.converts(nil) }
module Outer; class Inner; end; end
t { T.class_names(Outer::Inner) }
t { T.from_path("Outer::Inner") }
t { T.from_path("Outer::Missing") }
t { T.from_path("Comparable") }
t { c = T.aliased(Class.new { def to_s = "me" }, Comparable); [c.new.other_name, c.include?(Comparable)] }
t { o = Object.new; [T.single(o).singleton_class?, T.single(o) == o.singleton_class, T.single(String).inspect] }
t { T.single(5) }
t { o = T::Freezes.new; [o.frozen_after(-> {}), o.frozen_after(-> { o.freeze })] }
t { %i[ab abc +].map { T.same_symbol(_1) } }
t { [T.nan_same(Float::NAN), T.nan_same(1.5)] }
require "stringio"
t { io = StringIO.new; [T.writes(io, "abc"), T.writes(io, 5), io.string] }
t { T.structs }
t { T::Pair.new(1, 2) == T::Pair.new(1, 2) }
t { [T.memory(10), T.memory(20000)] }

key_error = -> { raise KeyError, "k" }
t { l = []; [T.cast_ensure(-> { 5 }, l), l] }
t { T.cast_ensure(key_error, []) }
t { T.cast_rescue(key_error) }
t { T.cast_protect(KeyError.new("k")) }
t { [T.cast_foreach({ a: 1, b: 2 }), T.logged] }
t { [T.cast_block([1, 2]), T.logged] }
t { T.constant }

t { begin; raise "outer"; rescue => e; T.reraises(-> { raise e }); end }
t { begin; raise "outer"; rescue; T.errinfo; end }
t { T.errinfo_inside(key_error, -> { T.errinfo }) }
t { T.errinfo_inside(-> { 1 }, -> { T.errinfo }) }
t { T.second_error(key_error, -> { raise IOError, "second" }) }
t { T.second_error(-> { 1 }, -> { 2 }) }

t { T.appends(+"", 300_000) }
t { [T.changes_string(+"ab", 3), T.changes_string("ab" * 50, 40).size] }
t do
  s = +"start"
  stop = false
  others = [
    -> { s << "r" * 70 },
    -> { s.setbyte(0, 114) if s.size > 0 },
    -> { s.replace("r") },
    -> { s.count("^start c\0") == 0 or raise s[0, 100] },
    -> { s.dup.size + s.hash }
  ].map { |f| Thread.new { f.call until stop } }
  T.changes_string(s, 30_000)
  2.times.map { Thread.new { T.changes_string(s, 10_000) } }.each(&:join)
  stop = true
  others.each(&:value)
  [s.count("^start c\0"), s.valid_encoding?, T.changes_string(+"x", 1)]
end
t do
  stop = false
  s = +"start"
  others = [-> { s << "r"; s.replace("start") if s.size > 200 }, -> { s << "é" }, -> { s.setbyte(1, 65) }].map { |f| Thread.new { f.call until stop } }
  wrong = T.reads_string(s, 20_000)
  stop = true
  others.each(&:value)
  wrong
end
t { T.appends(+"", 300_000) }

%w[0x1f 0b11 017 0o17 12 -0x1f x].each { |s| [2, 8, 10, 16].each { |base| t([s, base]) { T.prefixes(s, base) } } }
t { T.prefixes("0x1f", 0) }
t { T.prefixes("12", 0) }
t { T.pointers }
t { T.splat([1, 2]) { |a, b| [b, a] } }
t { T.splat(5) { 1 } }
t { T.member(T::Pair.new(1, 2)) }
t { T.includes(Class.new, String) }
t { T.new_instance_kw(Class.new { def initialize(**) = nil }, 5) }
# to_hash uses C itself
t { T.new_instance_kw(Class.new { def initialize(a:) = @a = a; def to_a = [@a] }, Class.new { def to_hash = T.new_instance_kw(Struct.new(:a), { a: 1 }).to_h }.new).to_a }
["Outer::", "Outer:Inner", "Outer::Missing::X", "::Outer", "Outer::Inner::"].each { |s| t(s) { T.from_path(s) } }
class OnlyMissing
  def method_missing(name, *) = name == :to_str ? "missing" : super
end
t { T.check_call(OnlyMissing.new, :to_str) }
t { T.check_call(OnlyMissing.new, :to_int) }
t { T.converts(OnlyMissing.new) }

def T.through_ruby(n) = n == 0 ? raise("at the end") : through_c(n - 1)
t { T.through_c(3) }
begin
  T.through_c(3)
rescue => e
  # CRuby lists the C functions too, Boule does not
  p e.backtrace.grep(/through_ruby/).size
end
t { T.through_c(RUBY_PLATFORM.include?("mingw") ? 40 : 1500) } # CRuby has a smaller stack there
t { catch(:done) { T.define_singleton_method(:through_ruby) { |n| n == 0 ? throw(:done, 5) : through_c(n - 1) }; T.through_c(RUBY_PLATFORM.include?("mingw") ? 40 : 1500) } }
def T.through_ruby(n) = through_c(n)
begin
  raise SystemStackError if RUBY_PLATFORM.include?("mingw") # CRuby does not survive it there
  # this takes minutes when the error gets slower with every C function that it leaves
  T.through_c(0)
rescue SystemStackError => e
  p e.class
end
# the same through functions that catch the error on its way and raise it again
%i[ensures rescues2].each do |m|
  again = -> { T.send(m, again) }
  begin
    again.()
  rescue SystemStackError => e
    p [m, e.class]
  end
end
$stdout.sync = false
$stdout.write "buffered, "
at_exit { puts "at_exit" }
T.at_exit_too
