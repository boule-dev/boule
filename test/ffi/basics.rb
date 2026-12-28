# Checks FFI with nothing but the C library, on Boule or on CRuby with the ffi gem. Prints what is wrong and exits with 1.
require "ffi"

module C
  extend FFI::Library
  WINDOWS = FFI::Platform.windows?
  ffi_lib WINDOWS ? "msvcrt" : FFI::Library::LIBC
  attach_function :abs, [:int], :int
  attach_function :strlen, [:string], :size_t
  attach_function :strtod, [:string, :pointer], :double
  attach_function :memcpy, [:pointer, :pointer, :size_t], :pointer
  attach_function :snprintf, WINDOWS ? :_snprintf : :snprintf, [:pointer, :size_t, :string, :varargs], :int
  attach_function :open, WINDOWS ? :_open : :open, [:string, :int], :int
  attach_function :usleep, [:uint], :int unless WINDOWS
  callback :compare, [:pointer, :pointer], :int
  attach_function :qsort, [:pointer, :size_t, :size_t, :compare], :void
  attach_variable :environ, WINDOWS ? :_environ : :environ, :pointer
  class Div < FFI::Struct
    layout :quot, :int, :rem, :int
  end
  attach_function :div, [:int, :int], Div.by_value
  class Tm < FFI::Struct
    layout :sec, :int, :min, :int, :hour, :int, :mday, :int, :mon, :int, :year, :int, :wday, :int, :yday, :int, :isdst, :int,
           :gmtoff, :long, :zone, :pointer
  end
  attach_function :gmtime_r, [:pointer, Tm.by_ref], :pointer unless WINDOWS
end

$failed = 0
def check(what, expected)
  got = begin
    yield
  rescue Exception => e
    "#{e.class}: #{e.message}"
  end
  return if got == expected
  $failed += 1
  puts "FAIL #{what}: expected #{expected.inspect}, got #{got.inspect}"
end

def ints(*n) = FFI::MemoryPointer.new(:int, n.size).write_array_of_int(n)
def sort(memory, count, &block) = C.qsort(memory, count, 4, block)
BY_VALUE = proc { |a, b| a.read_int <=> b.read_int }

check("a number", 5) { C.abs(-5) }
check("a number that is too big", "RangeError") { C.abs(2**70) rescue $!.class.name }
check("too few arguments", "ArgumentError") { C.abs rescue $!.class.name }
check("a string", 5) { C.strlen("hello") }
check("a string with a zero byte", "ArgumentError: string contains null byte") { C.strlen("a\0b") }
check("a float, and memory that C writes", [1.5, "x"]) do
  rest = FFI::MemoryPointer.new(:pointer)
  [C.strtod("1.5x", rest), rest.read_pointer.read_string]
end
check("C writes into a String", "abc") { s = "..."; C.memcpy(s, "abc", 3); s }
check("another String with the same bytes stays", "...") { s = "..." * 1; t = s.dup; C.memcpy(s, "abc", 3); t }
check("variable arguments", "1 2.50 x -9000000000") do
  to = FFI::MemoryPointer.new(64)
  C.snprintf(to, 64, "%d %.2f %s %lld", :int, 1, :double, 2.5, :string, "x", :long_long, -9_000_000_000)
  to.read_string
end
check("variable arguments of every size, more than there are registers", "-1 255 -3 4000000000 5 -6 7 8 0.5 9 1.25 y 10") do
  to = FFI::MemoryPointer.new(128)
  C.snprintf(to, 128, "%d %d %d %u %d %d %d %d %.1f %d %.2f %s %d", :char, -1, :uchar, 255, :short, -3, :uint, 4_000_000_000, :int, 5, :int, -6,
             :int, 7, :int, 8, :float, 0.5, :int, 9, :double, 1.25, :string, "y", :int, 10)
  to.read_string
end
check("no variable arguments", "plain") { to = FFI::MemoryPointer.new(64); C.snprintf(to, 64, "plain"); to.read_string }
check("a struct by value", [3, 2]) { d = C.div(17, 5); [d[:quot], d[:rem]] }
C::WINDOWS || check("a struct by reference", [2009, 2, 13]) do
  at = FFI::MemoryPointer.new(:long).write_long(1_234_567_890)
  tm = C::Tm.new
  C.gmtime_r(at, tm)
  [tm[:year] + 1900, tm[:mon] + 1, tm[:mday]]
end
check("a variable", false) { C.environ.null? }
check("errno", Errno::ENOENT::Errno) { C.open("does-not-exist", 0); FFI.errno }
check("errno of another thread", Errno::ENOENT::Errno) do
  C.open("does-not-exist", 0)
  Thread.new { FFI.errno = 1 }.join
  FFI.errno
end
check("memory out of bounds", "IndexError") { ints(1).get_int(4) rescue $!.class.name }
check("NULL", "FFI::NullPointerError") { FFI::Pointer::NULL.read_int rescue $!.class.name }

check("a callback", [1, 2, 3, 4]) { m = ints(3, 1, 4, 2); sort(m, 4, &BY_VALUE); m.read_array_of_int(4) }
check("raise in a callback", "RuntimeError: boom") { sort(ints(2, 1, 3), 3) { raise "boom" } }
check("break in a callback", :out) { C.qsort(ints(2, 1, 3), 3, 4) { break :out } }
check("throw in a callback", 7) { catch(:x) { sort(ints(2, 1, 3), 3) { throw :x, 7 } } }
check("the next call after an error", 5) { C.abs(-5) }
check("a function made of a block", 42) { FFI::Function.new(:int, [:int]) { |n| n * 2 }.call(21) }
check("a callback that returns true or false for a number", [1, 0]) { [true, false].map { |x| FFI::Function.new(:int, []) { x }.call } } if RUBY_ENGINE == "boule"
check("a callback that returns too much", "RangeError") { FFI::Function.new(:int, []) { 2**31 }.call rescue $!.class.name }

# C passes a struct of one pointer like the pointer
class Picky < FFI::Struct
  layout :at, :pointer
  def initialize(*)
    super
    C.abs(-1)
    raise "no" if $picky
  end
end
module C
  callback :compare_structs, [Picky.by_value, Picky.by_value], :int
  attach_function :sort_structs, :qsort, [:pointer, :size_t, :size_t, :compare_structs], :void
end
check("a callback that takes structs", [1, 2, 3]) do
  m = ints(3, 1, 2)
  C.sort_structs(m, 3, 4) { |a, b| a[:at].read_int <=> b[:at].read_int }
  m.read_array_of_int(3)
end
check("raise in a callback that takes structs", "RuntimeError: boom") { C.sort_structs(ints(3, 1, 2), 3, 4) { raise "boom" } }
check("raise in the initialize of a struct for a callback", "RuntimeError: no") do
  $picky = true
  C.sort_structs(ints(3, 1, 2), 3, 4) { 0 }
ensure
  $picky = false
end

# C has only the memory of these. The objects have to live until C returns.
class Wrapped
  extend FFI::DataConverter
  native_type :pointer
  attr_reader :memory
  def initialize
    @memory = ints(2, 1)
    ObjectSpace.define_finalizer(self, Wrapped.gone)
  end
  def self.gone = proc { $gone += 1 }
  def self.to_native(value, _) = value.memory
end
module C
  attach_function :sort_wrapped, :qsort, [Wrapped, :size_t, :size_t, :compare], :void
end
check("an argument lives until C returns", 0) do
  $gone = 0
  during = 0
  C.sort_wrapped(Wrapped.new, 2, 4, proc { 10.times { GC.start; sleep 0.01 }; during = $gone; 0 })
  during
end
check("a call inside a Fiber", [[1, 2], :end]) do
  f = Fiber.new { m = ints(2, 1); sort(m, 2, &BY_VALUE); Fiber.yield m.read_array_of_int(2); :end }
  [f.resume, f.resume]
end
check("callbacks from several threads", [[1, 2, 3, 4]]) do
  4.times.map { Thread.new { 500.times.map { m = ints(3, 1, 4, 2); sort(m, 4, &BY_VALUE); m.read_array_of_int(4) }.uniq } }.flat_map(&:value).uniq
end
C::WINDOWS || check("other threads run during a call", true) do
  count = 0
  sleeping = Thread.new { C.usleep(200_000) }
  count += 1 while sleeping.alive?
  count > 1
end
check("strings and memory while the garbage collector runs", 50_000) do
  collector = Thread.new { 20.times { GC.start; Thread.pass } }
  right = (0...50_000).count { |i| C.strlen("x" * (i % 50)) == i % 50 && ints(i).read_int == i }
  collector.join
  right
end
C::WINDOWS || check("memory that nobody frees", true) do
  5_000.times { FFI::MemoryPointer.new(1_000_000) }
  600_000.times { FFI::MemoryPointer.new(4_000) }
  `ps -o rss= -p #{$$}`.to_i < 1_500_000
end

puts($failed == 0 ? "FFI basics: all right" : "FFI basics: #{$failed} wrong")
exit 1 if $failed > 0
