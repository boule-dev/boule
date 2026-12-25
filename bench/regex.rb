def bm(name); best = 1e9; t00 = Process.clock_gettime(Process::CLOCK_MONOTONIC); 40.times { t = Process.clock_gettime(Process::CLOCK_MONOTONIC); $r = yield; d = Process.clock_gettime(Process::CLOCK_MONOTONIC) - t; best = d if d < best; break if t - t00 > 0.6 }; puts "#{name} #{(best * 1000).round(3)}"; end
W = %w[the quick brown fox jumps over lazy dog alice@example.com 192.168.0.1 2026-12-25 foo_bar Hello World GET /index.html 404 error: warning: <b>bold</b>]
X = 17; seed = 1; t = +""; 40_000.times { |i| seed = (seed * 1103515245 + 12345) & 0x7fffffff; t << W[seed / 65536 % W.size] << (i % 12 == 11 ? "\n" : " ") }
T1 = t.freeze; U = (t[0, 60_000] + "台灣🌏é " * 3000).freeze; LN = T1.lines.first(3000)
bm("literal") { T1.scan(/error:/).size }
bm("word") { T1.scan(/\w+/).size }
bm("email") { T1.scan(/[\w.]+@[\w.]+\.\w+/).size }
bm("ip_groups") { T1.scan(/(\d+)\.(\d+)\.(\d+)\.(\d+)/).size }
bm("alternation") { T1.scan(/quick|lazy|alice|World/).size }
bm("tag_lazy") { T1.scan(/<b>(.*?)<\/b>/).size }
bm("icase") { T1.scan(/hello/i).size }
bm("line_anchor") { T1.scan(/^\w+ .*$/).size }
bm("gsub_str") { T1.gsub(/\d+/, "N").size }
bm("many_small") { n = 0; LN.each { |l| n += 1 if l =~ /GET (\S+) (\d{3})/ }; n }
bm("unicode_scan") { U.scan(/\p{Han}+|[[:alpha:]]+/).size }
bm("lookbehind") { T1.scan(/(?<=error: )\w+/).size }
bm("recursion") { ("(a(b)c)" * 300).scan(/(?<p>\((?:[^()]|\g<p>)*\))/).size }
