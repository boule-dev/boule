# Mark and free functions that raise: whoever has called C gets the error, and the program goes on. CRuby ends with a crash.
require ARGV[0] + "/gc_errors_test"

seen = Hash.new(0)
%i[free_fails mark_fails].each do |name|
  20_000.times do |i|
    GC.start if i % 5000 == 4999
    GcErrorsTest.send(name)
  rescue ArgumentError => e
    seen[e.message] += 1 # it can come from any object made before
  end
end
puts seen.keys.sort.join(", ")

# The errors need slots, too. That must not take away those of the dead while the mark functions of all others run
kept = []
20.times do |round|
  3000.times do |i|
    x = GcErrorsTest.mark_fails
    kept << x if i % 3 == 0
  rescue ArgumentError
  end
  kept.shift(1000 * (round % 3))
  3.times do
    begin
      GC.start
    rescue ArgumentError
    end
    300.times { GcErrorsTest.free_fails rescue ArgumentError === $! || raise }
  end
end
puts "fine"

# GC.start frees the structs of dead objects before it returns
begin
  GC.start
rescue ArgumentError
end
def fails = 10.times { GcErrorsTest.free_fails }
puts((1..3).count do
  fails
  GC.start
rescue ArgumentError => e
  e.message == "in free"
end)
