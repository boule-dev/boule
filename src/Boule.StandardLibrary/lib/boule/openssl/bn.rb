# OpenSSL::BN, a number that can be changed, on Integer
module OpenSSL
  class BNError < OpenSSLError; end

  class << Native
    def parse_number(text, base)
      case base
      when 0
        size = text.byteslice(0, 4).unpack1("N")
        raise BNError, "invalid length" if text.bytesize < 4 || size != text.bytesize - 4
        number = parse_number(text.byteslice(4..), 2)
        size > 0 && text.getbyte(4) >= 0x80 ? -(number ^ (1 << (size * 8 - 1))) : number
      when 2 then text.unpack1("H*").to_i(16)
      when 10, 16
        digits = text[base == 10 ? /\A-?\d+/ : /\A-?\h+/] or raise BNError, "BN_#{base == 10 ? "dec" : "hex"}2bn"
        digits.to_i(base)
      else raise ArgumentError, "invalid radix #{base}"
      end
    end
    # The Integer in what a method was given
    def number(value)
      case value
      when ::Integer then value
      when BN then value.to_i
      when String then parse_number(value, 10)
      else raise TypeError, "Cannot convert into OpenSSL::BN"
      end
    end
  end

  class BN
    def initialize(value = (none = true), base = 10)
      raise ArgumentError, "wrong number of arguments (given 0, expected 1..2)" if none
      raise ArgumentError, "value must be a number or a string" if value.nil?
      @__n =
        case value
        when ::Integer then value
        when BN then value.to_i
        else Native.parse_number(Primitive.str(value), Primitive.int(base))
        end
      self
    end

    class << self
      def rand(bits, fill = 0, odd = false)
        bits, fill = Primitive.int(bits), Primitive.int(fill)
        return new(0) if bits == 0
        number = Random.random_bytes((bits + 7) / 8).unpack1("H*").to_i(16) & ((1 << bits) - 1)
        number |= 1 << (bits - 1) if fill >= 0
        number |= 1 << (bits - 2) if fill >= 1 && bits > 1
        number |= 1 if odd
        new(number)
      end
      alias pseudo_rand rand

      def rand_range(range)
        range = Native.number(range)
        raise BNError, "invalid range" if range <= 0
        while true
          number = rand(range.bit_length, -1)
          return number if number.to_i < range
        end
      end
      alias pseudo_rand_range rand_range
    end

    def initialize_copy(other)
      @__n = Native.number(other)
      self
    end
    alias copy initialize_copy
    public :initialize_copy, :copy

    def to_i = @__n
    alias to_int to_i
    def to_bn = self

    def to_s(base = 10)
      case base = Primitive.int(base)
      when 0
        return "\0\0\0\0".b if @__n == 0
        bytes = to_s(2)
        bytes = "\0".b << bytes if bytes.getbyte(0) >= 0x80
        bytes.setbyte(0, bytes.getbyte(0) | 0x80) if @__n < 0
        [bytes.bytesize].pack("N") << bytes
      when 2
        return "".b if @__n == 0
        digits = @__n.abs.to_s(16)
        digits = "0#{digits}" if digits.size.odd?
        [digits].pack("H*")
      when 10 then @__n.to_s
      when 16
        digits = @__n.abs.to_s(16).upcase
        digits = "0#{digits}" if digits.size.odd?
        @__n < 0 ? "-#{digits}" : digits
      else raise ArgumentError, "invalid radix #{base}"
      end
    end

    def inspect = "#<#{self.class} #{@__n}>"
    def hash = to_s(2).hash
    def num_bits = @__n.abs.bit_length
    def num_bytes = (num_bits + 7) / 8
    def zero? = @__n == 0
    def one? = @__n == 1
    def odd? = @__n.odd?
    def negative? = @__n < 0
    def +@ = BN.new(@__n)
    def -@ = BN.new(-@__n)
    def abs = BN.new(@__n.abs)
    def +(other) = BN.new(@__n + Native.number(other))
    def -(other) = BN.new(@__n - Native.number(other))
    def *(other) = BN.new(@__n * Native.number(other))
    def sqr = BN.new(@__n * @__n)

    def **(other)
      power = Native.number(other)
      raise BNError, "negative exponent" if power < 0
      BN.new(@__n**power)
    end

    # Both round toward zero
    def /(other)
      by = __divisor(other)
      rest = @__n.remainder(by)
      [BN.new((@__n - rest) / by), BN.new(rest)]
    end
    def %(other) = BN.new(@__n.remainder(__divisor(other)))

    def mod_add(other, modulus) = BN.new((@__n + Native.number(other)) % __modulus(modulus))
    def mod_sub(other, modulus) = BN.new((@__n - Native.number(other)) % __modulus(modulus))
    def mod_mul(other, modulus) = BN.new((@__n * Native.number(other)) % __modulus(modulus))
    def mod_sqr(modulus) = BN.new((@__n * @__n) % __modulus(modulus))
    def mod_exp(power, modulus) = BN.new((@__n % __modulus(modulus)).pow(Native.number(power), __modulus(modulus)))
    def gcd(other) = BN.new(@__n.gcd(Native.number(other)))

    def mod_inverse(modulus)
      modulus = __modulus(modulus)
      a, b, x, y = @__n % modulus, modulus, 1, 0
      while b != 0
        q = a / b
        a, b, x, y = b, a - q * b, y, x - q * y
      end
      raise BNError, "BN_mod_inverse: no inverse" if a != 1
      BN.new(x % modulus)
    end

    def <<(bits) = BN.new(__shift(bits))
    def >>(bits) = BN.new(__shift(-Primitive.int(bits)))
    def lshift!(bits) = (@__n = __shift(bits); self)
    def rshift!(bits) = (@__n = __shift(-Primitive.int(bits)); self)
    def bit_set?(bit) = @__n.abs[Primitive.int(bit)] == 1

    def set_bit!(bit)
      @__n = __signed(@__n.abs | (1 << Primitive.int(bit)))
      self
    end

    def clear_bit!(bit)
      @__n = __signed(@__n.abs & ~(1 << Primitive.int(bit)))
      self
    end

    def mask_bits!(bits)
      bits = Primitive.int(bits)
      raise BNError, "BN_mask_bits" if bits < 0 || bits > num_bits
      @__n = __signed(@__n.abs & ((1 << bits) - 1))
      self
    end

    def cmp(other) = @__n <=> Native.number(other)
    alias <=> cmp
    def ucmp(other) = @__n.abs <=> Native.number(other).abs
    def eql?(other) = BN === other && @__n == other.to_i

    def ==(other)
      other = Native.number(other) rescue (return false)
      @__n == other
    end
    alias === ==

    def coerce(other)
      return [other, @__n] if ::Integer === other
      raise TypeError, "Don't know how to coerce"
    end

    def prime?(_checks = nil, _divide = nil)
      n = @__n
      return false if n < 2
      small = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37]
      small.each { |p| return n == p if n % p == 0 }
      odd, twos = n - 1, 0
      odd, twos = odd >> 1, twos + 1 while odd.even?
      40.times do
        x = (BN.rand_range(n - 3).to_i + 2).pow(odd, n)
        next if x == 1 || x == n - 1
        return false unless (twos - 1).times.any? { (x = x * x % n) == n - 1 }
      end
      true
    end
    alias prime_fasttest? prime?

    private

    def __divisor(other)
      by = Native.number(other)
      raise BNError, "BN_div: div by zero" if by == 0
      by
    end

    def __modulus(other) = __divisor(other).abs
    def __shift(bits) = __signed(Primitive.int(bits).then { |b| b >= 0 ? @__n.abs << b : @__n.abs >> -b })
    def __signed(number) = @__n < 0 ? -number : number
  end
end
