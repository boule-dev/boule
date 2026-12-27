# Enumerator::Lazy: each element goes through all the steps before the next one is made, so the source may be endless.
#
#   boule run examples/lazy.rb

squares = (1..).lazy.map { |n| n * n }
puts "even squares: #{squares.select(&:even?).first(5).join(" ")}"

# nothing runs before a result is asked for, and then no more than it takes
seen = []
big = (1..1_000_000).lazy.map { |n| seen << n; n * 3 }.reject(&:odd?).take(2)
puts "before: #{seen.inspect}"
puts "result: #{big.to_a.inspect}, looked at #{seen.inspect}"

# a log that never ends
log = Enumerator.new do |out|
  (1..).each { |n| out << (n % 4 == 0 ? "ERROR disk #{n / 4 % 3} full" : "INFO request #{n}") }
end
log.lazy.grep(/ERROR disk (\d)/) { $~[1].to_i }.uniq.with_index(1).first(3).each { |disk, i| puts "#{i}. disk #{disk}" }

pages = ->(n) { ["page #{n}, line 1", "page #{n}, line 2"] }
puts (1..).lazy.flat_map(&pages).drop(1).zip("a"..).map { |line, letter| "#{letter}) #{line}" }.first(3)

# filter_map, compact, take_while and each_slice are lazy too
p (1..).lazy.filter_map { |n| n * 10 if n % 3 == 0 }.take_while { |n| n < 200 }.each_slice(2).to_a

# a step of your own: Enumerator::Lazy.new gives every element to the block, which passes on what it likes
module Enumerable
  def repeat_each(n) = Enumerator::Lazy.new(self) { |out, x| n.times { out << x } }
end
p (1..).repeat_each(2).map(&:to_s).first(5)

# eager ends the laziness, but reads nothing yet
p (1..4).lazy.map { |n| n + 1 }.eager.map { |n| n * 2 }
