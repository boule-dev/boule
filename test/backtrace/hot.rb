# Fails or asks for its stack in many ways (CASES, one per block of lines), and compares the backtrace of the first time with those after .NET has optimised the code: run.py.
# Prints what differs. HOT_FIBER=1 does it all in a Fiber, where other code runs.
class A
  def y(a)
    yield(a.zork)
  end
  def y2
    yield 1
    2
  end
  def arg(a, b = 1); a; end
  def ok(*) = 1
  def stack = raise(caller(1).join("|"))
  def []=(a, b); raise "x"; end
  def each; yield 1; yield nil; end
  include Enumerable
  attr_reader :r
  def coerce(x) = raise("c")
  def to_str = raise("s")
  def kw(a:) = a
  def opt(a, b = 1) = a.zork
  def opt0(a = nil) = a.zork
  def opt2(a, b, c = 1) = c.zork
  def rest(*a) = a.zork
  def bl(&b) = b.call(nil)
  def bl0(&b) = b.call
  def bl2(&b) = b.call(nil, nil)
  def yo; yield nil; end
  def yo2; yield nil, 1; end
  define_method(:dm) { |x| x.zork }
  define_method(:dm0) { zork }
  define_method(:dmo) { |x = 1| x.zork }
  def to_s = raise("to_s")
  def <=>(o) = raise("cmp")
  include Comparable
  def hash = raise("hash")
  def to_ary = raise("ary")
  def initialize(a = 1) = a == nil && raise("init")
  def small(a) = a.zork
  def small2(a)
    small(a)
  end
  def small3(a)
    a = ok(a)
    small2(nil)
  end
  def small_sum(a) = a + 1
  def small_yield(a) = small_block(a) { |x| small(x) }
  def small_block(a) = yield(a)
  def ==(o) = raise("eq")
  def method_missing(n, *a) = n == :mm ? raise("mm") : super
  def respond_to_missing?(*) = false
end

class I1; def initialize(a) = raise("i"); end
class I0; def initialize = raise("i"); end
class I2; def initialize(a, b) = raise("i"); end
class IO1; def initialize(a = 1) = raise("i"); end

class B < A
  def arg(a)
    1
    super
  end
  def nosup
    1
    super
  end
end

CASES = <<'EOS'
x.zork

x.zork(1)

o.small(x)

a = o.small(x)
  a

o.small2(x)

a = 1
  o.small3(a)

[o.small_sum(1), o.small_sum(x)]

o.ok(o.small2(
    o.small(x)))

o.small_yield(x)

x.zork(1, 2)

x.zork(1, 2, 3)

x.zork(1, 2, 3, 4)

zork

zork(1)

x + 1

1 + x

1 - x

x * 2

1 / 0

1 % 0

1 < x

x > 1

'a' + x

x[1]

x[1] = 2

[1][x]

[1].fetch(9)

{}.fetch(1)

Integer(x)

Integer('z')

Float('z')

raise 'a'

raise ArgumentError

raise TypeError, 'x'

o.arg

o.arg(1, 2, 3, 4, 5)

b.arg(1)

b.nosup

o.y(x) { |v| v }

o.y2 { |v|
    x.zork }

[1].each { |v|
    x.zork }

[1, 2].map { |v|
    x.zork(v)
  }

3.times { |v|
    x + v }

{ 1 => 2 }.each { |k, v|
    k + x }

o.each { |v|
    v + 1 }

o.first(1).zork

->(a) { a }.call

->(a) {
    x.zork }.call(1)

proc { |a|
    a.zork }.call(1)

[nil].map(&:zork)

o.send(:zork)

o.public_send(:arg)

Zork

A::Zork

@a.zork

$zork.zork

o.kw

o.kw(b: 1)

o.arg(*[1, 2, 3])

o[1] = 2

x += 1

[nil][0] += 1

o.r.zork

o.arg(1)
   .arg

1 + o

'a' + o

o == 1

o != 1

o.mm

o.mn

i = 0
  while i < 3
    i += 1
    x.zork if i == 2
  end

case x
  when 1 then 1
  else
    x.zork
  end

begin
    1
    x.zork
  ensure
    1
  end

begin
    x.zork
  rescue
    x.zork2
  end

raise(caller(0, 1)[0])

o.ok(o.arg(1),
    x.zork,
    o.arg(1))

[o.arg(1),
   o.arg(2),
   x.zork]

"#{1}
 #{x.zork}"

[1, 2].first('a')

'a'.freeze << 'b'

[1, nil].sort

[1, 2].sort { |a, b|
    x.zork }

[1, 2].inject { |a, b|
    x + 1 }

[1, nil].max

%w[a].inject(:zork)

throw :x

loop {
    x.zork
  }

Object.new.instance_eval {
    zork }

v = x.zork
  v

o.y2 { |a|
    o.y2 { |b|
      [a].each { |z|
        x.zork } } }

1.upto(3) { |i|
    x.zork if i == 2 }

1.step(5, 2) { |i|
    x.zork if i == 3 }

{ a: 1 }.map { |k, v|
    x.zork }

a, b = x.zork
  a

true &&
    x.zork

true ?
    x.zork :
    1

-x

!x.zork

(1..x)

(1..'a')

[1].concat(1)

[1].join(1)

1.divmod(0)

x.fdiv(1)

Class.new(A) { def ok(a) = super.zork }.new.ok(1)

o.opt(1)

o.opt(1, 2)

o.opt0

o.opt0(1)

o.opt2(1, 2)

o.opt2(1, 2, 3)

o.rest

o.rest(1)

o.rest(1, 2)

o.rest(1, 2, 3)

o.rest(1, 2, 3, 4)

o.kw(a: 1).zork

o.bl { |a|
    a.zork }

o.bl { |a, b|
    a.zork }

o.bl { |a = 1|
    a.zork }

o.bl { |*a|
    a.zork }

o.bl0 {
    zork }

o.bl0 { |a|
    a.zork }

o.bl0 { |a = 1|
    a.zork }

o.bl2 { |a|
    a.zork }

o.bl2 { |*a, b|
    b.zork }

o.bl2 {
    zork }

o.yo { |a = 2, *b|
    a.zork }

o.yo2 { |a|
    a.zork }

z = proc { |a = 1|
    a.zork }
  o.yo(&z)

z = proc { |a, b|
    a.zork }
  o.yo(&z)

z = proc {
    zork }
  o.yo2(&z)

o.dm(1)

o.dm0

o.dmo

o.dmo(1)

o.dm

o.to_s

"#{o}"

o < 1

o.between?(1, 2)

o.clamp(1, 2)

{ o => 1 }

{ 1 => 2 }[o]

[o].include?(1)

[o].index(1)

[o].flatten

[o, o].sort

[o, o].min

[o, o].uniq

I0.new

I1.new(1)

I2.new(1, 2)

IO1.new

IO1.new(1)

I1.new

a = I0.new
  a

o.method(:opt).call(1)

o.method(:dm).to_proc.call(1)

x.tap { |a|
    a.zork }

x.then { |a|
    a.zork }

[o].each(&:opt0)

[o].map(&:opt0)

'a'.center

'a' * -1

'a' * x

'a'.sub(1, 2)

'a'.sub(/a/) {
    zork }

'a'.gsub(/a/) { |m|
    m.zork }

'a'.scan(1)

'a'.to_i(99)

''.ord

(-1).chr

'a'.to_sym.zork

'a'.unpack(1)

'a'.tr(1, 2)

1.to_sym

Integer.sqrt(-1)

Math.sqrt(-1)

Math.sin(x)

2 ** x

1 & x

1 | 1.5

1 << x

1.clamp(2, 1)

1.5 + x

(0.0 / 0).to_i

1.5.round(x)

(-1).digits

[1].first(-1)

[1].sample(-1)

[1].rotate(x)

[1].zip(1)

[[1], [1, 2]].transpose

[1].combination(x)

[1].flatten('a')

[1].insert(-5, 1)

[1, 2].freeze << 1

[1].freeze.push(1)

['a'].sum

[1].each_slice(0)

[1].each_cons(0) { }

[1, x].reduce(:+)

[1].each_with_index.map { |a, i|
    x.zork }

[1].group_by { |a|
    x.zork }

[1].partition { |a|
    x.zork }

[1].select { |a|
    x.zork }

[1].any? { |a|
    x.zork }

[1].all? { |a|
    x.zork }

[1].find { |a|
    x.zork }

[1].sum { |a|
    x + a }

[1].each_with_object([]) { |a, m|
    m.zork }

[1].each_with_index { |a, m|
    m.zork }

[1].reverse_each { |a|
    a.zork }

1.downto(0) { |a|
    a.zork }

[1].each_index { |a|
    a.zork }

Array.new(3) { |a|
    a.zork }

Array.new(-1)

Hash.new { |h, k|
    k.zork }[1]

{}.fetch(1) { |k|
    k.zork }

{ 1 => 2 }.transform_values { |v|
    v.zork }

{ 1 => 2 }.any? { |k, v|
    v.zork }

{ 1 => 2 }.select { |k, v|
    v.zork }

{ 1 => 2, 2 => 3 }.sort_by { |k, v|
    v.zork }

{}.freeze[1] = 2

{ 1 => 2 }.dig(1, 2)

{}.merge(1)

(1..3).each { |i|
    i.zork }

(1..3).map { |i|
    i.zork }

(1..3).step(2) { |i|
    i.zork }

(1.0..2.0).each { }

S.new(1, 2, 3)

S.new(1)[5]

S.new(1).c

o.dup.freeze.instance_variable_set(:@a, 1)

A.class_variable_get(:@@x)

A.const_get(:Zork)

A.instance_method(:zork)

o.method(:zork)

o.is_a?(1)

o.instance_variable_get('a')

o.extend(1)

A < 1

Integer.new

:a.zork

rand(1..x)

sleep(-1)

format('%d', 'a')

format('%d')

Array(o)

String(o)

Regexp.new('(')

/a/.match(1)

Time.at(x)

Comparable.new

Thread.new

Fiber.new

[].each.next

Rational(1, 0)

(2**70) + x

(2**70) / 0

caller(-1)

raise 1

raise A

eval('1 +')

eval('zork')

binding.local_variable_get(:zz)

o.instance_eval {
    zork }

o.instance_exec(1) { |a|
    a.zork }

A.class_eval {
    zork }

1.send(:+, x)

1.method(:+).call(x)

o.send(:dm, 1)

o.respond_to?(1)

[1].dig(0, 1)

[1].values_at('a')

['a'].pack('N')

[1].bsearch { |a|
    'x' }

[1, 2].min_by { |a|
    a.zork }

[o].tally

[1].cycle { |a|
    a.zork }

[1].flat_map { |a|
    a.zork }

[1].take_while { |a|
    a.zork }

[1, 2].chunk_while { |a, b|
    a.zork }.to_a

[1].lazy.map { |a|
    a.zork }.first

Enumerator.new { |y|
    y.zork }.next

[3, 1].sort_by { |a|
    a.zork }

@q = x.zork

$q = x.zork
  $q

@zz += 1

@zy ||= x.zork

return x.zork

return x.zork,
    1

if x.zork
    1
  end

1 unless x.zork

{ a: x.zork,
    b: 1 }

a = o.yo { |v| v }
  a.zork

'a'.zork.
    foo

o&.zork

a, b = 1, x.zork
  b

[1].each { |v|
    break x.zork }

[1].map { |v|
    next x.zork }

x.zork rescue x.zork2

"a#{x.zork}b"

I1.new(o.arg(1).zork)

o.arg(x.zork,
    1)

o.arg(1,
    x.zork)

o.arg(o.arg(1),
    x + 1)

o.arg(o.arg(o.arg(x.zork)))

a = 1
  b = a + 2
  c = b * x
  c

a = 1.5
  a = a * 2.0 + x
  a

a = [1, 2]
  a[1] = a[0] + x
  a

i = 0
  while i < x
    i += 1
  end

F.v = 1

o.stack

x = o.stack
  x

o.yo { |a|
    o.stack }

[1].each { |a|
    1
    o.stack
  }
EOS
class W; attr_writer :v; end
F = W.new.freeze
S = Struct.new(:a, :b)
O = A.new
B1 = B.new
BLOCKS = CASES.split("\n\n").each_with_index.map { |code, i|
  eval("def case#{i}(o, b, x)\n  1\n  #{code}\n  2\nend\nproc { case#{i}(O, B1, nil) }", TOPLEVEL_BINDING, "case", 1)
}

# The number of the node that a call is. Only code of the library knows Primitive, so this has a name as if it were there
NODE_ID = Object.class_eval("proc { |location| Primitive.node_id(location) }", "#{$LOAD_PATH.last}/node_id")

def attempt(block)
  ENV["HOT_FIBER"] ? Fiber.new { block.call }.resume : block.call
  "nothing raised"
rescue Exception => e
  lines = e.message.include?("|") ? e.message.split("|") : e.backtrace_locations&.map { |l| "#{l} @#{NODE_ID.(l)}" } || e.backtrace
  lines.take_while { |l| !l.include?("attempt") }.map { |l| l.sub(/\A.*\/(?=[^\/]*:\d+:in)/, "") }.join(" < ")
end

first = BLOCKS.map { |b| attempt(b) }
different = Hash.new(0)
60.times {
  BLOCKS.each_with_index { |b, i| 25.times { now = attempt(b); different[[i, now]] += 1 if now != first[i] } }
  sleep 0.01 # for .NET to compile
}
codes = CASES.split("\n\n")
different.each { |(i, now), n| puts codes[i], "  first:     #{first[i]}", "  #{n} times: #{now}", "" }
puts "#{different.keys.map(&:first).uniq.size} of #{BLOCKS.size} differ"
