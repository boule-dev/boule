# Fibers: methods that stop in the middle and go on later.

# With resume and yield, control goes back to the one that resumed the Fiber.
fibonacci = Fiber.new do
  a, b = 0, 1
  loop { Fiber.yield a; a, b = b, a + b }
end
puts 10.times.map { fibonacci.resume }.join(" ")

# With transfer, any Fiber can go on with any other. Here three tasks take turns, and a scheduler decides who is next.
class Tasks
  def initialize = (@ready, @main = [], Fiber.current)

  def add(name)
    @ready << Fiber.new do
      yield name
      puts "#{name} is done"
      switch
    end
  end

  # called by a task that lets the others work
  def pause
    @ready << Fiber.current
    switch
  end

  def run = switch

  private

  def switch = (@ready.shift || @main).transfer
end

tasks = Tasks.new
{ "red" => 1, "green" => 3, "blue" => 2 }.each do |color, steps|
  tasks.add(color) do |name|
    steps.times do |i|
      puts "#{name}: step #{i + 1}"
      tasks.pause
    end
  end
end
tasks.run

# Where a Fiber waits
def wait = Fiber.yield
waiting = Fiber.new { wait }
waiting.resume
puts waiting.backtrace_locations.map(&:label)

# An error can be raised in a Fiber that waits
patient = Fiber.new do
  Fiber.yield
rescue => e
  "rescued: #{e.message}"
end
patient.resume
puts patient.raise("enough")
