# Text in other encodings: converting it, and what to do about characters that cannot be converted.
text = "こんにちは, 世界"
japanese = text.encode("Shift_JIS")
puts "#{text.bytesize} bytes in UTF-8, #{japanese.bytesize} in #{japanese.encoding}"
puts japanese.encode("UTF-8") == text
puts japanese.chars.size

# characters that the other encoding does not have
begin
  "10 €".encode("ISO-8859-1")
rescue Encoding::UndefinedConversionError => e
  puts e.message, e.error_char
end
puts "10 €".encode("ISO-8859-1", undef: :replace)
puts "10 €".encode("ISO-8859-1", fallback: { "€" => "EUR" })
puts "10 € < 20 €".encode("US-ASCII", xml: :text)

# bytes that are no characters
puts "caf\xE9 au lait".scrub("?")
puts "caf\xE9 au lait".encode("UTF-16LE", invalid: :replace).encode("UTF-8")

# piece by piece, for text that does not come at once: a character may be cut in two
converter = Encoding::Converter.new("EUC-JP", "UTF-8", universal_newline: true)
result = +""
"日本語\r\nテキスト\r\n".encode("EUC-JP").b.scan(/.{1,3}/mn) { |bytes| result << converter.convert(bytes) }
result << converter.finish
p result

# with control over every step
converter = Encoding::Converter.new("UTF-8", "ISO-8859-1")
source, target = +"naïve → simple", +""
while converter.primitive_convert(source, target) == :undefined_conversion
  character = converter.last_error.error_char
  puts "no #{character} (U+%04X)" % character.ord
  converter.insert_output("->")
end
puts target.encode("UTF-8")

# from one encoding to the other by way of others
p Encoding::Converter.search_convpath("ISO-8859-1", "EUC-JP", crlf_newline: true)
