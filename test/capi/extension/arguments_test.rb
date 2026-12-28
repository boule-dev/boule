# Uses arguments_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
$stdout.sync = true
$stderr = $stdout
class RubyParent
  def passes(*a, **k, &b) = [a, k, b&.call]
  def above(x) = [self.class, x]
  def twice(v) = [v, self.class]
end
require "#{ARGV[0]}/arguments_test.so"
T = ArgumentsTest

def t(name = nil)
  r = yield
  puts "#{name}#{" " if name}#{r.inspect}#{" #{r.encoding}" if r.is_a?(String)}"
rescue Exception => e
  puts "#{name}#{" " if name}#{e.class}: #{e.message}"
end

%w[0 1 2 01 11 12 * 1* 01* *1 1*1 02 021 & 1& : 1: 01: *: 1:& 11*1:& 011].each do |format|
  t(format) { T.scan(format) }
  t(format) { T.scan(format, 1) }
  t(format) { T.scan(format, 1, 2) }
  t(format) { T.scan(format, 1, 2, 3) { 1 } }
  t(format) { T.scan(format, 1, 2, 3, 4) }
  t(format) { T.scan(format, 1, a: 2) }
  t(format) { T.scan(format, 1, { a: 2 }) }
  t(format) { T.scan(format, a: 2, "b" => 3) }
  t(format) { T.scan(format, **{}) }
  t(format) { T.scan(format, 1, nil) }
end
[0, 1, 3].each { |how| t(how) { T.scan_kw(how, 1, { a: 2 }) }; t(how) { T.scan_kw(how, 1, 2) } if how != 1; t(how) { T.scan_kw(how, 1, 2, { a: 3 }) }; t(how) { T.scan_kw(how, 1, a: 2) } }

[{}, { first: 1 }, { first: 1, second: 2 }, { second: 2, third: nil }, { first: 1, other: 2, "text" => 3 }].each do |h|
  [[1, 0], [0, 1], [1, 1], [2, 1], [1, -2], [0, -4], [3, 0]].each { |r, o| t([h, r, o]) { T.keywords(h.dup, r, o) } }
end
t { T.keywords(nil, 1, 0) }
t { T.keywords(nil, 0, 1) }
[{}, { a: 1 }, { "a" => 1 }, { a: 1, "b" => 2, c: 3 }].each { |h| t(h) { T.extract(h) } }

[T::Parent, T::Child].each do |c|
  o = c.new
  t(c) { o.passes }
  t(c) { o.passes(1, a: 2) { 3 } }
  t(c) { o.passes(1, { a: 2 }) }
  t(c) { o.twice(5) }
  t(c) { o.nothing_above.sub(/0x\h+/, "") }
end
t { T::Child.new.above([1, 2]) }
t { Class.new(T::Child) { def passes(*) = [:ruby, super] }.new.passes(1, b: 2) }
class Starts
  def initialize(*a, **k, &b) = @all = [a, k, b&.call]
  attr_reader :all
end
t { T.starts(Starts, 1, 2).all }
t { T.starts(Starts, 1, { a: 2 }) { 5 }.all }
t { T.starts_kw(Starts, 1, { a: 2 }).all }
t { T.needs_block }
t { T.needs_block {} }

random = Random.new(5)
[0, 1, 5, 40, 3000].each { |n| t(n) { T.table(Array.new(n) { [random.rand(6), random.rand(n.fdiv(3).ceil + 90), random.rand(60)] }.flatten).inspect.then { [_1.sum, _1[0, 300]] } } }
t { T.table((1..200).flat_map { [0, _1, _1] } + (1..190).flat_map { [1, _1, 0] } + [0, 500, 1]) }
t { T.text_table(false) }
t { T.text_table(true) }

[0..2, 0...2, -3..-1, 2.., ..2, 5..9, 9..10, -9..2, 3..1, 1..99, 10..10, 0...0].each { |r| [0, 1, 2, 3].each { |how| t([r, how]) { T.range_part(r, 10, how) } } }
t { T.range_part(5, 10, 0) }
t { T.range_part("a".."b", 10, 0) }
class Between
  def begin = 1
  def end = 5
  def exclude_end? = true
end
[1..2, 1...3, "a".., nil..nil, 5, Between.new, 1.step(9, 2)].each { |r| t { T.range_ends(r) } }

[1, "12", "x", 1.5, nil, [1, 2], { a: 1 }, :a, "0x1f", Object].each { |v| 5.times { |i| t([v, i]) { T.to_kernel(v, i).then { |r| r.is_a?(String) ? r.dup.force_encoding("UTF-8") : r } } } }
t { T.external("é") }
t { T.external("\xff") }
t { T.external("é").map(&:encoding) }
t { T.defaults }
t { T.converted("é", "UTF-8", "ISO-8859-1") }
t { T.converted("é", "UTF-8", "US-ASCII") }
t { T.converted("abc", "UTF-8", "ISO-8859-1") }
t { T.converted("\xe9".b, "ISO-8859-1", "UTF-8") }
t { T.converted("é", "UTF-8", "UTF-8") }
t { T.converted("é", "BINARY", "UTF-8") }
t { T.enc_append(+"aé", "é") }
t { T.enc_append(+"aé", "\xe9".dup.force_encoding("ISO-8859-1")) }
t { T.enc_append(+"a", "\xe9".dup.force_encoding("ISO-8859-1")) }
t { T.lists([1, 2, 3, 4]) }
t { T.text }
t { [T.thread_variable(5), Thread.current[:mine], Thread.new { [Thread.current[:mine], T.thread_variable(6)] }.value, Thread.current[:mine]] }
t { Dir.chdir(__dir__) { T.opens("arguments_test.rb") } }
t { T.opens("arguments_test.rb/none") }
t { [1, 1.0, 2, "a", nil].map { |v| T.includes([1, :b, "a"], v) } }
