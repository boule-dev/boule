# Uses conversions_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/conversions_test"
T = ConversionsTest
C = Encoding::Converter

def t(name = nil)
  v = yield
  puts "#{name.inspect} #{show(v)}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{show(e.is_a?(EncodingError) ? e.message : e.message.b)}"
end
def show(v) = v.is_a?(Array) ? "[#{v.map { |x| show(x) }.join(", ")}]" : v.is_a?(String) ? "#{v.b.inspect} #{v.encoding}" : v.inspect

TEXTS = {
  ["UTF-8", "EUC-JP"] => ["abc", "日本語", "a日\xffb", "日本\xe8", "é日"], ["EUC-JP", "UTF-8"] => ["日本".encode("EUC-JP").b, "\xa4", "\xff\xa4\xa2"],
  ["UTF-16LE", "UTF-8"] => ["a日\u{1f600}".encode("UTF-16LE").b, "\0\xd8a\0", "a"], ["UTF-8", "UTF-16"] => ["ab", "é"], ["UTF-8", "ISO-2022-JP"] => ["a日本b", "日"],
  ["ISO-2022-JP", "Shift_JIS"] => ["a日本b".encode("ISO-2022-JP").b], ["ISO-8859-1", "EUC-JP"] => ["a\xe9b", "\xa7"], ["UTF-8", "UTF-8"] => ["a"], ["", ""] => ["a\r\nb\n"]
}
TEXTS.each do |(from, to), texts|
  texts.each do |s|
    [[100, 60], [1, 60], [3, 7], [2, 10]].each { |step, room| t([from, to, s, step, room]) { T.steps(from, to, 0, s, step, room) } }
    t([from, to, s]) { T.whole(from, to, 0, s) }
    t([from, to, s]) { T.put_back(from, to, s) }
    t([from, to, s]) { T.check(from, to, s) }
  end
end
flags = [C::UNIVERSAL_NEWLINE_DECORATOR, C::CRLF_NEWLINE_DECORATOR, C::CR_NEWLINE_DECORATOR, C::XML_TEXT_DECORATOR, C::XML_ATTR_CONTENT_DECORATOR | C::XML_ATTR_QUOTE_DECORATOR,
         C::INVALID_REPLACE | C::UNDEF_REPLACE, C::UNDEF_HEX_CHARREF, C::XML_TEXT_DECORATOR | C::CRLF_NEWLINE_DECORATOR]
flags.each do |f|
  t(f) { T.whole("UTF-8", "ISO-8859-1", f, "a\r\nb\n<\"é日>") }
  t(f) { T.whole("", "", f, "a\r\nb\n<\"&>") }
  t(f) { T.steps("UTF-8", "EUC-JP", f, "a\r\n\n<\"&é日>", 1, 12) }
  t(f) { T.binmode("UTF-8", "EUC-JP", f, "a\r\nb\n<日") }
  t(f) { T.binmode("", "", f, "a\r\nb\n<") }
end
t { T.part("UTF-8", "EUC-JP", "ab日本", 2, 3) }
t { T.part("UTF-8", "EUC-JP", "ab日本", 0, 2) }
[nil, {}, { invalid: :replace }, { undef: :replace, replace: "*" }, { undef: :replace, replace: "日" }, { xml: :text }, { xml: :attr }, { crlf_newline: true }, { universal_newline: true },
 { newline: :cr }, { newline: :lf }, { undef: :replace, invalid: :replace, other: 1 }, { invalid: 1 }, { xml: 1 }, { newline: "crlf" }, { newline: 1 }, { fallback: { "日" => "J" } }].each do |o|
  t(o) { T.with_options("UTF-8", "ISO-8859-1", o, "a\n<é日>\xff") }
  t(o) { T.with_options("UTF-8", "EUC-JP", o, "a\r\n<日>") }
end
t { T.with_options("UTF-8", "nothing", {}, "") }
["?", "", "日本", "é", "é".encode("ISO-8859-1"), "\xff"].each do |by|
  t(by) { T.replaced("UTF-8", "EUC-JP", C::INVALID_REPLACE | C::UNDEF_REPLACE, "a\xffbé", by) }
  t(by) { T.replaced("UTF-8", "ISO-2022-JP", C::INVALID_REPLACE | C::UNDEF_REPLACE, "日é\xff", by) }
end
[["UTF-8", "EUC-JP"], ["UTF-8", "UTF-16BE"], ["UTF-16LE", "UTF-8"], ["", ""], ["UTF-8", "ISO-2022-JP"]].each do |from, to|
  ["universal_newline", "crlf_newline", "xml_text_escape", "xml_attr_quote", "nothing", nil].product([nil, "crlf_newline", "xml_attr_content_escape"]) do |first, last|
    t([from, to, first, last]) { T.decorated(from, to, first, last, from == "UTF-16LE" ? "<\r\n日".encode("UTF-16LE") : "<\r\n&") }
  end
end
["UTF-8", "EUC-JP", "UTF-16", "ISO-2022-JP", "", "nothing"].repeated_permutation(2) { |a, b| t([a, b]) { T.path(a, b) } }
[["UTF-8", "nothing"], ["nothing", "UTF-8"], ["a", "b"], ["UTF-8", ""]].each { |a, b| t([a, b]) { T.whole(a, b, 0, "") } }
t { T.whole("UTF-8", "nothing", C::CRLF_NEWLINE_DECORATOR, "") }
["UTF-8", "ISO-2022-JP", "UTF-16LE", "UTF-16BE", "UTF-16", "UTF-32", "utf-16le", "nothing", "stateless-ISO-2022-JP"].each { |n| t(n) { T.compatible(n) } }
# Many, which the collection of garbage frees or keeps
t { GC.stress = false; 2000.times.map { T.whole("UTF-8", "EUC-JP", 0, "日") }.uniq.size }
