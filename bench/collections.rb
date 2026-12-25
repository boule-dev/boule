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
H = A.first(20_000).to_h { |x| [x, x + 1] }; S = W.to_h { |w| [w, 1] }; Y = %i[a b c d e f g h]
bm("hash_int_set") { h = {}; A.each { |x| h[x] = x }; h.size }
bm("hash_int_get") { n = 0; A.each { |x| n += 1 if H[x] }; n }
bm("hash_str_get") { n = 0; W.each { |w| n += S[w] }; n }
bm("hash_small") { x = nil; 50_000.times { |i| x = { a: i, b: 2, c: 3 } }; x[:c] }
bm("hash_sym_get") { h = { a: 1, b: 2, c: 3, d: 4, e: 5, f: 6, g: 7, h: 8 }; n = 0; 20_000.times { Y.each { |y| n += h[y] } }; n }
bm("hash_fetch") { n = 0; A.each { |x| n += H.fetch(x, 0) }; n }
bm("hash_default") { h = Hash.new { |g, k| g[k] = [] }; A.each { |x| h[x % 1000] << x }; h.size }
bm("hash_delete") { h = H.dup; H.each_key { |k| h.delete(k) }; h.size }
bm("hash_each") { n = 0; H.each { |k, v| n += v }; n }
bm("hash_each_pair1") { n = 0; H.each { |x| n += 1 }; n }
bm("hash_map") { H.map { |k, v| k + v }.size }
bm("hash_select") { H.select { |k, v| v > 5000 }.size }
bm("hash_values") { H.transform_values { |v| v + 1 }.size }
bm("hash_keys") { S.transform_keys { |k| k }.size }
bm("hash_merge") { H.merge(H).size }
bm("hash_merge_blk") { H.merge(H) { |k, a, b| a + b }.size }
bm("hash_sort_by") { H.sort_by { |k, v| v }.size }
bm("hash_min_by") { H.min_by { |k, v| v } }
bm("hash_count") { H.count { |k, v| v > 5 } }
bm("hash_find") { H.find { |k, v| v == -1 } }
bm("hash_sum") { H.sum { |k, v| v } }
bm("hash_partition") { H.partition { |k, v| v > 5000 }.size }
bm("hash_group_by") { H.group_by { |k, v| v % 10 }.size }
bm("hash_queue") { h = {}; 50_000.times { |i| h[i] = i; h.shift if i > 100 }; h.size }
