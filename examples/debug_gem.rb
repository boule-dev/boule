# The gem debug stops a program where you want, to look at its variables and go on step by step.
# Usually you start a program with `rdbg app.rb`, or write `debugger` into it and type the commands. Here they are given with `do:`,
# so that nobody has to type.
ENV["RUBY_DEBUG_NO_COLOR"] = "true"
require "debug/session"
DEBUGGER__.start(nonstop: true, no_reline: true)

def total(prices)
  sum = 0
  prices.each do |price|
    debugger(do: "info locals ;; next ;; p sum ;; continue") if price > 10
    sum += price
  end
  sum
end

puts "The total is #{total([5, 20, 7])}"
