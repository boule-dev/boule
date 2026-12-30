# Usage: ruby ractor_test.rb DIRECTORY, with ractor_test.so and openssl_test.so in it. Prints the same for CRuby and Boule.
Warning[:experimental] = false
$:.unshift ARGV[0]
require "openssl_test"
require "ractor_test"

A, B = OpensslTest, RactorTest

# each extension has its own
p A.keep(8), B.keep(16)
p A.keep(24), B.keep(32)
p A.keep_value("a"), B.keep_value("b")
p A.keep_value("c"), B.keep_value("d")
# and in each Ractor another one
p Ractor.new { [A.keep(40), B.keep(48), A.keep_value(1), B.keep_value(2)] }.value
p Thread.new { [A.keep(56), B.keep(64)] }.value
p A.keep(0), B.keep(0)

# objects with a struct
def t(*name)
  v = yield
  puts "#{name.inspect} #{v.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.gsub(/0x\h+/, "0x")}"
end
PORT = Ractor::Port.new
KINDS = %i[Plain Shared Alone Both Silent Placed].map { |x| B.const_get(x) }
KEPT = [] # Silent does not mark its value
def box(k, v, variable = nil) = k.new.tap { |b| b.v = v; KEPT << v; b.instance_variable_set(:@a, variable) if variable }
def state(b) = [b.frozen?, b.v.frozen?, Ractor.shareable?(b), B.is_shareable(b)]
VALUES = { nil: -> { nil }, integer: -> { 5 }, big: -> { 2**70 }, float: -> { 1e300 }, text: -> { +"abc" }, frozen: -> { "abc".freeze }, list: -> { [[+"x"], { a: +"b" }] }, class: -> { String } }
KINDS.each do |k|
  n = k.name[/\w+\z/]
  VALUES.each do |name, v|
    next if k == B::Silent && name == :float # KEPT has the number, not the object that Boule makes of it for C
    t(n, name, :new) { state(box(k, v.())) }
    t(n, name, :frozen) { state(box(k, v.()).freeze) }
    t(n, name, :make) { b = box(k, v.()); [Ractor.make_shareable(b).equal?(b), state(b), (b.v = 1 rescue $!.class)] }
    t(n, name, :failed) { b = box(k, v.()); (B.make(b) rescue 0); state(b) }
    t(n, name, :make_in_c) { b = box(k, v.()); [B.make(b).equal?(b), state(b), B.flag(b)] }
    t(n, name, :flag) { [B.flag(b = box(k, v.())), B.flag_after(b)] }
    t(n, name, :copy) { b = box(k, v.()); c = Ractor.make_shareable(b, copy: true); [c.equal?(b), state(b), state(c), c.v == b.v] }
    t(n, name, :copy_in_c) { b = box(k, v.()); c = B.make_copy(b); [c.equal?(b), state(b), state(c)] }
    t(n, name, :inside) { a = Ractor.make_shareable([box(k, v.())]); state(a[0]) }
    t(n, name, :send) { b = box(k, v.()); PORT.send(b); x = PORT.receive; [x.v.to_s, x.frozen?, x.equal?(b)] }
    t(n, name, :move) { b = box(k, v.()); PORT.send(b, move: true); 0 }
  end
  # initialize_copy can give the copy something else, and that is what counts
  5.times do |how|
    next if k == B::Silent && how != 2
    [[+"m"], [].freeze].each do |v|
      t(n, :how, how, v) { b = box(k, v); b.how = how; PORT.send(b); x = PORT.receive; [x.v.class, x.v.equal?(b), x.v.equal?(v)] }
      t(n, :how_shared, how, v) { b = box(k, v); b.how = how; x = Ractor.make_shareable(b, copy: true); [x.v.class, state(x), state(b)] }
    end
  end
  t(n, :variable) { b = box(k, 1, +"abc"); Ractor.make_shareable(b); [state(b), b.instance_variable_get(:@a).frozen?] }
  t(n, :shared_variable) { state(Ractor.make_shareable(box(k, 1, :abc))) }
  [nil, :abc, +"abc"].each do |x|
    var = -> { box(k, 1).tap { |b| b.instance_variable_set(:@a, x) } }
    t(n, :copied_variable, x) { PORT.send(var.()); PORT.receive.instance_variables }
    t(n, :copied_variable_shared, x) { state(Ractor.make_shareable(var.(), copy: true)) }
    t(n, :removed_variable, x) { b = var.(); b.remove_instance_variable(:@a); PORT.send(b); PORT.receive.v }
  end
  t(n, :other_ractor) { b = box(k, "abc".freeze); r = Ractor.new { x = Ractor.receive; [x.v, x.frozen?] }; r.send(b); r.value }
  t(n, :unshareable) { Ractor.make_shareable(box(k, Thread.current)); 0 }
  t(n, :nested) { b = box(k, box(B::Shared, +"in")); Ractor.make_shareable(b); [state(b), state(b.v)] }
  t(n, :circle) { b = box(k, nil); b.v = [b]; Ractor.make_shareable(b); state(b) }
  t(n, :no_freeze) { b = box(k, 1); def b.freeze = self; Ractor.make_shareable(b); 0 }
end
# make_shareable of CRuby takes the function that frees such a struct for a type and crashes
t(:untyped) { [state(box(B::Untyped, 1)), state(box(B::Untyped, 1).freeze)] }
t(:untyped, :send) { PORT.send(box(B::Untyped, 1)); PORT.receive.v }
t(:untyped, :send) { PORT.send(box(B::Untyped, +"a")); 0 }
t(:untyped, :move) { PORT.send(box(B::Untyped, 1), move: true); 0 }
t(:method, :variable) { m = 1.method(:to_s); m.instance_variable_set(:@a, 1); Ractor.make_shareable(m); 0 }
# without initialize_copy, a copy has nothing of the struct, and CRuby sends it if there is no variable
t(:lossy) { c = Class.new(B::Shared) { def initialize_copy(o) = self }; b = box(c, 5); PORT.send(b); PORT.receive.v }
t(:lossy, :variable) { c = Class.new(B::Shared) { def initialize_copy(o) = self }; b = box(c, 5, 1); PORT.send(b); PORT.receive.v }
t(:others) { [[], "a", "a".freeze, [1].freeze, 1, nil, :a, 2**70, String].map { |x| B.is_shareable(x) } }
t(:method) { Ractor.make_shareable("a".dup.method(:to_s)); 0 }
t(:method) { Ractor.shareable?(Ractor.make_shareable(1.method(:to_s))) }
t(:method) { m = 1.method(:to_s); m.instance_variable_set(:@a, +"b"); Ractor.make_shareable(m); 0 }
t(:kept) { b = Ractor.make_shareable(box(B::Shared, [+"abc"])); GC.start; b.v }
t(:threads) do
  4.times.map { |i| Thread.new { 300.times.map { |j| b = box(B::Shared, ["#{i} #{j}"]); Ractor.make_shareable(b); b.v == ["#{i} #{j}"] && b.v[0].frozen? }.all? } }.map(&:value)
end
