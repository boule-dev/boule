require_relative "cart"

cart = Cart.new
sum = 0
[["tea", 10], ["cup", 25]].each do |name, price|
  t = cart.add(name, price)
  sum += t
end
puts sum

numbers = Fiber.new do
  3.times do |i|
    square = i * i
    Fiber.yield square
  end
end
puts numbers.resume + numbers.resume

begin
  cart.fail_with("handled")
rescue ArgumentError => e
  puts e.message
end
cart.fail_with("unhandled")
