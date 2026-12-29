# OpenSSL::Digest, HMAC, Random and KDF
require "digest"

module OpenSSL
  module Random
    class RandomError < OpenSSLError; end

    class << self
      def random_bytes(size)
        size = Primitive.int(size)
        raise ArgumentError, "negative string size (or size too big)" if size < 0
        ::Random.urandom(size)
      end
      alias pseudo_bytes random_bytes

      # .NET takes its random numbers from the system, which needs no seed
      def seed(text) = text
      def random_add(text, _entropy) = self
      def status? = true
    end
  end

  module Native
    DIGESTS = %w[MD5 SHA1 SHA224 SHA256 SHA384 SHA512 SHA512-224 SHA512-256 SHA3-224 SHA3-256 SHA3-384 SHA3-512 RIPEMD160].freeze
    DIGEST_ALIASES = {
      "SHA-1" => "SHA1", "SSL3-SHA1" => "SHA1", "SHA2-256" => "SHA256", "SHA-256" => "SHA256", "SHA2-384" => "SHA384", "SHA-384" => "SHA384",
      "SHA2-512" => "SHA512", "SHA-512" => "SHA512", "RIPEMD" => "RIPEMD160", "RMD160" => "RIPEMD160", "SSL3-MD5" => "MD5",
      "SHA2-224" => "SHA224", "SHA-224" => "SHA224", "SHA2-512/224" => "SHA512-224", "SHA2-512/256" => "SHA512-256", "RSA-SHA224" => "SHA224",
      "RSA-SHA1" => "SHA1", "RSA-SHA256" => "SHA256", "RSA-SHA384" => "SHA384", "RSA-SHA512" => "SHA512", "RSA-MD5" => "MD5"
    }.freeze

    class << self
      # The name of a digest that a method was given by name or as an object
      def digest_name(digest)
        return digest.name if Digest === digest
        raise TypeError, "wrong argument type #{digest.class} (expected OpenSSL/Digest)" unless given = String.try_convert(digest)
        name = given.upcase
        name = DIGEST_ALIASES[name] || object(given)&.at(1)&.upcase&.then { |x| DIGEST_ALIASES[x] || x } || name
        return name if DIGESTS.include?(name)
        raise Digest::DigestError, "unsupported digest algorithm: #{given}"
      end
    end
  end

  class Digest < ::Digest::Class
    class DigestError < OpenSSLError; end

    def self.digests = Native::DIGESTS.map(&:downcase)

    attr_reader :name

    def initialize(name, data = nil)
      @name = Native.digest_name(name)
      @__hash = Native.hash_new(@name)
      update(data) unless data.nil?
      self
    end

    def initialize_copy(other)
      @name = other.name
      @__hash = Native.hash_copy(other.instance_variable_get(:@__hash))
      self
    end

    def reset = (Native.hash_finish(@__hash); self)
    def update(data) = (Native.hash_add(@__hash, Primitive.str(data)); self)
    alias << update
    def digest_length = Native.hash_lengths(@__hash)[0]
    def block_length = Native.hash_lengths(@__hash)[1]
    private def finish = Native.hash_finish(@__hash)
  end

  class HMACError < OpenSSLError; end

  class HMAC
    def initialize(key, digest)
      key = Primitive.str(key).b
      @__inner = Digest.new(digest)
      @__outer = @__inner.dup
      size = @__inner.block_length
      key = @__inner.dup.digest(key) if key.bytesize > size
      bytes = key.bytes.fill(0, key.bytesize, size - key.bytesize)
      @__inner.update(bytes.map { |b| b ^ 0x36 }.pack("C*"))
      @__outer.update(bytes.map { |b| b ^ 0x5c }.pack("C*"))
      @__now = @__inner.dup
      self
    end

    def initialize_copy(other)
      @__inner, @__outer, @__now = %i[@__inner @__outer @__now].map { |x| other.instance_variable_get(x).dup }
      self
    end

    def update(data) = (@__now.update(data); self)
    alias << update
    def digest = @__outer.dup.update(@__now.digest).digest
    def hexdigest = digest.unpack1("H*")
    alias to_s hexdigest
    alias inspect hexdigest
    def reset = (@__now = @__inner.dup; self)
  end

  module KDF
    class KDFError < OpenSSLError; end

    module_function

    def pbkdf2_hmac(password, salt:, iterations:, length:, hash:)
      Native.pbkdf2(Primitive.str(password), Primitive.str(salt), Primitive.int(iterations), Primitive.int(length), Native.digest_name(hash))
    end

    # N: cannot be written as the name of a parameter
    def scrypt(password, **options)
      names = %i[salt N r p length]
      missing = names - options.keys
      raise ArgumentError, "missing keyword#{"s" if missing.size > 1}: #{missing.map(&:inspect).join(", ")}" unless missing.empty?
      unknown = options.keys - names
      raise ArgumentError, "unknown keyword#{"s" if unknown.size > 1}: #{unknown.map(&:inspect).join(", ")}" unless unknown.empty?
      salt, *numbers = options.values_at(*names)
      password = Primitive.str(password)
      salt = Primitive.str(salt)
      numbers.map! { |x| Primitive.int(x) }
      raise ArgumentError, "negative string size (or size too big)" if numbers.last < 0
      Native.scrypt(password, salt, *numbers)
    end

    def hkdf(secret, salt:, info:, length:, hash:)
      Native.hkdf(Primitive.str(secret), Primitive.str(salt), Primitive.str(info), Primitive.int(length), Native.digest_name(hash))
    end
  end
end
