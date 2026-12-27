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

if File.exist?("/proc/self/status")
  status = File.read("/proc/self/status")
  memory, threads = status[/VmRSS:\s+(\d+)/, 1], status[/Threads:\s+(\d+)/, 1]
else # macOS
  memory, threads = `ps -o rss= -p #{Process.pid}`, `ps -M -p #{Process.pid}`.lines.size - 1
end
puts "#{RUBY_ENGINE} #{RUBY_VERSION}: #{count} fibers, #{count * 3} switches, total #{total}"
puts "#{seconds.round(2)} s, #{memory.to_i / 1024} MB, #{threads} OS threads"
