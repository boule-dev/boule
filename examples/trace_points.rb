# TracePoint tells a program what it does itself: which methods it calls, what they return, and what it raises.
class Account
  attr_reader :balance

  def initialize(balance)
    @balance = balance
  end

  def withdraw(amount)
    check(amount)
    @balance -= amount
  end

  def check(amount)
    raise ArgumentError, "only #{@balance} left" if amount > @balance
  end
end

account = Account.new(100)

# an indented list of calls, with what they return
depth = 0
calls = TracePoint.new(:call, :return) do |t|
  depth -= 1 if t.event == :return
  puts "#{"  " * depth}#{t.event} #{t.defined_class}##{t.method_id}#{" => #{t.return_value.inspect}" if t.event == :return}"
  depth += 1 if t.event == :call
end
calls.enable { account.withdraw(30) }

# every error, also one that is rescued at once
errors = []
TracePoint.new(:raise) { |t| errors << "line #{t.lineno}: #{t.raised_exception.message}" }.enable do
  account.withdraw(500) rescue nil
end
puts errors

# only one method
count = 0
TracePoint.new(:call) { count += 1 }.enable(target: Account.instance_method(:check)) do
  5.times { account.withdraw(1) }
end
puts "check ran #{count} times, balance #{account.balance}"

# the classes that a piece of code defines
TracePoint.new(:class) { |t| puts "class #{t.self}" }.enable do
  module Shop
    class Cart; end
  end
end

# which lines run, here those of one method, and what its variables are then
def discount(price)
  if price > 100
    price *= 0.9
  end
  price.round
end

TracePoint.new(:line) { |t| puts "line #{t.lineno}, price = #{t.binding.local_variable_get(:price)}" }.enable(target: method(:discount)) do
  discount(200)
  discount(50)
end

# what each run of a block returns
TracePoint.new(:b_return) { |t| puts "block => #{t.return_value}" }.enable(target: (double = proc { |x| x * 2 })) do
  [1, 2].map(&double)
end

# set_trace_func is the older way: one Proc for all events
set_trace_func(proc { |event, _, line, name, _, owner| puts "#{event} #{owner}##{name}, line #{line}" if name == :discount && event != "line" })
discount(200)
set_trace_func(nil)
