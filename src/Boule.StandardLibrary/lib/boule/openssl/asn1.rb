# OpenSSL::ASN1: reading and writing DER, and reading BER. Follows ossl_asn1.c.
module OpenSSL
  module ASN1
    class ASN1Error < OpenSSLError; end

    UNIVERSAL_TAG_NAME = %w[
      EOC BOOLEAN INTEGER BIT_STRING OCTET_STRING NULL OBJECT OBJECT_DESCRIPTOR EXTERNAL REAL ENUMERATED EMBEDDED_PDV UTF8STRING RELATIVE_OID
      [UNIVERSAL\ 14] [UNIVERSAL\ 15] SEQUENCE SET NUMERICSTRING PRINTABLESTRING T61STRING VIDEOTEXSTRING IA5STRING UTCTIME GENERALIZEDTIME
      GRAPHICSTRING ISO64STRING GENERALSTRING UNIVERSALSTRING CHARACTER_STRING BMPSTRING
    ]
    UNIVERSAL_TAG_NAME.each_with_index { |name, tag| const_set(name, tag) unless name.start_with?("[") }

    TAG_CLASSES = { UNIVERSAL: 0, APPLICATION: 0x40, CONTEXT_SPECIFIC: 0x80, PRIVATE: 0xc0 }.freeze
    private_constant :TAG_CLASSES

    class ASN1Data
      attr_accessor :value, :tag, :tag_class, :indefinite_length
      alias infinite_length indefinite_length
      alias infinite_length= indefinite_length=

      def initialize(value, tag, tag_class)
        raise ASN1Error, "invalid tag class" unless Symbol === tag_class
        @tag, @value, @tag_class, @indefinite_length = tag, value, tag_class, false
        self
      end

      def to_der
        return __constructed if Array === @value
        raise ASN1Error, "indefinite length form cannot be used with primitive encoding" if @indefinite_length
        __encode(Native.text(@value), false)
      end

      private

      # The tag number that the class stands for, or nil
      def __default_tag = nil

      def __constructed
        body = "".b
        items = Array(@value)
        items.each_with_index do |item, i|
          if @indefinite_length && EndOfContent === item
            raise ASN1Error, "illegal EOC octets in value" if i != items.size - 1
            break
          end
          body << Native.der(item).b
        end
        __encode(body, true)
      end

      def __encode(body, constructed)
        raise ASN1Error, "tag number not specified" if @tag.nil?
        tag_class = @tag_class.nil? ? 0 : TAG_CLASSES[@tag_class] || raise(ASN1Error, "invalid tag class")
        long = constructed && @indefinite_length
        body = body.b
        if @tagging == :EXPLICIT
          inner = __default_tag or raise ASN1Error, "explicit tagging of unknown tag"
          body = Native.header(0, inner, constructed, long ? nil : body.bytesize) << body << (long ? "\0\0" : "")
          constructed = true
        end
        Native.header(tag_class, Native.int(@tag), constructed, long ? nil : body.bytesize) << body << (long ? "\0\0" : "")
      end
    end

    # What Primitive and Constructive share
    module Tagging
      def initialize(value, tag = (alone = true; nil), tagging = nil, tag_class = nil)
        if __default_tag && alone
          tag, tag_class = __default_tag, :UNIVERSAL
        else
          raise ASN1Error, "must specify tag number" if tag.nil?
          raise ASN1Error, "invalid tagging method" unless tagging.nil? || Symbol === tagging
          tag_class = tagging.nil? ? :UNIVERSAL : :CONTEXT_SPECIFIC if tag_class.nil?
          raise ASN1Error, "invalid tag class" unless Symbol === tag_class
        end
        @tag, @value, @tagging, @tag_class, @indefinite_length = tag, value, tagging, tag_class, false
        self
      end
    end
    private_constant :Tagging

    class Primitive < ASN1Data
      include Tagging
      attr_accessor :tagging

      def to_der = __encode(__default_tag ? __body : Native.text(@value), false)

      private

      def __body = Native.text(@value)
    end

    class Constructive < ASN1Data
      include Tagging
      include Enumerable
      attr_accessor :tagging

      def to_der = __constructed

      def each(&)
        @value.each(&)
        self
      end
    end

    {
      Boolean: 1, Integer: 2, BitString: 3, OctetString: 4, Null: 5, ObjectId: 6, Enumerated: 10, UTF8String: 12, NumericString: 18, PrintableString: 19,
      T61String: 20, VideotexString: 21, IA5String: 22, UTCTime: 23, GeneralizedTime: 24, GraphicString: 25, ISO64String: 26, GeneralString: 27,
      UniversalString: 28, BMPString: 30
    }.each do |name, tag|
      const_set(name, Class.new(ASN1::Primitive) { define_method(:__default_tag) { tag }; private :__default_tag })
    end
    class Sequence < Constructive
      private def __default_tag = SEQUENCE
    end
    class Set < Constructive
      private def __default_tag = SET
    end

    class EndOfContent < ASN1Data
      def initialize = super("", 0, :UNIVERSAL)
      def to_der = "\0\0".b
    end

    class Boolean
      private def __body
        raise TypeError, "Can't convert nil into Boolean" if @value.nil?
        (@value ? "\xff" : "\0").b
      end
    end

    class Integer
      private def __body
        raise TypeError, "Can't convert nil into Integer" if @value.nil?
        Native.integer(Native.number(@value))
      end
    end

    class Enumerated
      private def __body
        raise TypeError, "Can't convert nil into Integer" if @value.nil?
        Native.integer(Native.number(@value))
      end
    end

    class BitString
      attr_accessor :unused_bits

      def initialize(...)
        super
        @unused_bits = 0
        self
      end

      private def __body
        unused = Native.int(@unused_bits)
        raise ASN1Error, "unused_bits for a bitstring value must be in the range 0 to 7" unless unused.between?(0, 7)
        text = Native.text(@value).b
        text.setbyte(-1, text.getbyte(-1) & (0xff << unused)) if unused > 0 && !text.empty?
        [unused].pack("C") << text
      end
    end

    class Null
      private def __body = @value.nil? ? "".b : raise(ASN1Error, "nil expected")
    end

    class ObjectId
      def self.register(oid, short, long)
        Native.object_body(Native.text(oid))
        Native.register_object(oid, Native.text(short), Native.text(long))
        true
      end

      def sn = Native.object(Native.text(@value))&.at(1)&.dup
      def ln = Native.object(Native.text(@value))&.at(2)&.dup
      alias short_name sn
      alias long_name ln
      def oid = Native.oid(Native.text(@value)).dup
      def ==(other) = ObjectId === other && oid == other.oid

      private def __body = Native.object_body(Native.oid(Native.text(@value)))
    end

    class UTCTime
      private def __body
        time = Time.at(Kernel.Integer(@value)).utc
        raise ASN1Error, "invalid time" unless time.year.between?(1950, 2049)
        time.strftime("%y%m%d%H%M%SZ").b
      end
    end

    class GeneralizedTime
      private def __body = Time.at(Kernel.Integer(@value)).utc.strftime("%Y%m%d%H%M%SZ").b
    end

    CLASSES = [
      EndOfContent, Boolean, Integer, BitString, OctetString, Null, ObjectId, nil, nil, nil, Enumerated, nil, UTF8String, nil, nil, nil, Sequence, Set,
      NumericString, PrintableString, T61String, VideotexString, IA5String, UTCTime, GeneralizedTime, GraphicString, ISO64String, GeneralString,
      UniversalString, nil, BMPString
    ].freeze
    private_constant :CLASSES

    # Reads one text. Positions are counted from its start.
    class Reader
      # Deeper than any real data, and not so deep that the stack ends
      DEEPEST = 1000

      def initialize(text, block)
        @text, @block = text, block
        self
      end

      # The object at a position, and where it ends
      def read(at, limit, depth = 0)
        raise ASN1Error, "nested too deeply" if depth > DEEPEST
        start = at
        first, at = byte(at, limit)
        constructed = first & 0x20 != 0
        tag_class = TAG_CLASSES.key(first & 0xc0)
        tag = first & 0x1f
        if tag == 0x1f
          tag = 0
          begin
            more, at = byte(at, limit)
            tag = tag << 7 | more & 0x7f
            raise ASN1Error, "too long" if tag > 0x7fffffff
          end while more >= 0x80
        end
        length, at = byte(at, limit)
        if length == 0x80
          raise ASN1Error, "indefinite length for primitive value" unless constructed
          endless, length = true, 0
        elsif length > 0x80
          count = length & 0x7f
          raise ASN1Error, "too long" if at + count > limit || count > 126
          length = @text.byteslice(at, count).unpack1("H*").to_i(16)
          at += count
        end
        raise ASN1Error, length > limit - at ? "too long" : "value is too short" if length > limit - at
        @block&.call([depth, start, at - start, length, constructed, tag_class, tag])
        return primitive(tag, tag_class, at, length) unless constructed

        items = []
        stop = endless ? limit : at + length
        while at < stop
          item, at = read(at, stop, depth + 1)
          ended = endless && EndOfContent === item
          break if ended
          items << item
        end
        raise ASN1Error, "EOC missing in indefinite length encoding" if endless && !ended
        made =
          if tag_class != :UNIVERSAL then ASN1Data.new(items, tag, tag_class)
          else ([SEQUENCE, SET].include?(tag) ? CLASSES[tag] : Constructive).new(items, tag, nil, tag_class)
          end
        made.indefinite_length = !!endless
        [made, at]
      end

      private

      def byte(at, limit) = at < limit ? [@text.getbyte(at), at + 1] : raise(ASN1Error, "too long")

      def primitive(tag, tag_class, at, length)
        body, stop = @text.byteslice(at, length), at + length
        kind = CLASSES[tag] if tag_class == :UNIVERSAL
        return [ASN1Data.new(body, tag, tag_class), stop] unless kind
        if kind == EndOfContent
          raise ASN1Error, "invalid end of content" if length > 0
          return [EndOfContent.new, stop]
        end
        value =
          case tag
          when BOOLEAN
            raise ASN1Error, "invalid length for BOOLEAN" if length != 1
            body != "\0".b
          when INTEGER, ENUMERATED then BN.new(Native.integer_of(body))
          when BIT_STRING
            unused = body.getbyte(0) or raise ASN1Error, "d2i_ASN1_BIT_STRING: string too short"
            raise ASN1Error, "d2i_ASN1_BIT_STRING: invalid bit string bits left" if unused > 7
            bits = body.byteslice(1..)
            bits.setbyte(-1, bits.getbyte(-1) & (0xff << unused) & 0xff) unless bits.empty?
            bits
          when NULL then length == 0 ? nil : raise(ASN1Error, "null is wrong length")
          when OBJECT
            oid = Native.oid_of(body)
            Native.object(oid)&.at(1)&.dup || oid
          when UTCTIME, GENERALIZEDTIME then Native.time_of(body, tag == UTCTIME)
          else body
          end
        made = kind.new(value, tag, nil, tag_class)
        made.unused_bits = bits.empty? ? 0 : unused if tag == BIT_STRING
        [made, stop]
      end
    end
    private_constant :Reader

    module_function

    def decode(der)
      text = Native.der(der).b
      made, stop = Reader.new(text, nil).read(0, text.bytesize)
      Native.whole(text, stop)
      made
    end

    def decode_all(der)
      text = Native.der(der).b
      reader, at, all = Reader.new(text, nil), 0, []
      while at < text.bytesize
        made, at = reader.read(at, text.bytesize)
        all << made
      end
      all
    end

    def traverse(der, &block)
      text = Native.der(der).b
      raise LocalJumpError, "no block given (yield)" unless block
      _, stop = Reader.new(text, block).read(0, text.bytesize)
      Native.whole(text, stop)
      nil
    end

    [*CLASSES.compact].each do |kind|
      define_method(kind.name[/\w+\z/]) { |*arguments| kind.new(*arguments) }
      module_function kind.name[/\w+\z/]
    end
  end

  class << Native
    # In a module that has a Primitive of its own
    def text(object) = Primitive.str(object)
    def int(object) = Primitive.int(object)

    # The DER of an object of this library, or what was given
    def der(object) = Primitive.str(object.respond_to?(:to_der) ? object.to_der : object)

    def whole(text, stop)
      return if stop == text.bytesize
      raise ASN1::ASN1Error, "Type mismatch. Total bytes read: #{stop} Bytes available: #{text.bytesize} Offset: #{stop}"
    end

    # What stands before the content. A length of nil: until an end mark
    def header(tag_class, tag, constructed, length)
      first = tag_class | (constructed ? 0x20 : 0)
      text = tag < 0x1f ? [first | tag].pack("C") : [first | 0x1f, tag].pack("Cw")
      return text << 0x80 unless length
      return text << length if length < 0x80
      size = [length.to_s(16).then { |x| x.size.odd? ? "0#{x}" : x }].pack("H*")
      text << (0x80 | size.bytesize) << size
    end

    # An Integer as two's complement, in as few bytes as possible
    def integer(number)
      size = number.bit_length / 8 + 1
      [(number & ((1 << (size * 8)) - 1)).to_s(16).rjust(size * 2, "0")].pack("H*")
    end

    def integer_of(body)
      raise ASN1::ASN1Error, "illegal zero content" if body.empty?
      if body.bytesize > 1 && (body.getbyte(0) == 0 && body.getbyte(1) < 0x80 || body.getbyte(0) == 0xff && body.getbyte(1) >= 0x80)
        raise ASN1::ASN1Error, "illegal padding"
      end
      number = body.unpack1("H*").to_i(16)
      body.getbyte(0) >= 0x80 ? number - (1 << (body.bytesize * 8)) : number
    end

    # The number of an object identifier given by number or name
    def oid(text)
      object(text)&.at(0) || (object_body(text) && text)
    end

    def object_body(oid)
      parts = oid.match?(/\A\d+(\.\d+)+\z/) ? oid.split(".").map(&:to_i) : []
      raise ASN1::ASN1Error, "invalid OBJECT ID #{oid}" if parts.size < 2 || parts[0] > 2 || parts[0] < 2 && parts[1] > 39
      [parts[0] * 40 + parts[1], *parts.drop(2)].pack("w*")
    end

    def oid_of(body)
      raise ASN1::ASN1Error, "d2i_ASN1_OBJECT: invalid object encoding" if body.empty? || body.getbyte(-1) >= 0x80 || body.match?(/(?<![\x80-\xff])\x80/n)
      first, *rest = body.unpack("w*")
      top = [first / 40, 2].min
      [top, first - top * 40, *rest].join(".")
    end

    def time_of(text, short)
      found = text.match(short ? /\A(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)?(Z|[-+]\d{4})\z/n : /\A(\d{4})(\d\d)(\d\d)(\d\d)(\d\d)(\d\d)?(?:\.\d+)?(Z|[-+]\d{4})?\z/n)
      raise ASN1::ASN1Error, "ASN1_TIME_to_tm" unless found
      year, *rest = found.captures.first(6).map(&:to_i)
      year += year < 50 ? 2000 : 1900 if short
      begin
        time = Time.utc(year, *rest)
        raise ArgumentError if time.day != rest[1] # February 30 would be in March
      rescue ArgumentError
        raise ASN1::ASN1Error, "invalid time"
      end
      zone = found[7]
      zone && zone != "Z" ? time - (zone[0] == "-" ? -1 : 1) * (zone[1, 2].to_i * 3600 + zone[3, 2].to_i * 60) : time
    end
  end
end
