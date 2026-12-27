# Exact decimal numbers, such as amounts of money.
require "bigdecimal"
require "bigdecimal/util"

puts 0.1 + 0.2 == 0.3
puts BigDecimal("0.1") + BigDecimal("0.2") == BigDecimal("0.3")

prices = %w[19.99 5.01 119.99].map(&:to_d)
subtotal = prices.sum
tax = (subtotal * "0.05".to_d).round(2)
total = subtotal + tax
puts "subtotal #{subtotal.to_s("F")}, tax #{tax.to_s("F")}, total #{total.to_s("F")}"
puts "%.2f" % total

# split into three parts, and nothing gets lost
share = (total / 3).floor(2)
shares = [share, share, total - share * 2]
puts shares.map { |x| x.to_s("F") }.join(" + "), shares.sum == total

# the ways to round
x = BigDecimal("2.5")
p x.round, x.round(half: :even), x.round(0, :floor).to_i, BigDecimal("-2.5").ceil

# as many digits as wanted
puts (BigDecimal(1) / 3).inspect
puts BigDecimal(1).div(7, 40).to_s("5F")
puts BigDecimal(2).sqrt(50).round(50).to_s("10F")

require "bigdecimal/math"
puts BigMath.PI(60).round(60).to_s("10F")
