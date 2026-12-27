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

      # .NET takes its random numbers from the system, which needs no seed
      def seed(text) = text
      def random_add(text, _entropy) = self
      def status? = true
    end
  end

  module Native
    # OpenSSL's name, and the class of `digest`
    DIGESTS = {
      "MD5" => :MD5, "SHA1" => :SHA1, "SHA256" => :SHA256, "SHA384" => :SHA384, "SHA512" => :SHA512, "RIPEMD160" => :RMD160
    }.freeze
    DIGEST_ALIASES = {
      "SHA-1" => "SHA1", "SSL3-SHA1" => "SHA1", "SHA2-256" => "SHA256", "SHA-256" => "SHA256", "SHA2-384" => "SHA384", "SHA-384" => "SHA384",
      "SHA2-512" => "SHA512", "SHA-512" => "SHA512", "RIPEMD" => "RIPEMD160", "RMD160" => "RIPEMD160", "SSL3-MD5" => "MD5",
      "RSA-SHA1" => "SHA1", "RSA-SHA256" => "SHA256", "RSA-SHA384" => "SHA384", "RSA-SHA512" => "SHA512", "RSA-MD5" => "MD5"
    }.freeze

    class << self
      # The name of a digest that a method was given by name or as an object
      def digest_name(digest)
        return digest.name if Digest === digest
        raise TypeError, "wrong argument type #{digest.class} (expected OpenSSL/Digest)" unless given = String.try_convert(digest)
        name = given.upcase
        name = DIGEST_ALIASES[name] || object(given)&.at(1)&.upcase&.then { |x| DIGEST_ALIASES[x] || x } || name
        return name if DIGESTS[name]
        raise Digest::DigestError, "unsupported digest algorithm: #{given}"
      end
    end
  end

  class Digest < ::Digest::Class
    class DigestError < OpenSSLError; end

    attr_reader :name

    def initialize(name, data = nil)
      @name = Native.digest_name(name)
      @__hash = ::Digest.const_get(Native::DIGESTS[@name]).new
      update(data) unless data.nil?
    end

    def initialize_copy(other)
      @name = other.name
      @__hash = other.instance_variable_get(:@__hash).dup
      self
    end

    def reset = (@__hash.reset; self)
    def update(data) = (@__hash.update(data); self)
    alias << update
    def digest_length = @__hash.digest_length
    def block_length = @__hash.block_length
    private def finish = @__hash.digest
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

    def hkdf(secret, salt:, info:, length:, hash:)
      Native.hkdf(Primitive.str(secret), Primitive.str(salt), Primitive.str(info), Primitive.int(length), Native.digest_name(hash))
    end
  end

  # Not here yet. The class is, since programs ask for `defined?(OpenSSL::Cipher)` and make objects before they know whether they need them.
  class Cipher
    class CipherError < OpenSSLError; end
    class AuthTagError < CipherError; end

    attr_reader :name

    def initialize(name) = @name = Primitive.str(name).upcase

    %i[encrypt decrypt update final key= iv= reset pkcs5_keyivgen auth_data= auth_tag auth_tag= key_len iv_len block_size].each do |method|
      define_method(method) { |*, **| raise NotImplementedError, "OpenSSL::Cipher##{method} is not in Boule yet" }
    end
  end
end
