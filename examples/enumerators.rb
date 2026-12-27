# Enumerators: sequences that are put together, combined, made from the previous element, and read one element at a time.
#
#   boule run examples/enumerators.rb

# + and chain put enumerables one after the other without copying them
week = %w[Mon Tue Wed Thu Fri].each + %w[Sat Sun]
puts "#{week.size} days: #{week.to_a.join(" ")}"
week.each.with_index(1) { |day, i| print "#{i}=#{day} " }
puts
p (1..3).chain([10], 20..).first(6)

# product gives all combinations, like loops inside each other, and one part may be endless
Enumerator.product(%w[A B], 1..2) { |row, seat| print row, seat, " " }
puts
p Enumerator.product(1.., %i[top bottom]).first(3)

# produce makes each element from the one before; StopIteration ends the sequence
puts "powers: #{Enumerator.produce(1) { |n| n * 2 }.take(8).join(" ")}"
collatz = Enumerator.produce(6) { |n| n == 1 ? raise(StopIteration) : n.even? ? n / 2 : 3 * n + 1 }
puts "collatz: #{collatz.to_a.join(" ")}"

# next and peek read one element at a time, here to merge two sorted lists
def merge(a, b)
  Enumerator.new do |out|
    a, b = a.each, b.each
    loop { out << (a.peek <= b.peek ? a : b).next }
    [a, b].each { |rest| loop { out << rest.next } }
  end
end
p merge([1, 4, 9], [2, 3, 5, 8]).to_a

# feed answers the yield that waits inside the enumerator
sum = Enumerator.new { |out| total = 0; loop { total += out.yield(total) } }
sum.next
puts [5, 10, 20].map { |n| sum.feed(n); sum.next }.join(" ")
