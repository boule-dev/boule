# Fractions, complex numbers, commands, patterns and causes of errors: boule run examples/literals.rb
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

# an error raised while handling another one knows its cause
begin
  begin
    Integer("12x")
  rescue ArgumentError
    raise "bad quantity"
  end
rescue => e
  puts "#{e.message}, because of #{e.cause.message}"
end
p $!                           # nil again: it has been handled

alias $prices $list            # two names for one global variable
$list = [1, 2]
p $prices
