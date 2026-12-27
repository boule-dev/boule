# 100,000 Fibers, all alive at the same time.
count = (ARGV[0] || 100_000).to_i

start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
counters = Array.new(count) do |i|
  Fiber.new do
    loop { Fiber.yield i; i += 1 }
  end
end

total = 0
3.times { counters.each { total += it.resume } }
seconds = Process.clock_gettime(Process::CLOCK_MONOTONIC) - start

status = File.read("/proc/self/status")
puts "#{RUBY_ENGINE} #{RUBY_VERSION}: #{count} fibers, #{count * 3} switches, total #{total}"
puts "#{seconds.round(2)} s, #{status[/VmRSS:\s+(\d+)/, 1].to_i / 1024} MB, #{status[/Threads:\s+(\d+)/, 1]} OS threads"
