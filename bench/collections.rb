def bm(name); best = 1e9; t0 = Process.clock_gettime(Process::CLOCK_MONOTONIC); 60.times { t = Process.clock_gettime(Process::CLOCK_MONOTONIC); $r = yield; d = Process.clock_gettime(Process::CLOCK_MONOTONIC) - t; best = d if d < best; break if t - t0 > 0.7 }; puts "#{name} #{(best * 1000).round(2)}"; end
A = (1..100_000).map { |i| (i * 7919) % 100_003 }; W = A.first(20_000).map { |x| "w#{x}" }; T = W.join(" "); U = "héllo wörld " * 3000
bm("append") { s = +""; 300_000.times { s << "ab" }; s.length }
bm("interp") { x = nil; 200_000.times { |i| x = "a#{i}b" }; x }
bm("split") { T.split(" ").size }
bm("split_rx") { T.split(/ /).size }
bm("join") { W.join(",").size }
bm("sort_int") { A.sort.size }
bm("sort_str") { W.sort.size }
bm("sort_by") { A.sort_by { |x| -x }.size }
bm("sort_block") { A.first(20_000).sort { |a, b| b <=> a }.size }
bm("uniq") { A.uniq.size }
bm("map_select") { A.map { |x| x + 1 }.select { |x| x > 50 }.size }
bm("each_char") { n = 0; T.each_char { |c| n += 1 }; n }
bm("index_ascii") { i = 0; n = 0; while i < 50_000; n += 1 if T[i] == "w"; i += 1; end; n }
bm("utf8_length") { n = 0; 200.times { n += U.length }; n }
bm("upcase_tr") { T.upcase.tr("0-9", "a-j").size }
bm("gsub") { T.gsub("w", "x").size }
bm("format") { x = nil; 50_000.times { |i| x = "%05d %.2f" % [i, i * 0.5] }; x }
bm("hash_str") { h = Hash.new(0); W.each { |w| h[w] += 1 }; h.size }
bm("pack") { A.pack("N*").unpack("N*").size }
bm("push_pop") { a = []; 200_000.times { |i| a.push(i) }; a.pop while a.size > 0; a.size }
bm("include") { n = 0; 300.times { |i| n += 1 if A.include?(-i) }; n }
bm("flatten") { A.each_slice(4).to_a.flatten.size }
bm("array_new") { Array.new(200_000) { |i| i }.size }
