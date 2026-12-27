# Set and Data, which need no `require`.

# a small value class: compared by value, never changed
Point = Data.define(:x, :y) do
  def +(other) = with(x: x + other.x, y: y + other.y)
end

a = Point.new(1, 2)
b = Point.new(x: 1, y: 2)
p a, a == b, a + b
begin
  Point.new(1)
rescue ArgumentError => e
  puts e.message
end
case a
in { x: 1, y: } then puts "x is 1, y is #{y}"
end

# points are good elements of a Set
seen = Set[a, b, Point.new(3, 4)]
p seen.size, seen.include?(Point.new(3, 4))

even = (1..10).select(&:even?).to_set
small = Set.new(1..5)
p even & small, even | small, small - even, even ^ small
p Set[2, 4] <= even, even.disjoint?(Set[1, 3])
p small.divide { |m, n| (m - n).abs == 2 }
