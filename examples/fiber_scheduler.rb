# A Fiber scheduler: methods that wait, such as sleep, gets and Queue#pop, let other Fibers go on meanwhile, on one thread.
# Usually a gem brings one. This one can do what the program below needs.
class Scheduler
  def initialize = (@ready, @sleeping, @reading, @blocked, @lock, @wake = [], {}, {}, 0, Mutex.new, IO.pipe)

  # Fiber.schedule
  def fiber(&block) = Fiber.new(blocking: false, &block).tap(&:resume)

  # Ruby calls these where a Fiber has to wait. Each lets the others go on until it is time.
  def kernel_sleep(seconds) = block(:sleep, seconds)

  def io_wait(io, _events, _timeout)
    @reading[io] = Fiber.current
    Fiber.yield
  end

  def block(_blocker, seconds = nil)
    if seconds
      @sleeping[Fiber.current] = now + seconds
    else
      @blocked += 1
    end
    Fiber.yield
  end

  # What a Fiber has waited for is there. Another thread may say so.
  def unblock(_blocker, fiber)
    @lock.synchronize { @ready << fiber }
    @wake[1].write "."
  end

  def fiber_interrupt(fiber, error) = fiber.raise(error)

  # The end of the thread: goes on until no Fiber waits any more
  def scheduler_close
    until @sleeping.empty? && @reading.empty? && @blocked == 0
      seconds = @sleeping.values.min&.then { |time| [time - now, 0].max }
      readable, = IO.select([@wake[0], *@reading.keys], nil, nil, seconds)
      readable&.each { |io| io == @wake[0] ? unblocked : @reading.delete(io).resume(IO::READABLE) }
      due, @sleeping = @sleeping.partition { |_, time| time <= now }.map(&:to_h)
      due.each_key { |fiber| fiber.resume(true) }
    end
  end

  private

  def now = Process.clock_gettime(Process::CLOCK_MONOTONIC)

  def unblocked
    @wake[0].read_nonblock(100)
    fibers = @lock.synchronize { @ready.shift(@ready.size) }
    @blocked -= fibers.size
    fibers.each { |fiber| fiber.resume(true) }
  end
end

started = Time.now
Thread.new do
  Fiber.set_scheduler(Scheduler.new)

  # Three that sleep take as long as one
  3.times do |i|
    Fiber.schedule do
      sleep 1 - i * 0.2
      puts "slept #{i}"
    end
  end

  # One reads what another writes
  reader, writer = IO.pipe
  Fiber.schedule do
    while (line = reader.gets)
      puts "read: #{line}"
    end
  end
  Fiber.schedule do
    ["first", "second"].each do |word|
      sleep 0.03
      writer.puts word
    end
    writer.close
  end

  # A queue, which another thread fills
  orders = Queue.new
  Fiber.schedule { puts "order: #{orders.pop}" }
  Thread.new do
    sleep 1.3
    orders << "tea"
  end

  puts "nobody had to wait yet"
end.join
puts Time.now - started < 2.5 ? "all in the time of the longest" : "one after the other"
