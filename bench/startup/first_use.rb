$t = Process.clock_gettime(Process::CLOCK_MONOTONIC); $o = []
def m(n); x = Process.clock_gettime(Process::CLOCK_MONOTONIC); $o << [n, ((x - $t) * 1000).round(2)]; $t = Process.clock_gettime(Process::CLOCK_MONOTONIC); end
m "warm"; m "warm2"
puts 1; m "puts"
[1, 2].map { |x| x + 1 }; m "map"
[1, 2].select(&:odd?).sum; m "select/sym to_proc"
[1, 2].inspect; m "inspect"
[3, 1].sort_by { |x| -x }; m "sort_by"
h = Hash.new { |hh, k| hh[k] = [] }; h["a"] << 1; m "hash default"
h.inspect; m "hash inspect"
"%05.2f" % 3.1; m "format"
"x".center(5, "*"); m "center"
"a1b22".scan(/\d+/); m "regex 1st"
"a1b22".scan(/[a-z]+/); m "regex 2nd"
begin; raise ArgumentError, "x"; rescue => e; end; m "raise 1st"
begin; raise ArgumentError, "x"; rescue => e; end; m "raise 2nd"
"a b".split(" "); m "split"; "abc".upcase; m "upcase"; Struct.new(:a).new(1); m "struct"; f = Fiber.new { Fiber.yield 1 }; f.resume; m "fiber"
puts $o.map { |a, b| "#{a}=#{b}" }.join("  ")
