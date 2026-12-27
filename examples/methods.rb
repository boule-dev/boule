# Methods as objects: calling, combining and asking them about themselves.
class Order
  def initialize(total) = @total = total

  def with_tax(rate = 0.05, round: 2) = (@total * (1 + rate)).round(round)
end

order = Order.new(100)
with_tax = order.method(:with_tax)
puts with_tax.call(0.1)
p with_tax.parameters
puts "defined at line #{with_tax.source_location.last}"

# as a block, and put together with others
double = 2.method(:*)
puts [1, 2, 3].map(&double).inspect
label = double >> :to_s.to_proc >> ->(text) { "#{text} EUR" }
puts label.call(21)

# a method without its object can be bound to another one
unbound = Order.instance_method(:with_tax)
puts unbound.bind_call(Order.new(50), round: 1)

# this also works where an object hides a method, as gems do that load classes
class Impostor
  def self.name = "something else"
end
puts Module.instance_method(:name).bind_call(Impostor)

# passes arguments to a block according to its parameters
def inject(services, &block) = block.call(*block.parameters.map { |_, name| services.fetch(name) })
puts inject({ clock: "12:00", user: "Ada" }) { |user, clock| "#{user} at #{clock}" }

add = ->(a, b, c) { a + b + c }
puts add.curry[1][2][3]
