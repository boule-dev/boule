# What the C extension of the ffi gem defines is in Foreign/. Here is what takes a block, so that a Fiber can yield from it.
Primitive.load_library "Ffi"
module FFI
  class MemoryPointer
    def initialize(size, count = 1, clear = nil)
      __initialize(size, count, clear)
      return unless block_given?
      begin
        yield self
      ensure
        __free
      end
    end
  end
  class Buffer
    def initialize(size, count = 1, clear = nil)
      __initialize(size, count, clear)
      yield self if block_given?
    end
    class << self
      alias alloc_in new
      alias alloc_out new
      alias alloc_inout new
      alias new_in new
      alias new_out new
      alias new_inout new
    end
  end
  class Struct
    class << self
      alias alloc_in new
      alias alloc_out new
      alias alloc_inout new
      alias new_in new
      alias new_out new
      alias new_inout new
    end
    class InlineArray
      include Enumerable
      def each
        size.times { |i| yield self[i] }
        self
      end
      def to_a = Array.new(size) { |i| self[i] }
    end
  end
end
