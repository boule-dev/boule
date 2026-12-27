# Compressing data, and reading and writing gzip files.
require "zlib"
require "stringio"

text = "To be, or not to be, that is the question. " * 100
small = Zlib.deflate(text)
puts "#{text.bytesize} bytes become #{small.bytesize}"
puts Zlib.inflate(small) == text

# a gzip file, line by line
path = "example-#{Process.pid}.txt.gz"
Zlib::GzipWriter.open(path) do |gz|
  gz.orig_name = "example.txt"
  gz.mtime = Time.utc(2026, 1, 1)
  gz.puts "first line", "second line", "日本語"
end
Zlib::GzipReader.open(path) do |gz|
  puts "#{gz.orig_name}, #{gz.mtime.utc}"
  gz.each_line.with_index(1) { |line, i| puts "#{i}: #{line}" }
end
File.delete(path)

# in memory
packed = Zlib.gzip("hello", level: Zlib::BEST_COMPRESSION)
puts Zlib.gunzip(packed)

# piece by piece, for data that does not fit into memory
deflate = Zlib::Deflate.new
out = StringIO.new("".b)
1000.times { |i| out << deflate.deflate("row #{i}\n") }
out << deflate.finish
deflate.close
inflate = Zlib::Inflate.new
rows = 0
out.string.each_char.each_slice(500) { |part| rows += inflate.inflate(part.join).count("\n") }
puts "#{rows} rows, finished: #{inflate.finished?}"

# damaged data is noticed
begin
  Zlib.gunzip(packed.sub("\x1F".b, "x".b))
rescue Zlib::Error => e
  puts "#{e.class}: #{e.message}"
end
puts Zlib.crc32("hello").to_s(16), Zlib.adler32("hello").to_s(16)
