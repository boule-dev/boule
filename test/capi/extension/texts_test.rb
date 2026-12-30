# Uses texts_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/texts_test"
T = TextsTest

def t(name = nil)
  v = yield
  puts "#{name.inspect} #{v.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end
def e(s, name) = s.b.force_encoding(name)

# characters, also broken and incomplete ones
texts = [["\xE3\x81\x82a\xE3\x81", "UTF-8"], ["a\xE3b\x81\x81c\xF0\x9F", "UTF-8"], ["\xF0\x9F\x98\x80\xF5\xC0\x80", "UTF-8"], ["a\x83\x5C\x83\x83\x5C\x83", "Shift_JIS"],
  ["\xA4\xA2\x8F\xA4\xA2a\xA4\x8F\xA4", "EUC-JP"], ["\0a\xD8\0\xDC\0\0b\xDC\0\xD8\0\0", "UTF-16BE"], ["a\0\0\xD8\0\xDCb\0\0\xDC\0\xD8a", "UTF-16LE"],
  ["\0\0\0a\0\1\xF6\0\0\x11\0\0\0\0", "UTF-32BE"], ["\x81\x30\x81\x30a\x81\x30\x81", "GB18030"], ["\xA4\x40a\xA4", "Big5"], ["\x80a\xff", "US-ASCII"], ["\x80a", "ISO-8859-1"],
  ["\x80a", "BINARY"], ["a\x81", "Windows-31J"], ["\xB0\xA1\xB0", "EUC-KR"], ["", "UTF-8"]]
texts.each { |s, name| t(name) { T.heads(e(s, name)) } }
texts.each { |s, name| t(name) { T.codes(e(s, name)) } }
["aé\u3042\u{1F600}", "\0"].each { |s| %w[UTF-8 UTF-16LE UTF-16BE UTF-32LE UTF-32BE GB18030].each { |name| t(name) { T.codes(s.encode(name)) } } }
["a\u3042\uFF71\u6F22"].each { |s| %w[Shift_JIS EUC-JP Windows-31J].each { |name| t(name) { T.codes(s.encode(name)) } } }
t { T.nothing("a") }
%w[UTF-8 UTF-16LE UTF-32BE US-ASCII BINARY ISO-8859-1 Shift_JIS EUC-JP].each do |name|
  [0, 0x41, 0x7f, 0x80, 0xff, 0x100, 0x3042, 0xd800, 0x8140, 0xffff, 0x10ffff, 0x110000, 0xffffffff].each do |code|
    t([name, code]) { T.code_length(code, name) } unless name == "EUC-JP" || name == "Shift_JIS"
    t([name, code]) { T.character(code, name).then { |s| [s.bytes, s.encoding] } } unless code == 0xffffffff
  end
end
["utf-8", "locale", "no", "UTF-7", "UTF-16", Encoding::EUC_JP, "sjis", ""].each { |x| t(x) { T.encodings(x) } }
t { T.encodings(1) }
mixed = ["a", "é", "", e("a", "EUC-JP"), e("\xA4\xA2", "EUC-JP"), e("", "EUC-JP"), e("\xff", "BINARY"), "a".encode("UTF-16LE"), :a, :é, /a/, /é/, Encoding::UTF_8, Encoding::US_ASCII, Encoding::EUC_JP]
mixed.product(mixed).each { |a, b| t { [T.compatible(a, b)] }; t { T.check(a, b) } }
t { T.compatible(1, "a") }
t { T.copies_encoding(+"a", e("a", "EUC-JP")) }
t { T.copies_encoding("a".freeze, "a") }
t { T.copies_encoding(+"a", :é) }
class Text < String; end
t { T.part("aéb", 1, 2).then { |s| [s, s.encoding, s.valid_encoding?] } }
t { T.part(Text.new("aéb"), 1, 1).then { |s| [s.bytes, s.encoding, s.class] } }
t { T.adds_ascii(+"é") }
t { T.adds_ascii(+"é".encode("UTF-16BE")).encode("UTF-8") }
t { T.adds_ascii("é".freeze) }
t { T.strings.map { |s| [s.bytes, s.encoding] } }
t { T.wide }

# $~ and $_: those of the caller, as with a method such as String#=~
class Other
  def matches = "xyz" =~ /y/
  def scans = "xyz".scan(/z/)
end
def matching
  "before" =~ /for/
  t { T.matches(/b(.)/, "abc") }
  t { [$~, $1] }
  t { T.matches(/no/, "abc") }
  t { $~ }
  "before" =~ /for/
  t { T.matches_alone(/b(.)/, "abc") }
  t { $~ }
  t { T.calls(Other.new, :matches) } # has a $~ of its own
  t { $~ }
  t { T.replaces("a1b22", /\d+/) }
  t { $~ }
  t { T.yields("q") { |x| "yields" =~ /l/ } }
  t { $~ }
  t { T.each_matches(%w[ab cb], /b/) }
  t { $~ }
  t { T.matches(/x/, "x").then { T.send(:matches, /b/, "abc") } }
  t { $~ }
  t { T.method(:matches).call(/c/, "abc") }
  t { $~ }
end
matching
def no_match_here = T.matches(/b/, "abc")
"mine" =~ /n/
no_match_here
t { $~ }
t { Thread.new { T.matches(/c/, "abc"); $~ }.value }
def lines
  $_ = "first"
  t { T.line("second") }
  t { $_ }
  t { T.line(nil) }
  t { $_ }
end
lines
t { T.groups("abcd".match(/(b)(x)?(c)/)) }
t { T.groups("abcd".match(/b/)) }
t { T.groups(nil) }
["a+b", "\\w", "é", "[", "", "(?<n>a)"].each { |s| [0, 1, 7, 16].each { |o| t([s, o]) { T.regexps(s, o).map { |r| [r.source, r.options, r.encoding, r.match?("AAB")] } } } }

# modes
modes = [nil, "r", "w", "a", "r+", "w+", "a+", "rb", "rt", "wb", "wx", "rx", "x", "", "rbt", "r+b", "rb+", "r:utf-8", "rb:utf-8", "r:utf-8:euc-jp", "r:utf-8:-", "r:utf-8:utf-8", "r:bom|utf-8",
  "w:binary:utf-8", "r:utf-16le", "rb:utf-16le", 0, 1, 2, File::WRONLY | File::CREAT | File::TRUNC, File::RDWR | File::CREAT | File::APPEND]
modes = [] if RUBY_PLATFORM.include?("mingw") # CRuby has other defaults for the ends of lines there
options = [nil, {}, { mode: "w" }, { binmode: true }, { textmode: true }, { binmode: true, textmode: true }, { external_encoding: "euc-jp" }, { internal_encoding: "euc-jp" }, { encoding: "euc-jp:utf-8" },
  { encoding: Encoding::EUC_JP }, { external_encoding: "utf-8", internal_encoding: "utf-8" }, { universal_newline: true }, { crlf_newline: true }, { newline: :lf }, { newline: :universal }, { newline: :no },
  { newline: "lf" }, { invalid: :replace, undef: :replace }, { invalid: :no }, { undef: 1 }, { replace: "?" }, { xml: :text }, { xml: :attr }, { xml: :no }, { xml: 1 }, { flags: File::TRUNC }, { perm: 0644 }]
modes.product(options).each { |m, o| t([m, o]) { T.mode(m, o) } unless m.to_s.include?("bom") && o&.key?(:encoding) }
Encoding.default_internal, internal = "EUC-JP", Encoding.default_internal
[nil, "r", "rb", "r:utf-8", "r:utf-8:-", "r:binary", "r:euc-jp"].each { |m| next if modes.empty?; [nil, {}, { encoding: "iso-8859-1" }].each { |o| t([m, o]) { T.mode(m, o) } } }
Encoding.default_internal = internal

# IO, for any object with write
class Out
  attr_reader :all
  def initialize = @all = []
  def inspect = "Out"
  def write(*a) = (@all << a; 1)
end
class One < Out
  def write(a) = super
end
class Listed
  def to_ary = ["l", "m\n"]
  def inspect = "Listed"
end
nested = [1, [2]]
nested << nested
[[], ["a"], ["a\n", "b"], [""], [nil, 1, :s], [["a", ["b"]], "c"], [nested], [Listed.new]].each do |a|
  [Out, One].each { |c| t(a.size) { o = c.new; [T.writes(o, a), o.all] } }
end
def prints_line
  $_ = "the line"
  o = Out.new
  T.writes(o, [])
  t { o.all }
end
prints_line
t { o = Out.new; [T.formats(o, "%03d %s", 5, "x"), o.all] }
t { T.formats(Out.new, "%d") }
t { o = Out.new; [T.adds(o, 5), o.all] }
t { T.adds(Out.new.freeze, "a") }
t { T.separators }
$VERBOSE = nil
$/, $\, $, = "x", "y", "z"
seen = T.separators
$/, $\, $, = "\n", nil, nil
$VERBOSE = false
t { seen }
t { T.separators }
t { T.at_end }
t { s = +"a"; T.is_frozen(s, -> { s.freeze }) }
t { [T.is_frozen(1, -> {}), T.is_frozen(:a, -> {}), T.is_frozen(nil, -> {})] }
s = +"kept"
T.keeps(s)
t { T.kept_frozen }
s.freeze
t { T.kept_frozen }

# errors
5.times { |how| 9.times { |n| [nil, "text"].each { |text| t([how, n, text]) { T.fails(how, n, text).then { |x| [x.class, x.message, x.errno] } } } } }
t { T.unopened }
t { T.unknown }
$stderr = $stdout
[nil, false, true].each do |verbose|
  $VERBOSE = verbose
  %i[deprecated experimental performance].each.with_index(1) { |c, i| [false, true].each { |on| Warning[c] = on; t([verbose, c, on]) { T.warns(i) } } }
end
$VERBOSE = false
module Warning
  def self.warn(message, **more) = puts("#{message.inspect} #{more}")
end
Warning[:deprecated] = true
t { T.warns(1) }

# numbers
class Sign
  def initialize(n) = @n = n
  def >(x) = @n > x
  def <(x) = @n < x
end
[0, 5, -5, 2**70, -2**70, 2**62, 1.5, -0.5, 0.0, nil, Sign.new(1), Sign.new(-1), Sign.new(0), "a"].each { |v| t { T.compares(v) } }
class Pair
  def initialize(v) = @v = v
  def coerce(x) = @v == :raise ? raise("no") : @v
end
[2, 2.5, nil, "a", :a, true, Pair.new([10, 3]), Pair.new(nil), Pair.new([1]), Pair.new(5), Pair.new(:raise), Pair.new([nil, 1]), Object].each do |y|
  %i[+ <=> <].each_with_index { |op, how| t([op, how]) { T.coerces(7, y, op, how) } }
end
[[1, 2], [6, -4], [0, 5], [2**70, 2**69], [1, 0]].each { |a, b| t([a, b]) { T.rational(a, b) } }
[[10, 0], [10, 3], [2, 62], [2, 64], [10, 30], [0, 0], [0, 5], [-3, 3], [1, 1000]].each { |x, n| t([x, n]) { T.power(x, n) } }
["123abc", "", "zz", "077", "18446744073709551615", "18446744073709551616", "99999999999999999999999", "fF", "-1", " 1"].each do |x|
  [[-1, 10], [2, 10], [0, 10], [-1, 16], [-1, 8], [-1, 36], [-1, 2]].each { |n, base| t([x, n, base]) { T.digits(x, n, base) } }
end
["123abc", "", "0x1f", "0X1Fz", "0x", "077", "08", "0", "-12", "+12", "  \t\n7", "-", "- 1", "18446744073709551615", "18446744073709551616", "-18446744073709551615", "0b1", "zz"].each do |x|
  [0, 2, 8, 10, 16, 36, 1, 37, -1].each { |base| t([x, base]) { T.number(x, base) } }
end
t { T.prints }
class Hashed
  def initialize(h) = @h = h
  def hash = @h
end
# CRuby cuts them there, as it has only small Integers of 31 bits
[1, *([2**61, 2**62 - 1] unless RUBY_PLATFORM.include?("mingw")), -1, 2.0, "x"].each { |v| t { T.hashes(Hashed.new(v)) } }
t { [T.hashes("a") == "a".hash, T.hashes("a") == T.hashes("a"), T.hashes("a") == T.hashes("b")] }
t { [["a", "a"], ["abcdefgh12", "abcdefgh12"], ["abcdefgh12", "abcdefgh13"], ["", ""], ["a", "a\0"], ["abcdefgh", "hgfedcba"]].map { |a, b| T.same_hash(a, b) } }

# the rest
def with(o, **variables) = variables.each { |k, v| o.instance_variable_set("@#{k}", v) }.then { o }
t { T.copies_variables(+"to", with(+"from", a: 1, b: [2])).then { |o| [o, o.instance_variables, o.instance_variable_get(:@b)] } }
t { T.copies_variables(with(+"to", x: 1), +"from").instance_variables }
t { T.copies_variables([], with(+"from", a: 1)).instance_variables }
t { T.copies_variables("to".freeze, with(+"from", a: 1)) }
t { T.marshals([1, "é", { a: 1.5 }]) }
t { T.marshals(proc {}) }
t { [T.global(1), T.global(2), $texts_test] }
t { T.freezes([1]).frozen? }
t { [T.hidden, T.constants] }
t { T.const_get(:only_in_c) }
t { T.count(1, a: 2) { |x| p x } }
t { T.count(1, { a: 2 }) { |x| p x } }
t { x = T.count(1, a: 2); [x, x.to_a] }
t { x = T.count(1, { a: 2 }); [x, x.to_a] }
shown = ->(*a, **k) { [a, k] }
t { T.passes_keywords(shown, 1, a: 2) }
t { T.passes_keywords(shown, 1, { a: 2 }) }
t { T.passes_keywords(shown) }
t { T.as_keywords(1, shown, 1, { a: 2 }) }
t { T.as_keywords(0, shown, 1, { a: 2 }) }
marked = T.marked_new
t { T.marked(marked) }
GC.start
t { T.marked(marked) }
marked.freeze
t { T.marked(marked) }

# bytes that C writes in several steps, and the zero after them
["", "x", "0123456789" * 10].product([nil, "UTF-8", "EUC-JP"]).each { |s, e| t([s.size, e]) { T.in_steps(s, e).then { |*a, s| [*a, s, s.encoding] } } }
CHANGES = {
  nothing: ->(s) { }, longer_and_back: ->(s) { n = s.bytesize; s << "dd"; s.bytesplice(n, s.bytesize - n, "") }, chopped: ->(s) { s.chop! },
  cleared: ->(s) { s.clear }, replaced: ->(s) { s.replace("other") }, appended: ->(s) { s << "e" * 100 }, set: ->(s) { s.setbyte(0, 65) },
  slices: ->(s) { s.slice!(1..) }, copied: ->(s) { $copy = s.dup; s << "f"; s.chop! }, labels: ->(s) { s.force_encoding("UTF-16LE") },
  labels_32: ->(s) { s.force_encoding("UTF-32BE") }, same_size: ->(s) { s[-1] = "z" }, frozen: ->(s) { s.freeze },
}
CHANGES.each { |name, f| ["abc", "abcdefg" * 20, "\u3042\u3044"].each { |s| t(name) { T.zeros_around(s.dup, &f) } } }
["", "ab", "\u3042"].product(%w[UTF-8 UTF-16LE UTF-16BE UTF-32LE UTF-32BE]).each do |s, e|
  t([s, e]) { T.zeros(s.encode(e)) }
  t([s, e]) { T.value_cstr(s.encode(e)) }
  t([s, e]) { T.value_cstr((s + "\0b").encode(e)) }
  t([s, e]) { T.value_cstr(s.encode(e).freeze) }
  t([s, e]) { T.set_inlined(s.b, e) }
end
t { T.value_cstr("a\0".b.force_encoding("UTF-16LE")) }
t { T.value_cstr("\0a\0\0".b.force_encoding("UTF-16LE")) }
[-1, 0, 5, 2**63 - 1, 2**63 - 3].each { |n| t(n) { T.expand(+"abc", n) } }
TEXTS = ["xyz", "k" * 30, "", "\u3042", "ab".encode("UTF-16LE"), "ab".encode("UTF-32BE")]
TEXTS.each do |s|
  2.times { |i| t([s, i]) { T.ahead(s.dup, i, nil) } }
  [2, 3].product(%w[UTF-8 BINARY UTF-16LE UTF-32LE]).each { |i, e| t([s, i, e]) { T.ahead(s.dup, i, e).then { |x| [x.b, x.encoding] } } }
  t(s) { T.cstr_again(s.dup) }
  [s.encoding, "UTF-8", "UTF-16LE", "UTF-32LE"].each { |e| t([s, e]) { T.cstr_frozen(s.dup, e).b } if s.bytesize % 4 == 0 }
end
[-1, 0, 3, 2**62, 2**63 - 1].each { |n| t(n) { T.new_array(n) } }
t(:letter) { T.formats_letter(98) }
["%f", "%lf", "%.2le", "%lg", "%.3g", "%+e", "% f", "%8f", "%-8f|", "%08f", "%+08.2f", "%-+8f|", "%-08f|", "%200f"].product([1.5, -0.0, 1.0 / 0, -1.0 / 0, 0.0 / 0]).each { |f, x| t([f, x]) { T.formats_float(f, x) } }
t { [TEXTS_TEST, Object.const_defined?(:TEXTS_TEST)] }
