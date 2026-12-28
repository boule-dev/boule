# Zlib is in Zlib.cs and GzipFile.cs. Here are the classes and constants, and what takes a block, so that a Fiber can yield from it.
module Zlib
  # that of the gem in use, if there is one. A newer one than 3.2.3 changes what the C# does
  gem = Gem.loaded_specs["zlib"] if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  VERSION = gem ? gem.version.to_s.dup : +"3.2.3" # not frozen, as in CRuby

  class Error < StandardError; end
  class StreamEnd < Error; end
  class NeedDict < Error; end
  class DataError < Error; end
  class StreamError < Error; end
  class MemError < Error; end
  class BufError < Error; end
  class VersionError < Error; end
  class InProgressError < Error; end

  BINARY = 0
  ASCII = 1
  TEXT = 1
  UNKNOWN = 2

  NO_COMPRESSION = 0
  BEST_SPEED = 1
  BEST_COMPRESSION = 9
  DEFAULT_COMPRESSION = -1

  FILTERED = 1
  HUFFMAN_ONLY = 2
  RLE = 3
  FIXED = 4
  DEFAULT_STRATEGY = 0

  MAX_WBITS = 15
  DEF_MEM_LEVEL = 8
  MAX_MEM_LEVEL = 9

  NO_FLUSH = 0
  SYNC_FLUSH = 2
  FULL_FLUSH = 3
  FINISH = 4

  OS_MSDOS = 0
  OS_AMIGA = 1
  OS_VMS = 2
  OS_UNIX = 3
  OS_VMCMS = 4
  OS_ATARI = 5
  OS_OS2 = 6
  OS_MACOS = 7
  OS_ZSYSTEM = 8
  OS_CPM = 9
  OS_TOPS20 = 10
  OS_WIN32 = 11
  OS_QDOS = 12
  OS_RISCOS = 13
  OS_UNKNOWN = 255
  OS_CODE = OS_UNIX

  class ZStream; end
  class Deflate < ZStream; end
  class Inflate < ZStream; end
  class GzipFile
    class Error < Zlib::Error
      attr_reader :input

      def inspect
        input = @input
        input.nil? ? super : "#{super.chop}, input=#{input.inspect}>"
      end
    end
    class NoFooter < Error; end
    class CRCError < Error; end
    class LengthError < Error; end
  end
  class GzipWriter < GzipFile; end
  class GzipReader < GzipFile
    include Enumerable
  end
end

Primitive.load_library "Zlib"

module Zlib
  def self.deflate(source, level = nil, &block) = Deflate.deflate(source, level, &block)
  def self.inflate(source, &block) = Inflate.inflate(source, &block)

  if VERSION != "3.2.3"
    singleton_class.alias_method :dump, :deflate
    singleton_class.alias_method :load, :inflate
  end

  class ZStream
    def finish(&block) = block ? __each_part("", FINISH, &block) : __run("", FINISH)

    def flush_next_out
      return __take unless block_given?
      yield __take if finished?
      nil
    end

    # Runs and yields each 16384 bytes of the result, and the rest once the stream has ended.
    private def __each_part(source, flush, ends = true)
      unless source && source.empty? && flush == NO_FLUSH
        __start(source, flush)
        begin
          while part = __next
            yield part
          end
        ensure
          __stop
        end
      end
      yield __take if ends && finished?
      nil
    end
  end

  class Deflate
    def self.deflate(source, level = nil)
      return __deflate(source, level) unless block_given?
      stream = Deflate.new(level)
      begin
        stream.send(:__each_part, String.try_convert(source) || source, FINISH) { |part| yield part }
      ensure
        stream.close
      end
    end

    def deflate(source, flush = NO_FLUSH, &block)
      __lock.synchronize { block ? __each_part(source, flush || NO_FLUSH, &block) : __run(source, flush) }
    end

    def flush(flush = SYNC_FLUSH, &block)
      flush = SYNC_FLUSH if flush.nil?
      block ? __each_part("", flush, &block) : __run("", flush)
    end

    def params(level, strategy)
      first = true
      while part = __params(level, strategy, first, block_given?)
        first = false
        begin
          yield part
        ensure
          __end_part
        end
      end
    end
  end

  class Inflate
    def self.inflate(source)
      return __inflate(source) unless block_given?
      stream = Inflate.new
      begin
        stream.send(:__each_part, source, SYNC_FLUSH, false) { |part| yield part }
        stream.send(:__each_part, "", FINISH) { |part| yield part }
      ensure
        stream.close
      end
    end

    def inflate(*args, **options)
      __lock.synchronize do
        next __inflate(*args, **options) unless block_given?
        source = __inflate_parts(*args, **options)
        if !finished?
          __each_part(source, SYNC_FLUSH) { |part| yield part } unless source == "" && !__waits?
          __pass_input
        elsif source
          self << source
          next "".b unless __gives_rest?
          yield __take
        else
          yield __take
        end
        nil
      end
    end
  end

  class GzipFile
    def self.wrap(...)
      gz = new(...)
      return gz unless block_given?
      gz.send(:__yield) { |file| yield file }
    end

    private_class_method def self.__open(mode, path, *args, **options)
      io = File.open(path, mode)
      begin
        new(io, *args, **options)
      rescue Exception
        io.close
        raise
      end
    end

    private def __yield
      yield self
    ensure
      __close
    end
  end

  class GzipWriter
    def self.open(path, *args, **options)
      gz = __open("wb", path, *args, **options)
      return gz unless block_given?
      gz.send(:__yield) { |file| yield file }
    end
  end

  class GzipReader
    def self.open(path, *args, **options)
      gz = __open("rb", path, *args, **options)
      return gz unless block_given?
      gz.send(:__yield) { |file| yield file }
    end

    def self.zcat(io, options = {})
      text = "".b unless block_given?
      begin
        gz = new(io, **options)
        if text
          text << gz.__read_all.b
        else
          gz.each { |line| yield line }
        end
        gz.read
        position = io.pos
        unused = gz.unused
        gz.finish
        io.pos = position -= unused.length if unused
      end while position < io.size
      text
    end

    def each(*args)
      return to_enum(:each, *args) unless block_given?
      __check_limit(*args)
      while line = __gets(*args)
        yield line
      end
      self
    end

    alias each_line each

    def each_byte
      return to_enum(:each_byte) unless block_given?
      while byte = getbyte
        yield byte
      end
      nil
    end

    def each_char
      return to_enum(:each_char) unless block_given?
      while char = getc
        yield char
      end
      nil
    end
  end
end
