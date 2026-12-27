# OpenSSL::PKey for RSA and elliptic curves. A key is the DER of its private or public half, and .NET computes with it.
module OpenSSL
  module PKey
    class PKeyError < OpenSSLError; end

    class PKey
      def initialize(*) = raise(NotImplementedError, "OpenSSL::PKey::PKey is an abstract class")

      def private? = !@__private.nil?
      def public? = true
      def inspect = "#<#{self.class}:0x#{(object_id * 8).to_s(16).rjust(16, "0")} oid=#{oid}>"
      def public_to_der = @__public.dup
      def public_to_pem = Native.pem("PUBLIC KEY", @__public)

      def private_to_der(cipher = nil, _password = nil)
        raise PKeyError, "the key is not private" unless private?
        __plain(cipher)
        @__private.dup
      end

      def private_to_pem(cipher = nil, password = nil) = Native.pem("PRIVATE KEY", private_to_der(cipher, password))

      def compare?(other)
        raise TypeError, "cannot match different PKey types" if other.class != self.class
        public_to_der == other.public_to_der
      end

      def sign(digest, data, options = nil)
        raise ArgumentError, "private key is needed" unless private?
        __no_options(options)
        Native.sign(__kind, @__private, Native.digest_name(digest), Primitive.str(data))
      end

      def verify(digest, signature, data, options = nil)
        __no_options(options)
        Native.verify(__kind, @__public, Native.digest_name(digest), Primitive.str(signature), Primitive.str(data))
      end

      %i[sign_raw verify_raw verify_recover derive encrypt decrypt to_text raw_private_key raw_public_key].each do |method|
        define_method(method) { |*| raise NotImplementedError, "OpenSSL::PKey##{method} is not in Boule yet" }
      end

      def initialize_copy(_) = self

      private

      # The two halves: PKCS #8 or nil, and SubjectPublicKeyInfo
      def __keep(private_der, public_der)
        @__private, @__public = private_der, public_der
      end

      def __plain(cipher)
        raise NotImplementedError, "encrypting a private key is not in Boule yet" unless cipher.nil?
      end

      def __no_options(options)
        raise NotImplementedError, "options for signatures are not in Boule yet" unless options.nil? || options.empty?
      end
    end

    class RSA < PKey
      KIND = :RSA
      PARTS = %i[n e d p q dmp1 dmq1 iqmp].freeze
      private_constant :KIND, :PARTS

      def initialize(key = (none = true), password = nil)
        raise PKeyError, "incomplete RSA" if none
        __keep(*Native.key_of(key, password, KIND))
      end

      def oid = "rsaEncryption"

      PARTS.each_with_index { |name, i| define_method(name) { __numbers[i] } }

      def to_der(cipher = nil, _password = nil)
        __plain(cipher)
        private? ? ASN1.decode(@__private).value[2].value : public_to_der
      end

      def to_pem(cipher = nil, _password = nil)
        __plain(cipher)
        private? ? Native.pem("RSA PRIVATE KEY", to_der) : public_to_pem
      end
      alias export to_pem
      alias to_s to_pem

      private

      def __kind = KIND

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
        end

        def to_der = ASN1::ObjectId.new(@curve_name).to_der
        def ==(other) = Group === other && curve_name == other.curve_name
        alias eql? ==
      end

      class Point
        class Error < OpenSSLError; end

        def initialize(*) = raise(NotImplementedError, "OpenSSL::PKey::EC::Point is not in Boule yet")
      end

      def self.generate(curve)
        name = Group === curve ? curve.curve_name : Group.new(curve).curve_name
        new(Native.generate_key(KIND, Native.oid(name)))
      end

      def initialize(key = (none = true), password = nil)
        raise NotImplementedError, "an empty OpenSSL::PKey::EC is not in Boule" if none
        __keep(*Native.key_of(key, password, KIND))
      end

      def oid = "id-ecPublicKey"
      def group = Group.new(ASN1.decode(@__public).value[0].value[1].value)
      alias private_key? private?
      alias public_key? public?

      def private_key = private? ? BN.new(ASN1.decode(ASN1.decode(@__private).value[2].value).value[1].value, 2) : nil

      def to_der(cipher = nil, _password = nil)
        __plain(cipher)
        return public_to_der unless private?
        version, secret, = ASN1.decode(ASN1.decode(@__private).value[2].value).value
        point = ASN1.decode(@__public).value[1].value
        ASN1.Sequence([version, secret, ASN1.ObjectId(group.curve_name, 0, :EXPLICIT), ASN1.BitString(point, 1, :EXPLICIT)]).to_der
      end

      def to_pem(cipher = nil, _password = nil)
        __plain(cipher)
        private? ? Native.pem("EC PRIVATE KEY", to_der) : public_to_pem
      end
      alias export to_pem
      alias to_s to_pem

      def public_key = raise(NotImplementedError, "OpenSSL::PKey::EC#public_key is not in Boule yet")

      private def __kind = KIND
    end

    %w[DH DSA].each do |name|
      const_set(name, Class.new(PKey) { define_method(:initialize) { |*| raise NotImplementedError, "OpenSSL::PKey::#{name} is not in Boule yet" } })
    end

    module_function

    def read(key, password = nil)
      private_der, public_der = Native.key_of(key, password)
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
    def key_of(given, password, wanted = nil)
      text = contents(given).b
      found = key_in(text, password) or raise PKey::PKeyError, "Could not parse PKey"
      private_der, public_der = found
      raise PKey::PKeyError, "Could not parse PKey" unless kind = key_kind(public_der ||= public_half(private_der))
      raise PKey::PKeyError, "incorrect pkey type: #{kind == :RSA ? "rsaEncryption" : "id-ecPublicKey"}" if wanted && kind != wanted
      [private_der, public_der]
    rescue ASN1::ASN1Error, NoMethodError
      raise PKey::PKeyError, "Could not parse PKey"
    end

    # :RSA, :EC or nil, of a SubjectPublicKeyInfo or PKCS #8
    def key_kind(der)
      fields = ASN1.decode(der).value
      fields = fields.drop(1) if ASN1::Integer === fields[0]
      { "1.2.840.113549.1.1.1" => :RSA, "1.2.840.10045.2.1" => :EC }[fields[0].value[0].oid]
    end

    private

    def key_in(text, password)
      if text.include?("-----BEGIN ")
        text.scan(/-----BEGIN ([A-Z0-9 ]+)-----[ \t]*\r?\n(.*?)-----END \1-----/mn) do |kind, body|
          raise NotImplementedError, "private keys that OpenSSL encrypted in the old format are not in Boule yet" if body.include?("Proc-Type:")
          der = body.unpack1("m")
          case kind
          when "PRIVATE KEY" then return [der, nil]
          when "ENCRYPTED PRIVATE KEY" then return [open_key(der, password), nil]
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
      elsif ASN1::OctetString === fields[1] then [open_key(text, password), nil]
      end
    end

    def open_key(der, password)
      raise PKey::PKeyError, "Could not parse PKey: the key needs a password" if password.nil?
      decrypt_key(der, Primitive.str(password)) or raise PKey::PKeyError, "Could not parse PKey: bad decrypt"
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
