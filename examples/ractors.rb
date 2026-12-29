# Ractors: blocks that run at the same time and share nothing that can change. What one sends to another is copied, moved, or cannot change.
# In CRuby this is the way to use several cores. In Boule Threads do that, too, and Ractors keep them from getting into each other's way.
Warning[:experimental] = false # Ruby itself still calls them that

# The arguments of new are the block's parameters. It cannot see the variables around it, and value waits for what it returns.
def prime?(n) = n > 1 && (2..Integer.sqrt(n)).none? { |d| n % d == 0 }

counts = (0...4).map do |i|
  Ractor.new(i * 5000...(i + 1) * 5000) { |numbers| numbers.count { |n| prime?(n) } }
end
puts "#{counts.sum(&:value)} primes below 20000"

# A Ractor receives what others send to it. Whoever wants an answer sends a port along, and only its own Ractor can read that.
bank = Ractor.new do
  balance = 0
  while (amount, reply = Ractor.receive)
    balance += amount
    reply << balance
  end
  "closed with #{balance}"
end
answer = Ractor::Port.new
[100, -30, 5].each do |amount|
  bank << [amount, answer]
  puts "#{amount} => #{answer.receive}"
end
bank << nil
puts bank.value

# select waits for the first of several
runners = { "hare" => 0.2, "tortoise" => 0 }.map { |name, nap| Ractor.new(name, nap) { |who, time| sleep time; who } }
winner, name = Ractor.select(*runners)
puts "#{name} was first"
(runners - [winner]).each(&:join)

# A message is a copy, so the sender can go on with its own
list = ["tea"]
answer << list
list << "coffee"
p answer.receive, list

# or it moves, without a copy, and the sender cannot use it any more
text = "a long text " * 1000
answer.send(text, move: true)
puts "#{answer.receive.size} characters"
begin
  text.size
rescue Ractor::MovedError => e
  puts e.message
end

# What never changes is not copied. make_shareable freezes an object with all that is in it.
prices = Ractor.make_shareable({ "tea" => 3, "coffee" => 4 })
answer << prices
puts answer.receive.equal?(prices)

# A block can be shared if the variables that it uses never change
discount = 1
cheaper = Ractor.shareable_proc { |price| price - discount }
p Ractor.new(prices, cheaper) { |all, rule| all.transform_values(&rule) }.value

# An error comes out at whoever asks for the value
begin
  Ractor.new { Thread.current.report_on_exception = false; Integer("ten") }.value
rescue Ractor::RemoteError => e
  puts "#{e.cause.class}: #{e.cause.message}"
end
