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
