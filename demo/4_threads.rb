# The same Ruby work in one Thread and in four. There is no GVL.
WIDTH, HEIGHT, LIMIT = 78, 24, 600_000

def row(y, limit)
  ci = y * 2.4 / HEIGHT - 1.2
  Array.new(WIDTH) do |x|
    cr = x * 3.2 / WIDTH - 2.2
    zr = zi = 0.0
    n = 0
    while n < limit && zr * zr + zi * zi < 4.0
      zr, zi = zr * zr - zi * zi + cr, 2.0 * zr * zi + ci
      n += 1
    end
    n == limit ? "#" : " .:-=+*%"[n.bit_length.clamp(0, 7)]
  end.join
end

def draw(threads, limit = LIMIT)
  start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  # every Thread draws its own rows and returns them
  parts = Array.new(threads) { |t| Thread.new { (t...HEIGHT).step(threads).map { |y| [y, row(y, limit)] } } }
  rows = parts.flat_map(&:value).sort.map(&:last)
  [rows, Process.clock_gettime(Process::CLOCK_MONOTONIC) - start]
end

2.times { draw(4, LIMIT / 10) }           # warm up
one, one_time = draw(1)
four, four_time = draw(4)
puts four
puts "same picture: #{one == four}"
puts "#{RUBY_ENGINE}: 1 thread #{one_time.round(2)} s, 4 threads #{four_time.round(2)} s, #{(one_time / four_time).round(1)}x"
