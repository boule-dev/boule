# Writes src/Boule.Loupe/UnicodeProperties.bin, the character sets behind \p{...} and [[:...:]], from the tables of CRuby's source
# code, so that both know the same names and the same Unicode version.
#
# usage: ruby tools/generate-unicode-properties.rb <ruby source>/enc/unicode/17.0.0/name2ctype.h src/Boule.Loupe/UnicodeProperties.bin
#
# Compressed with DEFLATE. First the names, one per line as "name number", then an empty line, then the sets by number: each is
# the number of its ranges and the distances between their ends, as integers of 7 bits per byte with the lowest bits first.
require "zlib"

# there are other names and numbers for a CRuby without \p{...}
source = File.read(ARGV[0]).gsub(/^#ifndef USE_UNICODE_PROPERTIES\n.*?^#(else|endif)\b/m) { "#ifdef USE_UNICODE_PROPERTIES\n" if $1 == "else" }
tables = source.scan(/^static const OnigCodePoint (CR_\w+)\[\] = \{(.*?)^\};/m).to_h { |name, body|
  size, *ends = body.gsub(%r{/\*.*?\*/}, "").scan(/0x\h+|\d+/).map { Integer(it) }
  abort "#{name} is not what its size says" if ends.size != 2 * size || ends != ends.sort
  [name, ends]
}
# one table can be defined as another
source.scan(/^#define (CR_\w+) (CR_\w+)$/) { |name, same| tables[name] = tables.fetch(same) }

order = source[/^static const OnigCodePoint\* const CodeRanges\[\] = \{(.*?)^\};/m, 1].scan(/CR_\w+/)
pool = source.scan(/uniname2ctype_pool_str(\d+)\[sizeof\("(.*?)"\)\]/).to_h
names = source.scan(/\{uniname2ctype_offset\(str(\d+)\), (\d+)\}/).map { |place, number| "#{pool.fetch(place)} #{number}\n" }
abort "no names" if names.empty?
abort "a name has two numbers" if names.map { it[/.* /] }.uniq!

integer = ->(n) { n < 128 ? n.chr : (n & 127 | 128).chr + integer[n >> 7] }
data = names.sort.join.b << "\n"
order.each do |name|
  ends = tables.fetch(name)
  data << integer[ends.size / 2]
  ends.each_with_index { |e, i| data << integer[i == 0 ? e : e - ends[i - 1]] }
end
File.binwrite(ARGV[1], Zlib::Deflate.new(9, -Zlib::MAX_WBITS).deflate(data, Zlib::FINISH))
puts "#{names.size} names, #{order.size} sets, #{File.size(ARGV[1])} bytes"
