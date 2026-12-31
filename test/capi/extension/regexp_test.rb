# The functions of Onigmo in C, with regexps of Ruby and with those that C makes. ARGV[0] is the directory of the extension
$:.unshift ARGV[0]
require "regexp_test"
T = RegexpTest
def t(name)
  puts "#{name.inspect} #{yield.inspect}"
rescue => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

regexps = [/a/, /(a)(b)?/, /(?<x>a)|(?<y>b)|(?<x>c)/, /ä(.)/i, /\p{L}+/x, /(?<x>.)(?<x>.)(?<x>.)|(?<z>)/m, /\xff/n, /a/n, Regexp.new("あ".encode("EUC-JP")), /\u3042/, /(a)\1/, Regexp.new("é".encode("ISO-8859-1")), /a(?=b)/, //]
regexps.each { |r| t([:of, r]) { T.of_regexp(r) } }
all = (1..3000).map { |i| Regexp.new("(?<name>a)|the source #{i}") }
all.each { |r| T.of_regexp(r) }
GC.start
strings = (1..3000).map { |i| "another string #{i}" }
t(:sources) { [all.all? { |r| T.of_regexp(r)[1] == r.source }, strings.size] }
t(:allocated) { T.has_pattern(Regexp.allocate) }
t(:no_regexp) { T.prepared(Regexp.allocate, "a") }

# A match that begins at the end of the range: whether CRuby finds it depends on the pattern
def forward(found, i, j, s) = i < j && j < s.bytesize && found[0] == j ? [-1, []] : found

texts = ["", "a", "xab", "abc abd\nab", "ääb", "日本語 abc", "a\nb\n"]
patterns = [/a/, /b/, /(a)(b)?/, /^a/, /\Aa/, /a$/, /b\z/, /b\Z/, /\Ga/, /\G/, /(?<=a)b/, /\bab/, //, /$/, /.\z/m, /(?<n>ä)|(?<m>語)/, /[[:alpha:]]+/, /b|ab/, /a\Kb/]
texts.each do |s|
  places = [0, 1, 2, s.bytesize / 2, s.bytesize].select { |i| i <= s.bytesize && s.byteslice(0, i).valid_encoding? }.uniq
  t([:match, s]) { patterns.map { |r| places.map { |i| [0, 3, 4].map { |how| T.match(r, s, how, i, 0, 0) unless how != 0 && r.source.include?("K") } } } }
  t([:search, s]) { (patterns - [/a\Kb/]).map { |r| places.product(places).map { |i, j| forward(T.match(r, s, 1, i, j, 0), i, j, s) } } }
  t([:global, s]) { [/\Ga/, /\Gab?/, /\G/].map { |r| places.product(places).map { |i, j| T.match(r, s, 2, i, s.bytesize, j) if j >= i } } }
end
%w[EUC-JP Windows-31J UTF-16LE UTF-32BE ISO-8859-1 GB18030].each do |e|
  s = (e == "ISO-8859-1" ? "xäyöz" : "a日本b語日").encode(e)
  r = Regexp.new((e == "ISO-8859-1" ? "(ä)|(z)" : "(日)|(b)").encode(e))
  t([:encoding, e]) { (0..s.bytesize).select { |i| s.byteslice(0, i).valid_encoding? }.map { |i| [T.match(r, s, 0, i, 0, 0), T.match(r, s, 1, i, s.bytesize, 0), T.match(r, s, 1, i, 0, 0), T.match(r, s, 3, i, 0, 0), T.match(r, s, 4, i, 0, 0)] } }
  t([:prepared, e]) { [T.prepared(r, s), T.prepared(/a/, "abc".encode(e))] }
  t([:adjust, e]) { (0..s.bytesize).map { |i| [T.adjust(r, s, i, false), T.adjust(r, s, i, true)] } }
end
t(:wrong_text) { T.match(/a/, "\xff", 0, 0, 0, 0) }
t(:wrong_encoding) { T.match(/ä/, "\xff\xfe".b, 0, 0, 0, 0) }
t(:wrong_encoding) { T.match(/ä/, "ä".encode("ISO-8859-1"), 0, 0, 0, 0) }
t(:wrong_wide) { T.match(/a/, "a".encode("UTF-16LE"), 0, 0, 0, 0) }
t(:wrong_result) { T.match(/a/, "a", 5, 0, 0, 0) }
t(:raises) { T.match(/a/, "a", 6, 0, 0, 0) }
t(:prepared) { [T.prepared(/a/, "ä"), T.prepared(/a/, "a"), T.prepared(/a/, "a".b), T.prepared(/a/, "\xff".b), T.prepared(/ä/, "a"), T.prepared(/ä/, "a".force_encoding("US-ASCII"))] }
t(:timeout) { T.match(Regexp.new("(?=(a+))(a+)+\\1$", timeout: 0.05), "a" * 40 + "b", 1, 0, 41, 0) }
4.times do |how|
  t([:changed, how]) { s = "ab" * 50; T.match(/b/, s, 1, 0, 100, 0); T.changed(s, 0, 0xff, how); T.match(/b/, s, 1, 0, 100, 0) }
end
t(:changed) { s = "é" * 50; T.match(/./, s, 1, 0, 100, 0); 100.times { |i| T.changed(s, i, 0x61, 0) }; T.match(Regexp.new("日".encode("EUC-JP")), s, 1, 0, 100, 0) }
t(:threads) do
  wrong = Queue.new
  50.times do |i|
    all = 8.times.map { |j| Regexp.new("(?<n#{i}>a)|(?<m>b#{j})") }
    8.times.map { Thread.new { all.each { |r| wrong << 1 if (T.of_regexp(r)[1] rescue $!) != r.source } } }.each(&:join)
  end
  wrong.size
end
t(:adjust) { (0..5).map { |i| [T.adjust(/a/, "äöa", i, false), T.adjust(/a/, "äöa", i, true)] } }
s = "word " * 20_000
t(:many) { at = n = 0; while (length = T.match(/\w+|\s+/, s, 3, at, 0, 0)[0]) > 0; at += length; n += 1; end; [at, n] }

["a(b)?", "(?<n>.)", "[a", "(a", "a)", "*", "a{2,1}", "(?<n", "(?<>a)", "\\k<n>", "\\g<n>", "(?<1a>.)", "\\p{Foo}", "[b-a]", "(?<=a+)b", "a**", "\\", "[aa]", "(?z)", "\\x{110000000}", "日", "(?<n>a)\\1"].each do |source|
  t([:compile, source]) { T.compile(source, 0, "ab日 ab ab") }
end
t([:compile, :options]) { [1, 2, 4, 7].map { |o| T.compile(" A.b # c", o, "a\nb") } }
t([:compile, :encoding]) { T.compile("(あ)".encode("EUC-JP"), 0, "xあyあ".encode("EUC-JP")) }
t([:compile, :empty]) { T.compile("", 0, "日a") }
t(:in_place) { [T.compile_in_place("b+", "aabb"), T.compile_in_place("c", "aabb"), T.compile_in_place("(", "a")] }

r = /(?<x>a)|(?<y>b)|(?<x>c)/
t(:named) { [["x", "a"], ["x", "c"], ["x", "b"], ["y", "b"], ["z", "b"], ["x", ""]].map { |name, text| T.named(r, name, text) } }
t(:named) { T.named(/(?<ä>.)/, "ä", "a") }
['<\0>', '<\&>', "<\\`>", "<\\'>", '<\1\2\3>', '\\\\', '\\', '\+', '\x', 'ä\1ö', 'none', '\ä', '\k', '\k<x', ''].each do |with|
  t([:sub, with]) { [T.regsub(with, "xaby", /(a)(b)?(c)?/, true), T.regsub(with, "xaby", /(a)(b)?(c)?/, false), T.regsub(with, "xaby", /(?<x>a)(b)/, true)] }
end
['\k<x>', '\k<x>\k<y>', '\k<z>', '\k<>'].each { |with| t([:sub, with]) { T.regsub(with, "xaby", /(?<x>a)(?<y>b)/, true) } }
t(:sub) { T.regsub('\k<x>', "a", /(?<x>a)/, false) }
t(:sub) { T.regsub("\\1\\'".encode("UTF-16LE"), "日本".encode("UTF-16LE"), Regexp.new("(日)".encode("UTF-16LE")), true) }

t(:regions) { T.regions }
T.errors.each { |e| t(:error) { e } }
t(:syntax) { T.syntax } unless ENV["STATIC_CRUBY"] # it has no onig_copy_syntax and others like it
["abc", "aä日😀", "aä".encode("ISO-8859-1"), "a日b".encode("Windows-31J"), "a日😀".encode("UTF-16BE"), "a日".encode("UTF-32LE"), ""].each { |x| t([:characters, x.encoding]) { T.characters(x) } }
t(:case_map) { [1 << 13, 1 << 14, 1 << 19, (1 << 13) | (1 << 15), 0].map { |f| T.case_map("aBcÄd", f) } }
