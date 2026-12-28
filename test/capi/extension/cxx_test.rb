# Uses cxx_test.cc. The output has to be the same in CRuby and Boule: see run.py
require "#{ARGV[0]}/cxx_test.so"
def t(n) = (puts "#{n}: #{yield.inspect}")
def e(n)
  r = yield; puts "#{n}: #{r.inspect}"
rescue => x
  puts "#{n}: #{x.class} #{x.message}"
end
t(:global) { Cx.global }
t(:inside) { [Cx.inside(1), Cx.inside(9)] }
e(:convert) { Cx.convert(3) { _1 * 2 } }
e(:convert_raise) { Cx.convert(3) { raise KeyError, "from Ruby" } }
t(:convert_throw) { catch(:x) { Cx.convert(3) { throw :x, 5 } } }
t(:convert_break) { Cx.convert(3) { break 6 } }
t(:alive) { Cx.alive }
e(:to_ruby) { Cx.to_ruby("abc") }
e(:to_ruby) { Cx.to_ruby("12") }
t(:nested) { Cx.nested(50) }
t(:nogvl) { Cx.nogvl }
t(:regex) { Cx.regex("me@example") }
b = Cx::Box.new; t(:box) { b.add("x" * 100); b.add("y") }
t(:alive) { Cx.alive }
e(:skipped) { Cx.skipped(1) { raise "through" } }
t(:alive_after_longjmp) { Cx.alive }
t(:nest) { Cx.convert(1) { |x| begin; Cx.convert(2) { raise "in" }; rescue => q; q.message; end } }
r = 4.times.map { |i| Thread.new { 2000.times.count { Cx.convert(i) { raise "t" } rescue true } } }.map(&:value)
t(:threads) { r }
f = Fiber.new { Cx.inside(1); Fiber.yield 1; Cx.convert(2) { _1 } }; t(:fiber) { [f.resume, f.resume] }
