# frozen_string_literal: true

module Boule
  # The syntax tree and the tokens of a program, from the C library of Prism that Boule's compiler uses, too. It has nothing to
  # do with the library `prism`, of which a program can load any version. nodes.rb, which is generated, has the nodes.
  # `ripper`, error_highlight and syntax_suggest use it.
  module Syntax # :nodoc:
    # The code and where its lines begin. All offsets, columns and lengths are in bytes.
    class Source
      attr_reader :code, :start_line, :offsets

      def initialize(code)
        @code = code
      end

      # The parser finds out the encoding, and tells where the lines are.
      def complete(encoding, start_line, offsets)
        @code.force_encoding(encoding)
        @start_line = start_line
        @offsets = offsets
      end

      def encoding = @code.encoding
      def slice(offset, length) = @code.byteslice(offset, length)
      def lines = @code.lines
      def line(offset) = @start_line + index(offset)
      def column(offset) = offset - @offsets[index(offset)]

      private

      def index(offset) = (@offsets.bsearch_index { |start| start > offset } || @offsets.size) - 1
    end

    class Location
      attr_reader :source, :start_offset, :length

      def initialize(source, start_offset, length)
        @source = source
        @start_offset = start_offset
        @length = length
      end

      def end_offset = @start_offset + @length
      def slice = @source.slice(@start_offset, @length)
      def start_line = @source.line(@start_offset)
      def end_line = @source.line(end_offset)
      def start_column = @source.column(@start_offset)
      def end_column = @source.column(end_offset)
      def join(last) = Location.new(@source, @start_offset, last.end_offset - @start_offset)
      def copy(start_offset: @start_offset, length: @length) = Location.new(@source, start_offset, length)
      def chop = copy(length: [@length - 1, 0].max)

      # Up to the end of the next +string+ on the same line.
      def adjoin(string)
        rest = @source.slice(end_offset, @source.code.bytesize)[/.*/]
        index = rest.byteindex(string) or raise "Could not find #{string}"
        copy(length: @length + index + string.bytesize)
      end
    end

    class Node
      # The number of its class is read before.
      attr_reader :node_id, :location

      def initialize(loader, has_length = false)
        @node_id = loader.varuint
        @location = loader.location
        loader.skip(4) if has_length
        @flags = loader.varuint
      end

      def slice = @location.slice
      def script_lines = @location.source.lines
      def type = event.name.delete_prefix("visit_").to_sym
      def start_offset = @location.start_offset
      def end_offset = @location.end_offset

      # A copy of a call without its block.
      def without_block = dup.tap { |call| call.instance_variable_set(:@block, nil) }
    end

    Token = Struct.new(:type, :location, :state) do
      def value = location.slice
    end

    Comment = Struct.new(:location, :embdoc) do
      def slice = location.slice
    end

    # +key+ and +value+ are locations.
    MagicComment = Struct.new(:key, :value)

    # An error or a warning. The level of a warning that Ruby shows only with -w is 1, that of an error that is an ArgumentError, too, else 0.
    Message = Struct.new(:type, :message, :location, :level)

    # +value+ is the ProgramNode or the tokens.
    Result = Struct.new(:source, :value, :comments, :magic_comments, :data_loc, :errors, :warnings)

    # In C#: parse and lex, which return what Loader reads, and valid?.
    module Native; end

    # Ruby 4.0, see pm_options_version_t in Prism's options.h.
    VERSION = 3

    # The options as pm_options_read expects them: no name of the file, the line, the encoding, then nothing else but the version.
    def self.options(code, line)
      raise ArgumentError, "invalid source encoding" unless code.encoding.ascii_compatible?

      encoding = code.encoding.name.b
      [0, line, encoding.bytesize, encoding, 0, 0, VERSION, 0, 0, 0, 0, 0].pack("LlLA*C7L")
    end

    def self.parse(code, line = 1) = Loader.new(code, Native.parse(code, options(code, line))).tree
    def self.valid?(code) = Native.valid?(code, options(code, 1))
    def self.find(id, code) = Finder.new(id, code, Native.parse(code, options(code, 1))).found
    def self.lex(code, line = 1) = Loader.new(code, Native.lex(code, options(code, line))).tokens

    # Reads what the C library writes, see docs/serialization.md of Prism.
    class Loader
      # "PRISM", the version, and 0 as there are locations
      HEADER = "PRISM\x01\x08\x02\x00".b

      def initialize(code, bytes)
        @source = Source.new(code.dup)
        @bytes = bytes
        @position = 0
      end

      def tree
        raise "libprism is of another version than boule/syntax/nodes.rb" if read(HEADER.bytesize) != HEADER

        result = surroundings
        pool = uint32
        size = varuint
        code = @source.code
        # Some names are not in the program, or not in one piece. Those are at the end.
        @constants = @bytes.byteslice(pool, size * 8).unpack("L*").each_slice(2).map do |start, length|
          (start < 1 << 31 ? code.byteslice(start, length) : @bytes.byteslice(start - (1 << 31), length)).force_encoding(@source.encoding).to_sym
        end
        result.value = node
        result
      end

      def tokens
        all = []
        while (type = varuint) != 0
          all << Token.new(TOKENS[type], location, varuint)
        end
        result = surroundings
        result.value = all
        result
      end

      def skip(count)
        @position += count
      end

      def byte
        byte = @bytes.getbyte(@position)
        @position += 1
        byte
      end

      # 7 bits in each byte, the lowest first. All but the last have the highest bit set.
      def varuint
        number = byte
        return number if number < 128

        number -= 128
        shift = 7
        while (more = byte) >= 128
          number += (more - 128) << shift
          shift += 7
        end
        number + (more << shift)
      end

      def location = Location.new(@source, varuint, varuint)
      def optional_location = (location if byte != 0)
      def node = NODES[byte].new(self)
      def nodes = Array.new(varuint) { node }

      def optional_node
        type = byte
        NODES[type].new(self) if type != 0
      end

      def constant = @constants[varuint - 1]
      def constants = Array.new(varuint) { constant }

      def optional_constant
        index = varuint
        @constants[index - 1] if index != 0
      end

      # A part of the program, or a text of its own.
      def string = (byte == 1 ? @source.slice(varuint, varuint) : text)

      def integer
        negative = byte != 0
        value = 0
        varuint.times { |index| value |= varuint << (index * 32) }
        negative ? -value : value
      end

      def double = read(8).unpack1("D")

      private

      # All but the tree or the tokens.
      def surroundings
        encoding = Encoding.find(text(nil))
        line = varuint
        @source.complete(encoding, (line >> 1) ^ -(line & 1), Array.new(varuint) { varuint })
        result = Result.new(
          @source,
          nil,
          Array.new(varuint) { varuint.then { |kind| Comment.new(location, kind == 1) } },
          Array.new(varuint) { MagicComment.new(location, location) },
          optional_location,
          messages,
          messages
        )
        result.errors.each { |error| raise ArgumentError, encoding_error(error.location) if error.level == 1 && error.location.length > 0 }
        result
      end

      def encoding_error(location)
        column = location.start_column
        line = @source.code.byteslice(location.start_offset - column..).b[/.*/].force_encoding("UTF-8").scrub
        "unknown encoding name: #{location.slice}\n#{line}\n#{" " * column}^#{"~" * (location.length - 1)}"
      end

      def messages = Array.new(varuint) { Message.new(MESSAGES[varuint], text, location, byte) }
      def text(encoding = @source.encoding) = read(varuint).then { |text| encoding ? text.force_encoding(encoding) : text }
      def uint32 = read(4).unpack1("L")

      def read(count)
        @position += count
        @bytes.byteslice(@position - count, count)
      end
    end

    # Finds the node with a number.
    class Finder < Loader
      def initialize(id, code, bytes)
        super(code, bytes)
        @id = id
      end

      def found
        tree
        @found
      end

      def node = noted(super)
      def optional_node = noted(super)

      private

      def noted(node)
        @found = node if node && node.node_id == @id
        node
      end
    end
  end
  Primitive.load_library "Ripper"
end

require_relative "syntax/nodes"
