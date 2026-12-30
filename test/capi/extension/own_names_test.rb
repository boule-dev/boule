# Uses own_names_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/own_names_test"

puts OwnNames.all

# Ruby itself goes on with its own
p 2**70 + 1
p [1, 2, 3].rotate
p "abc"[/b/]
p "abc".match(/(b)(c)/).to_a
puts %w[d e f]

# Another extension has those of Ruby, whichever comes first, and errors find their way through both
require "#{ARGV[0]}/methods_test"
require "#{ARGV[0]}/fibers_test"
p MethodsTest.rb_big_plus(2**64, 1)
puts OwnNames.all
def attempt
  p yield
rescue => e
  p e
end
attempt { OwnNames.call(-> { FibersTest.call(->(x) { raise ArgumentError, "both #{x}" }, 1) }) }
attempt { FibersTest.call(->(x) { OwnNames.call(-> { Integer(x) }) }, "no number") }
attempt { OwnNames.call(-> { FibersTest.call(->(x) { raise "inside" rescue x }, 2) + 1 }) }
