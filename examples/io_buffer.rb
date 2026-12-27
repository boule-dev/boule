# IO::Buffer: a block of memory, for binary formats and files without a String for each piece.
Warning[:experimental] = false # CRuby and Boule both warn once that the class may still change

# numbers of a fixed size: a small letter is little endian, a capital one big endian (as in network protocols)
header = IO::Buffer.new(12)
header.set_values([:U16, :U16, :U32, :f32], 0, [0xCAFE, 1, 5000, 1.5])
puts header.hexdump
p header.get_value(:U16, 0).to_s(16), header.get_values([:U32, :f32], 4)

# a slice shows a part of the same memory
body = header.slice(4, 4)
body.set_value(:U32, 0, 7)
p header.get_value(:U32, 4)

# a String without a copy; the block may change it
text = +"hello world"
IO::Buffer.for(text) { |buffer| buffer.set_string("J", 0) }
puts text

# hiding the text of a WebSocket message with a mask of four bytes, and showing it again
masked = IO::Buffer.for("secret message") ^ IO::Buffer.for("\x12\x34\x56\x78".b)
p masked.get_string
puts masked.xor!(IO::Buffer.for("\x12\x34\x56\x78".b)).get_string

# a file as memory: what is written there is in the file
path = "/tmp/boule_io_buffer_#{Process.pid}"
File.write(path, "status: waiting\n" * 3)
File.open(path, "r+") do |file|
  map = IO::Buffer.map(file)
  map.set_string("done   ", 8)
  puts map.get_string(0, 32)
  map.free
end
puts File.readlines(path).first

# reading into memory that is there already
File.open(path) do |file|
  chunk = IO::Buffer.new(8)
  sum = n = 0
  sum += chunk.values(:U8, 0, n).sum while (n = chunk.read(file, 1)) > 0 # 0 at the end, a negative error number if it fails
  p sum
end
File.delete(path)
