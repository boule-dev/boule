def bm(name); best = 1e9; t00 = Process.clock_gettime(Process::CLOCK_MONOTONIC); 40.times { t = Process.clock_gettime(Process::CLOCK_MONOTONIC); $r = yield; d = Process.clock_gettime(Process::CLOCK_MONOTONIC) - t; best = d if d < best; break if t - t00 > 0.6 }; puts "#{name} #{(best * 1000).round(3)}"; end
bm("redos") { ("a" * 24 + "b") =~ /^(a|a)+$/ }
bm("redos_lazy") { ("x" * 5000) =~ /x*x*y/ }
