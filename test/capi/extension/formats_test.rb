# Uses formats_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/formats_test"
T = FormatsTest

def t(name = nil)
  v = yield
  puts "#{name.inspect} #{v.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end
def one(flags, letters, type, values)
  flags.product(letters, values) { |f, l, v| t([f + l, v]) { T.one("%#{f}#{l}|%d %s", type, v) } }
end

FLAGS = ["", "5", "-5", "05", "-05", "+", " ", "+ 7", "#", "#08", "#-8", ".0", ".3", "8.3", "08.3", "-8.3", "+08.3", "#.3"]
one FLAGS, %w[d i u o x X c hd hi hu hx ho hhd hhu], "i", [0, 1, -1, 97, 300, 70000, -40000, 2**31 - 1]
one FLAGS, %w[ld li lu lo lx lX D O U lhd hld], "l", [0, -1, 2**31 - 1]
one FLAGS, %w[lld lli llu llo llx llX], "q", [0, -1, 2**63 - 1, -2**63]
one FLAGS, %w[zd zu zx], "z", [0, 2**40]
one FLAGS, %w[td tx], "t", [0, -2**40]
one FLAGS, %w[p], "p", [0, 1, 0xffff_ffff_1234]
one FLAGS + [".9", "+.2", "-.2", "300"], %w[s], "s", ["", "abc", "a" * 500, "ああ", nil]
one FLAGS + [".20", "400.2"], %w[f e E g G lf], "d", [0.0, -0.0, 1.5, -1.5, 0.1, 100.0, 123456789.0, 1e-5, 1e22, 1e300, 1.0 / 0, -1.0 / 0, 0.0 / 0]
one ["", "20", "-20", "020", "+", ".3"], %w[a], "d", [1.5, -10.25, 1e300, 1.0 / 0]
one ["", ".0", ".5", ".80", ".100", ".150", *(496..508).map { |n| ".#{n}" }], %w[a A], "d", [5e-324, -1e-310, 2.0**-1022]
one ["", "5", "-5", "05"], %w[% y k], "i", []
["%%|%d", "%5%|%-5%|%05%|%d", "%y|%d", "%k%d", "%l5d", "%5", "%", "%-", "%l", "a%", "%'d", "%5-d|", "%.-5d|", "%5.d|", "%hhhd"].each { |f| t(f) { T.one(f, "i", 42) } }
["%d", "%li\v|%d", "%li|%d"].each { |f| t(f) { T.one(f, "l", 42) } } if [1].pack("l!").size == 8

class Shown
  def to_s = "shown"
  def inspect = "#<Shown ああ>"
end
[nil, true, 12, 1.5, "", "ab", "a\"b\\\#{c}", "a\nb", "a\0b\e", "ああ", "\xff", :ab, :"a b", :"a\nb", :"ああ", :"=", :[]=, :"", [1, "a"], Shown.new].each { |v| t(v) { T.object_mark(v) } }
["\u3042\n", :"\u3042\n", "a#{"#"}{x\n\"\\", "\x7f", "\r\f\v\b\a\e", "\u200b", "\u{1f600}\n", "\u3042".encode("EUC-JP"), "\xe9".b, "\xff\n", :"\u3042 x"].each { |v| t(v) { T.object_mark(v) } }
[:a, "\u3042", 12, nil].each { |v| t(v) { T.count_after(v) } }
[[5, 3], [-5, 3], [5, -3], [0, 0], [-5, -1], [40, 20]].each { |w, m| t([w, m]) { T.stars(w, m) } }
t { T.counts }
t { T.rooms }

# CRuby reads a double there, which gives nonsense on systems where a long double is something else. So it does not run this
LONGS = "1.500000 7 x 2.25 3.500000 -4.500000e+00      5.12|6.2      |-000007.8|+8|0x1.8p+0 9"
longs = RUBY_ENGINE == "ruby" ? [LONGS] * 8 : T.longs
longs.each { |s| t { s } }
$stderr = $stdout
RUBY_ENGINE == "ruby" ? puts("#{$0}:#{__LINE__}: warning: #{LONGS}") : T.long_warning
t { RUBY_ENGINE == "ruby" ? "Inf -Inf 000NaN 7" : T.long_infinite }
t { RUBY_ENGINE == "ruby" ? "#{format("%.1f", 2.0**500).size} 7" : T.long_large.split("|").then { |x, y| "#{x.size} #{y}" } }
