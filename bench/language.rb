def bm(name, n = 60)
  best = 1e9
  t00 = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  n.times { t = Process.clock_gettime(Process::CLOCK_MONOTONIC); yield; d = Process.clock_gettime(Process::CLOCK_MONOTONIC) - t; best = d if d < best; break if t - t00 > 1.5 }
  puts "#{name} #{(best * 1000).round(2)}"
end
def fib(n) = n < 2 ? n : fib(n - 1) + fib(n - 2)
class Vec; attr_reader :x, :y; def initialize(x, y); @x = x; @y = y; end; def add(o) = Vec.new(@x + o.x, @y + o.y); end
class Body
  attr_accessor :x, :y, :z, :vx, :vy, :vz, :m
  def initialize(x, y, z, vx, vy, vz, m); @x = x; @y = y; @z = z; @vx = vx; @vy = vy; @vz = vz; @m = m; end
end
def nbody(n)
  bs = [Body.new(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 39.47), Body.new(4.84, -1.16, -0.10, 0.6, 2.8, -0.02, 0.037), Body.new(8.34, 4.12, -0.4, -1.01, 1.8, 0.008, 0.011), Body.new(12.89, -15.11, -0.22, 1.08, 0.86, -0.01, 0.0017), Body.new(15.37, -25.9, 0.179, 0.979, 0.594, -0.034, 0.002)]
  n.times do
    i = 0
    while i < 5
      b = bs[i]; j = i + 1
      while j < 5
        c = bs[j]; dx = b.x - c.x; dy = b.y - c.y; dz = b.z - c.z
        d = dx * dx + dy * dy + dz * dz; mag = 0.01 / (d * Math.sqrt(d)); bm = b.m * mag; cm = c.m * mag
        b.vx -= dx * cm; b.vy -= dy * cm; b.vz -= dz * cm; c.vx += dx * bm; c.vy += dy * bm; c.vz += dz * bm
        j += 1
      end
      i += 1
    end
    bs.each { |q| q.x += 0.01 * q.vx; q.y += 0.01 * q.vy; q.z += 0.01 * q.vz }
  end
  bs[0].x
end
def mandel(w)
  c = 0
  w.times { |py| w.times { |px| x0 = px * 3.0 / w - 2.0; y0 = py * 2.0 / w - 1.0; x = y = 0.0; i = 0
    while i < 50 && x * x + y * y < 4.0; x, y = x * x - y * y + x0, 2.0 * x * y + y0; i += 1; end
    c += i } }
  c
end
def tree(d) = d == 0 ? [nil, nil] : [tree(d - 1), tree(d - 1)]
def chk(t) = t[0] ? 1 + chk(t[0]) + chk(t[1]) : 1
def sieve(n); a = Array.new(n + 1, true); i = 2; while i * i <= n; if a[i]; j = i * i; while j <= n; a[j] = false; j += i; end; end; i += 1; end; a.count(true); end
class Sh; def area = 0; end; class Sq < Sh; def initialize(a) = @a = a; def area = @a * @a; end; class Rc < Sh; def initialize(a, b); @a = a; @b = b; end; def area = @a * @b; end; class Ci < Sh; def initialize(r) = @r = r; def area = 3 * @r * @r; end
SH = Array.new(3000) { |i| i % 3 == 0 ? Sq.new(i) : i % 3 == 1 ? Rc.new(i, 2) : Ci.new(i) }
bm("fib30") { fib(30) }
bm("while_10M") { i = 0; s = 0; while i < 10_000_000; s += i & 3; i += 1; end; s }
bm("times_block_3M") { s = 0; 3_000_000.times { |i| s += i }; s }
bm("nbody_20k") { nbody(20_000) }
bm("mandelbrot_200") { mandel(200) }
bm("binary_trees_16") { chk(tree(16)) }
bm("sieve_1M") { sieve(1_000_000) }
bm("alloc_vec_1M") { v = Vec.new(0, 0); o = Vec.new(1, 2); i = 0; while i < 1_000_000; v = v.add(o); i += 1; end; v.x }
bm("poly_dispatch") { t = 0; 100.times { SH.each { |s| t += s.area } }; t }
bm("map_select_sum") { (1..300_000).map { |x| x * 2 }.select { |x| x % 3 == 0 }.sum }
bm("hash_int_300k") { h = {}; 300_000.times { |i| h[i] = i }; s = 0; 300_000.times { |i| s += h[i] }; s }
bm("hash_str_100k") { h = Hash.new(0); 100_000.times { |i| h["k#{i % 1000}"] += 1 }; h.size }
bm("str_append_500k") { s = +""; 500_000.times { |i| s << "ab" }; s.length }
bm("str_interp_300k") { x = nil; 300_000.times { |i| x = "a#{i}b" }; x }
bm("bignum_fact_1000") { r = 1; (1..1000).each { |i| r *= i }; r.to_s.size }
bm("break_100k") { 100_000.times { |i| [1, 2, 3].each { |x| break x if x == 2 } } }
bm("raise_rescue_10k") { 10_000.times { begin; raise "x"; rescue; end } }
bm("fiber_switch_100k") { f = Fiber.new { loop { Fiber.yield 1 } }; 100_000.times { f.resume } }
bm("enum_next_100k") { e = (1..100_000).each; s = 0; 100_000.times { s += e.next }; s }
bm("fib25_in_fiber") { Fiber.new { fib(25) }.resume }
