# Text after __END__ belongs to the program: DATA reads it.
#
#   boule run examples/data.rb

prices = {}
notes = []
DATA.each_line(chomp: true) do |line|
  # a flip-flop: true from the line that matches the first condition to the one that matches the second
  if (line == "[notes]")..(line == "[end]")
    notes << line unless line.start_with?("[")
  elsif line =~ /\A(?<name>\p{L}+)\s*=\s*(?<price>\d+)\z/
    prices[$~[:name]] = $~[:price].to_i
  end
end

prices.each { |name, price| puts "#{name.ljust(8)}#{price.to_s.rjust(4)}" }
puts "total   #{prices.values.sum.to_s.rjust(4)}"
puts notes.map { |note| "- #{note}" }

__END__
apple = 12
pear = 30

[notes]
Pears are in season.
[end]
plum = 7
