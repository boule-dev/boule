# Threads that work together: Queue, Mutex, ConditionVariable and Monitor. They really run at the same time.
require "monitor"

# a pool of workers that take jobs from a queue until it is closed
jobs = Queue.new
results = Queue.new
workers = 4.times.map do |i|
  Thread.new do
    Thread.current.name = "worker #{i}"
    while n = jobs.pop
      results << [n, (1..n).reduce(:*)]
    end
  end
end
(1..10).each { |n| jobs << n }
jobs.close
workers.each(&:join)
results.size.times.map { results.pop }.sort.each { |n, factorial| puts "#{n}! = #{factorial}" }

# a queue with room for two items makes a fast producer wait
orders = SizedQueue.new(2)
producer = Thread.new do
  %w[tea coffee juice water].each { |drink| orders << drink }
  orders.close
end
while drink = orders.pop
  puts "serving #{drink}"
end
producer.join

# += is not one step, so threads that share a counter need a Mutex
mutex = Mutex.new
visits = 0
8.times.map { Thread.new { 1000.times { mutex.synchronize { visits += 1 } } } }.each(&:join)
puts "#{visits} visits"

# a Monitor can be locked again by its owner, so that one synchronized method can call another
class Account
  include MonitorMixin
  attr_reader :balance

  def initialize
    super
    @balance = 0
    @paid_in = new_cond
  end

  def deposit(amount)
    synchronize do
      @balance += amount
      @paid_in.broadcast
    end
  end

  def withdraw(amount)
    synchronize do
      @paid_in.wait_until { @balance >= amount }
      deposit(-amount)
    end
  end
end

account = Account.new
shopping = Thread.new { account.withdraw(50); "paid" }
5.times { account.deposit(20) }
puts "#{shopping.value}, #{account.balance} left"

# values that belong to a thread, and values that new threads and Fibers inherit
Thread.current[:user] = "Ann"
Fiber[:request] = 42
p Thread.new { [Thread.current[:user], Fiber[:request]] }.value

# an error waits for whoever joins the thread
failing = Thread.new do
  Thread.current.report_on_exception = false
  raise ArgumentError, "no such file"
end
begin
  failing.join
rescue ArgumentError => e
  puts "the thread failed: #{e.message}"
end

# end a thread from outside; its ensure blocks run
started = Queue.new
endless = Thread.new do
  started << true
  loop {}
ensure
  puts "cleaning up"
end
started.pop
endless.kill.join
p endless.alive?
