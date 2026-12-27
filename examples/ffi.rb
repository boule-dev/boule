# Calls C libraries without a line of C.
require "ffi"

module C
  extend FFI::Library
  # Windows has other names for some functions, and snprintf only in its older C library
  windows = FFI::Platform.windows?
  ffi_lib windows ? "msvcrt" : FFI::Library::LIBC

  attach_function :strlen, [:string], :size_t
  attach_function :snprintf, windows ? :_snprintf : :snprintf, [:pointer, :size_t, :string, :varargs], :int

  # a C function that calls a block
  callback :compare, [:pointer, :pointer], :int
  attach_function :qsort, [:pointer, :size_t, :size_t, :compare], :void

  # a struct that C returns
  class Division < FFI::Struct
    layout :quotient, :int, :remainder, :int
  end
  attach_function :div, [:int, :int], Division.by_value

  attach_function :open, windows ? :_open : :open, [:string, :int], :int
end

puts C.strlen("hello")

buffer = FFI::MemoryPointer.new(:char, 64)
C.snprintf(buffer, buffer.size, "%s has %d legs and weighs %.1f kg", :string, "The cat", :int, 4, :double, 4.2)
puts buffer.read_string

numbers = FFI::MemoryPointer.new(:int, 5).write_array_of_int([3, 1, 5, 2, 4])
C.qsort(numbers, 5, 4) { |a, b| b.read_int <=> a.read_int }
p numbers.read_array_of_int(5)

result = C.div(17, 5)
puts "17 = 5 * #{result[:quotient]} + #{result[:remainder]}"

# an error in a block that C calls arrives here
begin
  C.qsort(numbers, 5, 4) { raise "stop sorting" }
rescue => e
  puts "rescued: #{e.message}"
end

C.open("no-such-file", 0)
puts SystemCallError.new("open", FFI.errno).message
