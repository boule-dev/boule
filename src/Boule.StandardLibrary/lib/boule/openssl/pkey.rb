# OpenSSL::PKey for RSA and elliptic curves. A key is the DER of its private or public half, and .NET computes with it.
module OpenSSL
  module PKey
    class PKeyError < OpenSSLError; end

    class PKey
      def initialize(*) = raise(NotImplementedError, "OpenSSL::PKey::PKey is an abstract class")

      def private? = !@__private.nil?
      def public? = true
      def inspect = "#<#{self.class}:0x#{(object_id * 8).to_s(16).rjust(16, "0")} oid=#{oid} type_name=#{__kind}>"
      def public_to_der = @__public.dup
      def public_to_pem = Native.pem("PUBLIC KEY", @__public)

      def private_to_der(cipher = nil, password = nil, &)
        raise PKeyError, "the key is not private" unless private?
        return @__private.dup if cipher.nil?
        cipher = Cipher.new(cipher) unless Cipher === cipher
        Native.encrypt_key(@__private, Native.password(password, true, &), cipher.name, __kind) or
          raise NotImplementedError, "encrypting a private key with #{cipher.name} is not in Boule, only with AES and CBC"
      end

      def private_to_pem(cipher = nil, password = nil, &)
        Native.pem(cipher.nil? ? "PRIVATE KEY" : "ENCRYPTED PRIVATE KEY", private_to_der(cipher, password, &))
      end

      def compare?(other)
        raise TypeError, "cannot match different PKey types" if other.class != self.class
        public_to_der == other.public_to_der
      end

      def sign(digest, data, options = nil)
        raise ArgumentError, "private key is needed" unless private?
        Native.sign(*__how(@__private, digest || "SHA256", data, false, options))
      end

      def verify(digest, signature, data, options = nil)
        Native.verify(*__how(@__public, digest || "SHA256", data, false, options), Primitive.str(signature))
      end

      # The same for data that is a hash already
      def sign_raw(digest, data, options = nil)
        raise PKeyError, "EVP_PKEY_sign: not a private key" unless private?
        Native.sign(*__how(@__private, digest, data, true, options))
      end

      def verify_raw(digest, signature, data, options = nil)
        Native.verify(*__how(@__public, digest, data, true, options), Primitive.str(signature))
      end

      def verify_recover(digest, signature, options = nil)
        raise PKeyError, "EVP_PKEY_verify_recover_init: operation not supported for this keytype" unless RSA === self
        padding = __options(options)[:rsa_padding_mode] || "pkcs1"
        found = Native.recover(@__public, Primitive.str(signature), padding)
        return found if digest.nil?
        front = Native.digest_info(Native.digest_name(digest))
        raise PKeyError, "EVP_PKEY_verify_recover: algorithm mismatch" unless found.start_with?(front)
        found.byteslice(front.bytesize..)
      end

      def encrypt(data, options = nil) = Native.rsa_encrypt(@__public, Primitive.str(data), *__crypt(options))

      def decrypt(data, options = nil)
        raise PKeyError, "EVP_PKEY_decrypt: not a private key" unless private?
        Native.rsa_decrypt(@__private, Primitive.str(data), *__crypt(options))
      end

      def derive(other)
        raise PKeyError, "EVP_PKEY_derive_init: operation not supported for this keytype" unless EC === self
        raise PKeyError, "EVP_PKEY_derive_set_peer: different key types" unless EC === other
        raise PKeyError, "EVP_PKEY_derive: not a private key" unless private?
        raise PKeyError, "EVP_PKEY_derive_set_peer: different parameters" unless group == other.group
        Native.derive(@__private, other.public_to_der)
      end

      %i[to_text raw_private_key raw_public_key].each do |method|
        define_method(method) { |*| raise NotImplementedError, "OpenSSL::PKey##{method} is not in Boule yet" }
      end

      def initialize_copy(_) = self

      private

      # The two halves: PKCS #8 or nil, and SubjectPublicKeyInfo
      def __keep(private_der, public_der)
        @__private, @__public = private_der, public_der
      end

      # In the format that OpenSSL had before PKCS #8
      def __old_pem(kind, cipher, password, &)
        return Native.pem(kind, to_der) if cipher.nil?
        cipher = (Cipher === cipher ? Cipher.new(cipher.name) : Cipher.new(cipher)).encrypt
        password = Native.password(password, true, &)
        raise PKeyError, "PEM_write_bio_PrivateKey_traditional: unsupported cipher" if cipher.iv_len < 8 || cipher.authenticated?
        iv = Random.random_bytes(cipher.iv_len)
        cipher.key = Native.old_key(cipher, password, iv)
        cipher.iv = iv
        Native.pem(kind, cipher.update(to_der) + cipher.final, "Proc-Type: 4,ENCRYPTED\nDEK-Info: #{cipher.name},#{iv.unpack1("H*").upcase}\n\n")
      end

      def __options(options)
        return {} if options.nil?
        raise TypeError, "wrong argument type #{options.class} (expected Hash)" unless Hash === options
        options = options.to_h { |name, value| [name.to_sym, String(value)] }
        known = %i[rsa_padding_mode rsa_pss_saltlen rsa_mgf1_md rsa_oaep_md digest]
        unless RSA === self && (wrong = (options.keys - known).first).nil?
          raise PKeyError, "EVP_PKEY_CTX_ctrl_str(ctx, #{(wrong || options.keys.first).to_s.inspect}, #{options[wrong || options.keys.first].inspect}): command not supported"
        end if options.any?
        options
      end

      # The arguments of Native.sign and Native.verify
      def __how(key, digest, data, raw, options)
        options = __options(options)
        name = digest.nil? ? options[:digest] && Native.digest_name(options[:digest]) : Native.digest_name(digest)
        data = Primitive.str(data)
        raise PKeyError, "EVP_PKEY_sign: invalid digest length" if raw && name && data.bytesize != Digest.new(name).digest_length
        salt = options[:rsa_pss_saltlen] || "auto"
        salt = { "-1" => "digest", "-2" => "auto", "-3" => "max" }[salt] || (salt.match?(/\A\d+\z/) ? salt.to_i : salt)
        mask = options[:rsa_mgf1_md] ? Native.digest_name(options[:rsa_mgf1_md]) : name || "SHA1"
        [__kind, key, name, data, raw, options[:rsa_padding_mode] || "pkcs1", salt, mask, name && RSA === self ? Native.digest_info(name) : ""]
      end

      def __crypt(options)
        raise PKeyError, "EVP_PKEY_encrypt_init: operation not supported for this keytype" unless RSA === self
        options = __options(options)
        [options[:rsa_padding_mode] || "pkcs1", options[:rsa_oaep_md] ? Native.digest_name(options[:rsa_oaep_md]) : "SHA1"]
      end
    end

    class RSA < PKey
      KIND = :RSA
      PARTS = %i[n e d p q dmp1 dmq1 iqmp].freeze
      private_constant :KIND, :PARTS

      def initialize(key = (none = true), password = nil, &)
        raise ArgumentError, "OpenSSL::PKey::RSA.new cannot be called without arguments; pkeys are immutable with OpenSSL 3.0" if none
        __keep(*Native.key_of(key, password, KIND, &))
        self
      end

      def oid = "rsaEncryption"

      PARTS.each_with_index { |name, i| define_method(name) { __numbers[i] } }

      def to_der = private? ? ASN1.decode(@__private).value[2].value : public_to_der
      def to_pem(cipher = nil, password = nil, &) = private? ? __old_pem("RSA PRIVATE KEY", cipher, password, &) : public_to_pem
      alias export to_pem
      alias to_s to_pem

      def sign_pss(digest, data, salt_length:, mgf1_hash:)
        sign(digest, data, { rsa_padding_mode: "pss", rsa_pss_saltlen: __salt(salt_length, "max"), rsa_mgf1_md: Native.digest_name(mgf1_hash) })
      end

      def verify_pss(digest, signature, data, salt_length:, mgf1_hash:)
        verify(digest, signature, data, { rsa_padding_mode: "pss", rsa_pss_saltlen: __salt(salt_length, "auto"), rsa_mgf1_md: Native.digest_name(mgf1_hash) })
      end

      private

      def __kind = KIND

      def __salt(length, other)
        case length
        when :digest then "digest"
        when other.to_sym then other
        when Integer then length
        else raise TypeError, "no implicit conversion of #{length.class} into Integer"
        end
      end

      def __numbers
        return ASN1.decode(to_der).value.drop(1).map(&:value) if private?
        ASN1.decode(ASN1.decode(@__public).value[1].value).value.map(&:value)
      end
    end

    class EC < PKey
      KIND = :EC
      private_constant :KIND
      NAMED_CURVE, EXPLICIT_CURVE = 1, 0

      class Group
        class Error < OpenSSLError; end
        attr_reader :curve_name

        def initialize(name)
          @curve_name = Native.object(Primitive.str(name))&.at(1) or raise Error, "unknown curve name (#{name})"
          self
        end

        def to_der = ASN1::ObjectId.new(@curve_name).to_der
        def ==(other) = Group === other && curve_name == other.curve_name
        alias eql? ==
        def point_conversion_form = :uncompressed
        def asn1_flag = NAMED_CURVE
        def degree = (__size * 8).then { |bits| @curve_name == "secp521r1" ? 521 : bits }

        # Bytes of a coordinate
        def __size = @__size ||= (EC.generate(self).public_to_der.then { |der| ASN1.decode(der).value[1].value.bytesize } - 1) / 2
        private :__size
      end

      class Point
        class Error < OpenSSLError; end
        attr_reader :group

        # The point is kept in its long form: 4, x, y. The one at infinity is a single 0.
        def initialize(group, bytes = nil)
          if Point === group
            @group, @__bytes = group.group, group.to_octet_string(:uncompressed)
            return self
          end
          raise TypeError, "wrong argument type #{group.class} (expected OpenSSL/EC_GROUP)" unless Group === group
          @group = group
          bytes = BN === bytes ? bytes.to_s(2) : Primitive.str(bytes || "\0")
          @__bytes = bytes == "\0" ? "\0".b : Native.point(Native.oid(group.curve_name), bytes) || raise(Error, "EC_POINT_oct2point: invalid encoding")
          self
        end

        def to_octet_string(form)
          raise ArgumentError, "unsupported point conversion form: #{form}" unless %i[compressed uncompressed hybrid].include?(form)
          return @__bytes.dup if form == :uncompressed || infinity?
          size = @__bytes.bytesize / 2
          odd = @__bytes.getbyte(-1) & 1
          form == :compressed ? [2 + odd].pack("C") << @__bytes.byteslice(1, size) : [6 + odd].pack("C") << @__bytes.byteslice(1..)
        end

        def infinity? = @__bytes.bytesize == 1
        def on_curve? = true
        def ==(other) = Point === other && group == other.group && to_octet_string(:uncompressed) == other.to_octet_string(:uncompressed)
        alias eql? ==

        %i[invert! make_affine! set_to_infinity! add mul].each do |method|
          define_method(method) { |*| raise NotImplementedError, "OpenSSL::PKey::EC::Point##{method} is not in Boule yet" }
        end
      end

      CURVES = [
        ["secp224r1", "NIST/SECG curve over a 224 bit prime field"], ["secp256k1", "SECG curve over a 256 bit prime field"],
        ["secp384r1", "NIST/SECG curve over a 384 bit prime field"], ["secp521r1", "NIST/SECG curve over a 521 bit prime field"],
        ["prime256v1", "X9.62/SECG curve over a 256 bit prime field"], ["brainpoolP256r1", "RFC 5639 curve over a 256 bit prime field"],
        ["brainpoolP384r1", "RFC 5639 curve over a 384 bit prime field"], ["brainpoolP512r1", "RFC 5639 curve over a 512 bit prime field"]
      ].freeze
      private_constant :CURVES

      def self.builtin_curves = CURVES.map { |pair| pair.map(&:dup) }

      def self.generate(curve)
        name = Group === curve ? curve.curve_name : Native.object(Primitive.str(curve))&.at(1)
        raise PKeyError, "invalid curve name" unless Native.curve?(name)
        new(Native.generate_key(KIND, Native.oid(name)))
      end

      def initialize(key = (none = true), password = nil, &)
        raise ArgumentError, "OpenSSL::PKey::EC.new cannot be called without arguments; pkeys are immutable with OpenSSL 3.0" if none
        raise NotImplementedError, "OpenSSL::PKey::EC with a curve and no key is not in Boule yet" if Group === key || (name = String.try_convert(key)) && Native.curve?(name)
        __keep(*Native.key_of(key, password, KIND, &))
        self
      end

      def oid = "id-ecPublicKey"
      def group = Group.new(ASN1.decode(@__public).value[0].value[1].value)
      alias private_key? private?
      alias public_key? public?

      def private_key = private? ? BN.new(ASN1.decode(ASN1.decode(@__private).value[2].value).value[1].value, 2) : nil

      def to_der
        return public_to_der unless private?
        version, secret, = ASN1.decode(ASN1.decode(@__private).value[2].value).value
        point = ASN1.decode(@__public).value[1].value
        ASN1.Sequence([version, secret, ASN1.ObjectId(group.curve_name, 0, :EXPLICIT), ASN1.BitString(point, 1, :EXPLICIT)]).to_der
      end

      def to_pem(cipher = nil, password = nil, &) = private? ? __old_pem("EC PRIVATE KEY", cipher, password, &) : public_to_pem
      alias export to_pem
      alias to_s to_pem

      def public_key = Point.new(group, ASN1.decode(@__public).value[1].value)
      def check_key = true

      # Keys cannot be changed, as from version 3 of OpenSSL on
      %w[generate_key! private_key= public_key= group=].each do |method|
        define_method(method) { |*| raise PKeyError, "pkeys are immutable on OpenSSL 3.0" }
      end

      private def __kind = KIND
    end

    %w[DH DSA].each do |name|
      const_set(name, Class.new(PKey) { define_method(:initialize) { |*| raise NotImplementedError, "OpenSSL::PKey::#{name} is not in Boule yet" } })
    end

    module_function

    def read(key, password = nil, &)
      private_der, public_der = Native.key_of(key, password, &)
      (Native.key_kind(public_der) == :RSA ? RSA : EC).new(private_der || public_der)
    end

    def generate_key(kind, options = {})
      raise NotImplementedError, "OpenSSL::PKey.generate_key of #{kind} is not in Boule yet" unless String === kind && kind.casecmp?("RSA")
      options = options.to_h { |name, value| [name.to_s, value] }
      raise NotImplementedError, "RSA keys with another exponent than 65537 are not in Boule yet" if (options["rsa_keygen_pubexp"] || 65537).to_i != 65537
      RSA.new(Native.generate_key(:RSA, (options["rsa_keygen_bits"] || 2048).to_i.to_s))
    end
  end

  class << Native
    # What a program gave as a key, as [PKCS #8 or nil, SubjectPublicKeyInfo]
    def key_of(given, password, wanted = nil, &)
      text = contents(given).b
      found = key_in(text, password, &) or raise PKey::PKeyError, "Could not parse PKey"
      private_der, public_der = found
      raise PKey::PKeyError, "Could not parse PKey" unless kind = key_kind(public_der ||= public_half(private_der))
      raise PKey::PKeyError, "incorrect pkey type: #{kind == :RSA ? "rsaEncryption" : "id-ecPublicKey"}" if wanted && kind != wanted
      if kind == :EC && private_der.nil?
        # .NET would only notice when the key is used that the point is not on the curve, and does not read the shorter forms
        algorithm, bytes = ASN1.decode(public_der).value
        long = point(algorithm.value[1].oid, bytes.value) or raise PKey::PKeyError, "Could not parse PKey"
        public_der = sequence(algorithm.to_der, ASN1::BitString.new(long).to_der) if long != bytes.value
      end
      [private_der, public_der]
    rescue ASN1::ASN1Error, NoMethodError
      raise PKey::PKeyError, "Could not parse PKey"
    end

    # :RSA, :EC or nil, of a SubjectPublicKeyInfo or PKCS #8
    def key_kind(der)
      fields = ASN1.decode(der).value
      fields = fields.drop(1) if ASN1::Integer === fields[0]
      kind = fields[0].value[0]
      { "1.2.840.113549.1.1.1" => :RSA, "1.2.840.10045.2.1" => :EC }[kind.oid] or
        raise NotImplementedError, "keys of the kind #{kind.sn || kind.oid} are not in Boule yet, only RSA and elliptic curves"
    end

    def curve?(name) = PKey::EC.builtin_curves.any? { |curve, _| curve == name }

    def password(given, new = false)
      given = yield(new) if given.nil? && block_given?
      raise PKey::PKeyError, "the key needs a password" if given.nil?
      Primitive.str(given)
    end

    # The key that OpenSSL makes of a password for its old format
    def old_key(cipher, password, iv)
      made = last = "".b
      made += last = Digest.digest("MD5", last + password.b + iv.byteslice(0, 8)) while made.bytesize < cipher.key_len
      made.byteslice(0, cipher.key_len)
    end

    # What stands in front of a hash in an RSA signature: DigestInfo of PKCS #1
    def digest_info(name)
      return "".b if name.nil?
      size = Digest.new(name).digest_length
      algorithm = ASN1.Sequence([ASN1.ObjectId(name), ASN1.Null(nil)]).to_der
      [0x30, algorithm.bytesize + size + 2].pack("C2") << algorithm << [4, size].pack("C2")
    end

    private

    def key_in(text, password, &)
      if !der?(text) && text.include?("-----BEGIN ")
        text.scan(/-----BEGIN ([A-Z0-9 ]+)-----[ \t]*\r?\n(.*?)-----END \1-----/mn) do |kind, body|
          if body.include?("Proc-Type:")
            name, iv = body[/^DEK-Info: *(\S+)/, 1].to_s.split(",")
            raise PKey::PKeyError, "Could not parse PKey" if iv.nil?
            cipher = Cipher.new(name).decrypt
            iv = [iv].pack("H*")
            begin
              cipher.key = old_key(cipher, password(password, &), iv)
              cipher.iv = iv
              der = cipher.update(body.sub(/\A.*?\n\r?\n/m, "").unpack1("m")) + cipher.final
            rescue Cipher::CipherError, ArgumentError
              raise PKey::PKeyError, "Could not parse PKey: bad decrypt"
            end
          else
            der = body.unpack1("m")
          end
          case kind
          when "PRIVATE KEY" then return [der, nil]
          when "ENCRYPTED PRIVATE KEY" then return [open_key(der, password(password, &)), nil]
          when "RSA PRIVATE KEY", "EC PRIVATE KEY" then return [wrapped(der), nil]
          when "PUBLIC KEY" then return [nil, der]
          when "RSA PUBLIC KEY" then return [nil, rsa_public(der)]
          end
        end
        return nil
      end
      fields = ASN1.decode(text).value
      return nil unless Array === fields
      first = fields[0]
      if ASN1::Integer === first
        case fields[1]
        when ASN1::Sequence then [text, nil]
        when ASN1::Integer then fields.size == 2 ? [nil, rsa_public(text)] : [wrapped(text), nil]
        else [wrapped(text), nil]
        end
      elsif ASN1::BitString === fields[1] then [nil, text]
      elsif ASN1::OctetString === fields[1] then [open_key(text, password(password, &)), nil]
      end
    end

    def open_key(der, password)
      decrypt_key(der, password) or raise PKey::PKeyError, "Could not parse PKey: bad decrypt"
    end

    def rsa_algorithm = ASN1.Sequence([ASN1.ObjectId("rsaEncryption"), ASN1.Null(nil)])
    def rsa_public(der) = ASN1.Sequence([rsa_algorithm, ASN1.BitString(der)]).to_der

    # PKCS #8 of what OpenSSL calls a traditional key
    def wrapped(der)
      fields = ASN1.decode(der).value
      return ASN1.Sequence([ASN1.Integer(0), rsa_algorithm, ASN1.OctetString(der)]).to_der if fields.size > 6
      curve = fields.find { |x| x.tag_class == :CONTEXT_SPECIFIC && x.tag == 0 } or raise ASN1::ASN1Error, "missing curve"
      ASN1.Sequence([ASN1.Integer(0), ASN1.Sequence([ASN1.ObjectId("id-ecPublicKey"), curve.value[0]]), ASN1.OctetString(der)]).to_der
    end
  end
end
