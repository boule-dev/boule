# Fractions, complex numbers, commands and patterns: boule run examples/literals.rb
price = 19.99r                 # exact, unlike the Float 19.99
puts price, price * 3, 0.1r + 0.2r == 0.3r
puts Rational("2/6") + 1, (7/2r).round

z = 3 + 4i
puts z * z, z.abs, z.conjugate

puts `echo hello from a shell`
puts $?.success?

# "in" takes data apart
order = { id: 7, items: [{ name: "tea", count: 2 }, { name: "cup", count: 1 }] }
case order
in { id:, items: [*, { name:, count: 2.. }, *] }
  puts "order #{id} has several of #{name}"
end

begin
  order => { customer: }
rescue NoMatchingPatternKeyError => e
  puts "no #{e.key} in the order"
end

# a target of an assignment can be anything that can be assigned to
totals = Hash.new(0)
order => { items: }
for item in items
  totals[item[:name]], last = item[:count], item[:name]
end
p totals, last
