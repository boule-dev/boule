# OpenSSL::Cipher. The ciphers are in Ciphers.cs.
module OpenSSL
  class Cipher
    class CipherError < OpenSSLError; end
    class AuthTagError < CipherError; end

    # What OpenSSL calls them => family, mode, and the lengths of key, IV and block in bytes
    KINDS = {
      **{ 128 => 16, 192 => 24, 256 => 32 }.flat_map { |bits, key|
        { "CBC" => [16, 16], "ECB" => [0, 16], "CTR" => [16, 1], "CFB" => [16, 1], "CFB8" => [16, 1], "OFB" => [16, 1], "GCM" => [12, 1], "CCM" => [7, 1] }
          .map { |mode, (iv, block)| ["AES-#{bits}-#{mode}", ["AES", mode, key, iv, block]] }
      }.to_h,
      **{ "DES-EDE" => 16, "DES-EDE3" => 24 }.flat_map { |name, key|
        { "CBC" => [8, 8], "ECB" => [0, 8], "CFB" => [8, 1], "OFB" => [8, 1] }.map { |mode, (iv, block)| ["#{name}-#{mode}", ["DES", mode, key, iv, block]] }
      }.to_h,
      "DES-EDE3-CFB8" => ["DES", "CFB8", 24, 8, 1],
      "ChaCha20" => ["ChaCha20", "", 32, 16, 1],
      "ChaCha20-Poly1305" => ["ChaCha20", "Poly1305", 32, 12, 1]
    }.freeze
    NAMES = KINDS.keys.to_h { |x| [x.downcase, x] }.merge(
      "aes128" => "AES-128-CBC", "aes192" => "AES-192-CBC", "aes256" => "AES-256-CBC", "des3" => "DES-EDE3-CBC", "des-ede" => "DES-EDE-ECB",
      "des-ede3" => "DES-EDE3-ECB", **[128, 192, 256].flat_map { |x| [["id-aes#{x}-gcm", "AES-#{x}-GCM"], ["id-aes#{x}-ccm", "AES-#{x}-CCM"]] }.to_h
    ).freeze
    private_constant :KINDS, :NAMES

    def self.ciphers = NAMES.keys.map { |x| x.sub(/\Aid-aes\d+-\Kccm|\Aid-aes\d+-\Kgcm/, &:upcase) }.sort

    attr_reader :name

    def initialize(name)
      raise "Cipher already initialized!" if @__cipher
      name = Primitive.str(name)
      @name = NAMES[name.downcase] or raise CipherError, "unsupported cipher algorithm: #{name}"
      family, mode, @__key_len, @__iv_len, @__block = KINDS[@name]
      @__tagged = %w[GCM CCM Poly1305].include?(mode)
      @__cipher = Native.cipher_new(family, mode)
      @__has_key = false
      @__tag_len = nil
      self
    end

    def initialize_copy(other)
      other.__send__(:__state)
      %i[@name @__key_len @__iv_len @__block @__tagged @__has_key @__tag_len].each { |x| instance_variable_set(x, other.instance_variable_get(x)) }
      @__cipher = Native.cipher_copy(other.instance_variable_get(:@__cipher))
      self
    end

    def inspect = Kernel.instance_method(:to_s).bind_call(self)

    def encrypt = __begin(true)
    def decrypt = __begin(false)

    def reset
      Native.cipher_init(__state, nil, nil, nil)
      self
    end

    def key=(key)
      key = Primitive.str(key)
      raise ArgumentError, "key must be #{key_len} bytes" if key.bytesize != key_len
      Native.cipher_init(__state, key, nil, nil)
      @__has_key = true
    end

    def iv=(iv)
      iv = Primitive.str(iv)
      raise ArgumentError, "iv must be #{iv_len} bytes" if iv.bytesize != iv_len
      Native.cipher_init(__state, nil, iv, nil) # also without an IV: text that waits is gone
    end

    def update(data, buffer = nil)
      raise CipherError, "key not set" unless @__has_key
      data = Primitive.str(data)
      if buffer.nil?
        Native.cipher_update(__state, data)
      else
        buffer = Primitive.str(buffer)
        raise FrozenError.new("can't modify frozen String: #{buffer.inspect}", receiver: buffer) if buffer.frozen?
        encoding = buffer.encoding
        buffer.replace(Native.cipher_update(__state, data)).force_encoding(encoding)
      end
    end

    def final
      state = __state
      raise CipherError, "cipher final failed: no key set" unless @__has_key
      Native.cipher_final(state)
    end

    # The old way of OpenSSL to make a key of a password
    def pkcs5_keyivgen(password, salt = nil, rounds = 2048, digest = "MD5")
      password = Primitive.str(password)
      salt = Primitive.str(salt) unless salt.nil?
      raise CipherError, "salt must be an 8-octet string" if salt && salt.bytesize != 8
      rounds = rounds.nil? ? 2048 : Primitive.int(rounds)
      raise ArgumentError, "iterations must be a positive integer" if rounds <= 0
      digest = Digest.new(digest || "MD5")
      made = last = "".b
      while made.bytesize < @__key_len + @__iv_len
        last = digest.digest(last + password.b + salt.to_s.b)
        (rounds - 1).times { last = digest.digest(last) }
        made += last
      end
      self.key = made.byteslice(0, @__key_len)
      Native.cipher_init(__state, nil, made.byteslice(@__key_len, @__iv_len), nil) if @__iv_len > 0
      nil
    end

    def key_len = (__state; @__key_len)
    def iv_len = (__state; @__iv_len)
    def block_size = (__state; @__block)
    def authenticated? = (__state; @__tagged)

    def key_len=(length)
      raise CipherError, "invalid key length" if Primitive.int(length) != key_len
    end

    def iv_len=(length)
      __tagged("cipher does not support AEAD")
      length = Primitive.int(length)
      raise CipherError, "unable to set IV length: invalid iv length" unless { "GCM" => 1..128, "CCM" => 7..13 }.fetch(@name[-3..], 1..12).cover?(length)
      @__iv_len = length
    end

    def padding=(on)
      Native.cipher_padding(__state, Primitive.int(on) != 0)
    end

    def auth_data=(data)
      __tagged("AEAD not supported by this cipher")
      Native.cipher_authenticate(__state, Primitive.str(data))
    end

    def auth_tag(length = nil)
      __tagged("authentication tag not supported by this cipher")
      tag = Native.cipher_tag(__state)
      length = length.nil? ? @__tag_len || 16 : Primitive.int(length)
      raise ArgumentError, "negative string size (or size too big)" if length < 0
      raise CipherError, "retrieving the authentication tag failed: invalid tag" if length == 0 || length > tag.bytesize
      tag.byteslice(0, length)
    end

    def auth_tag=(tag)
      __tagged("authentication tag not supported by this cipher")
      tag = Primitive.str(tag)
      Native.cipher_set_tag(__state, tag.bytesize, tag)
    end

    def auth_tag_len=(length)
      __tagged("AEAD not supported by this cipher")
      length = Primitive.int(length)
      Native.cipher_set_tag(__state, length, nil)
      @__tag_len = length
    end

    # CCM needs this before other data. Here it takes all data at once anyway.
    def ccm_data_len=(length)
      Primitive.int(length)
    end

    private

    def __state = @__cipher || raise("Cipher not initialized!")

    def __begin(encrypts)
      Native.cipher_init(__state, nil, nil, encrypts)
      @__has_key = false
      self
    end

    def __tagged(problem)
      __state
      raise CipherError, problem unless @__tagged
    end
  end
end
