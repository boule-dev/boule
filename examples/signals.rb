# Signals: a program that stops cleanly when it is told to, as servers and workers do.
# Try it: run it with the argument `wait` and press Ctrl-C.

jobs = Queue.new
running = true

# the old handler comes back, to restore it later
before = trap("TERM") do |number|
  puts "SIG#{Signal.signame(number)}: finishing"
  running = false
end
puts "before: #{before}"

# other programs send this one to say something, such as "read your settings again"
trap("USR1") { jobs << "settings" }

worker = Thread.new do
  while (job = jobs.pop)
    puts "worker: #{job}"
  end
end

Process.kill("USR1", Process.pid)
sleep 0.01 until jobs.empty? && worker.stop?
Process.kill("TERM", Process.pid)
sleep 0.01 while running
jobs << nil
worker.join

# without a handler a signal is an error, so that `ensure` still runs
trap("TERM", before)
begin
  Process.kill("TERM", Process.pid)
rescue SignalException => e
  puts "rescued #{e.message} (#{e.signo})"
end

# Ctrl-C
begin
  puts "press Ctrl-C" if ARGV == ["wait"]
  ARGV == ["wait"] ? sleep : Process.kill("INT", Process.pid)
rescue Interrupt
  puts "interrupted"
ensure
  puts "cleaned up"
end

trap("HUP", "IGNORE")
Process.kill("HUP", Process.pid)
puts "still here"

trap("EXIT") { puts "the end" }
