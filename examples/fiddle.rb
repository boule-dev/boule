# Fiddle calls C libraries as well. It is part of Ruby and closer to C than ffi. Linux and macOS only so far.
require "fiddle/import"

MAC = RUBY_PLATFORM.include?("darwin")

module C
  extend Fiddle::Importer
  dlload MAC ? "libSystem.B.dylib" : "libc.so.6"
  extern "size_t strlen(const char *)"
  extern "void *gmtime_r(const long *, void *)"
  extern "void qsort(void *, size_t, size_t, void *)"

  Time = struct ["int sec", "int minute", "int hour", "int day", "int month", "int year", "int rest[8]"]
end

puts C.strlen("hello")

time = C::Time.malloc(Fiddle::RUBY_FREE)
C.gmtime_r([1_234_567_890].pack("l!"), time)
puts "%d-%02d-%02d %02d:%02d:%02d" % [time.year + 1900, time.month + 1, time.day, time.hour, time.minute, time.sec]

# a block that C calls
compare = Fiddle::Closure::BlockCaller.new(Fiddle::TYPE_INT, [Fiddle::TYPE_VOIDP, Fiddle::TYPE_VOIDP]) do |a, b|
  a[0, 4].unpack1("l") <=> b[0, 4].unpack1("l")
end
numbers = [3, 1, 5, 2, 4].pack("l*")
C.qsort(numbers, 5, 4, compare)
p numbers.unpack("l*")

# without a header line
cos = Fiddle::Function.new(Fiddle.dlopen(MAC ? "libSystem.B.dylib" : "libm.so.6")["cos"], [Fiddle::TYPE_DOUBLE], Fiddle::TYPE_DOUBLE)
puts cos.call(0.0)
