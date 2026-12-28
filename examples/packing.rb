# Binary data with Array#pack and String#unpack, also with addresses for C functions
require "fiddle"

header = ["PNG", 1, 640, 480].pack("a4 C n2")
p header, header.unpack("a4 C n2")
p header.unpack("@5 n X2 n") # goes to byte 5, and two bytes back again
p ["4a", "b2"].pack("H2 h2").bytes

# p puts the address of a string there: here two pointers in a row, which is a char *[2] in C
words = %w[first second].pack("p2")
first, second = words.unpack("J2")
strlen = Fiddle::Function.new(Fiddle::Handle::DEFAULT["strlen"], [Fiddle::TYPE_VOIDP], Fiddle::TYPE_SIZE_T)
p strlen.call(first), strlen.call(second)
p words.unpack("p2")

begin
  [1234].pack("J").unpack("p") # not an address from pack
rescue ArgumentError => e
  puts e.message
end

p "secret".crypt("ab")
