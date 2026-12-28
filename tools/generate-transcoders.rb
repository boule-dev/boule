# Writes src/Boule.Runtime/Core/Transcoders.bin, the tables that Core/Transcoder.cs converts text with, from the source code of
# CRuby (its release archive, which has the generated enc/trans/*.c).
#
# usage: ruby tools/generate-transcoders.rb <ruby source> src/Boule.Runtime/Core/Transcoders.bin
#
# The file starts with the length of its index as 4 bytes, little-endian, and the index, which is text:
#   file <name> <offset after the index> <compressed length> <length of the byte array> <number of words> [<constant>=<word>...]
#   <source> <destination> <first table> <unit of input> <max input> <max output> <type> <function>...
# A line of the second kind belongs to the file above it, and "-" is an empty name. The order is that of CRuby's transdb.h, because the
# search for a path depends on it. Then come the compressed tables of each file: its byte array and its words, the lowest byte of all
# words first, then the second one, and so on, which compresses better.
require "zlib"

source, target = ARGV
TYPES = %w[asciicompat_converter asciicompat_decoder asciicompat_encoder]
# where the functions of iso2022.c and the like go on
CONSTANTS = %w[iso2022jp_decoder_jisx0208_rest iso2022jp_kddi_decoder_jisx0208_rest from_UTF_16BE_D8toDB_00toFF
               from_UTF_16LE_00toFF_D8toDB from_utf8_mac_nfc2]

# the macros of transcode_data.h
MACROS = {
  "NOMAP" => 0x01, "INVALID" => 0x07, "UNDEF" => 0x09, "ZERObt" => 0x0A, "FUNii" => 0x0B, "FUNsi" => 0x0D, "FUNio" => 0x0E,
  "FUNso" => 0x0F, "FUNsio" => 0x13
}
CALLS = {
  "WORDINDEX2INFO" => ->(i) { i << 2 },
  "o1" => ->(a) { a << 8 | 0x02 },
  "o2" => ->(a, b) { a << 8 | b << 16 | 0x03 },
  "o3" => ->(a, b, c) { a << 8 | b << 16 | c << 24 | 0x05 },
  "o4" => ->(a, b, c, d) { b << 8 | c << 16 | d << 24 | (a & 7) << 5 | 0x06 },
  "g4" => ->(a, b, c, d) { a << 8 | c << 16 | (b & 15) << 24 | (d & 15) << 28 | 0x12 },
  "funsio" => ->(diff) { (diff << 8 | 0x13) & 0xFFFFFFFF },
  "makeSTR1" => ->(i) { i << 6 | 0x11 },
  "makeSTR1LEN" => ->(length) { length - 4 },
}

# "0x12, o2(1,2), name" to numbers
def values(text, names)
  text.scan(/(\w+)(?:\(([^()]*)\))?/).map do |word, arguments|
    if arguments
      CALLS.fetch(word).call(*arguments.split(",").map { Integer(it.strip) })
    elsif word.match?(/\A\d/)
      Integer(word)
    else
      names[word] || MACROS.fetch(word)
    end
  end
end

files = Dir[File.join(source, "enc/trans/*.trans")].map { File.basename(it, ".trans") }
files = files.sort_by { |name| name.scan(/(\d+)|(\D+)/).flat_map { |n, a| a || [n.size, n.to_i] } }
index, tables = +"", "".b
files.each do |name|
  code = File.read(File.join(source, "enc/trans/#{name}.c")).gsub(%r{/\*.*?\*/}m, "")
  names = {}
  code.scan(/^#define (\w+) (?:(\d+)|(WORDINDEX2INFO|makeSTR1)\((\d+)\))$/) { names[$1] = $2 ? $2.to_i : CALLS[$3].call($4.to_i) }
  code.scan(/^#define (\w+) ([a-z]\w+)$/) { names[$1] = names[$2] if names[$2] }
  bytes, words = %w[byte word].map do |kind|
    size, body = code.match(/^#{name}_#{kind}_array\[(\d+)\] = \{\n(.*?)^\};/m).captures
    list = values(body.gsub(/^#define .*$/, ""), names)
    list.size == size.to_i or abort "#{name}: #{list.size} of #{size} #{kind}s"
    list
  end
  planes = (0..24).step(8).flat_map { |shift| words.map { it >> shift & 255 } }
  packed = Zlib::Deflate.new(9, -15).deflate((bytes + planes).pack("C*"), Zlib::FINISH)
  constants = CONSTANTS.filter_map { |c| " #{c}=#{names[c]}" if names[c] }.join
  index << "file #{name} #{tables.bytesize} #{packed.bytesize} #{bytes.size} #{words.size}#{constants}\n"
  tables << packed

  code.scan(/^static const rb_transcoder\s+\w+ = \{(.*?)\n\};/m) do |(body)|
    from, to, start, _, unit, input, output, type, _, _, _, *functions = body.sub("TRANSCODE_TABLE_INFO", "-").split(",").map(&:strip)
    functions = functions.reject { ["0", "NULL", ""].include?(it) || it.include?("reset") }.uniq
    from, to = [from, to].map { it.delete('"') }.map { it.empty? ? "-" : it }
    index << [from, to, names.fetch(start), unit, input, output, TYPES.index(type), *functions].join(" ") << "\n"
  end
end
File.binwrite(target, [index.bytesize].pack("V") + index + tables)
