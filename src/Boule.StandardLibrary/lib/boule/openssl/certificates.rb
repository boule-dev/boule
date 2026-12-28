# OpenSSL::X509::Certificate, Request and CRL: fields that Ruby takes out of DER and puts together again. Follows ext/openssl/ossl_x509*.c.
module OpenSSL
  module X509
    # What is signed: a body, the algorithm, and the signature
    module Signed
      def signature_algorithm
        raise OpenSSLError, "OBJ_obj2txt" if @__algorithm.nil?
        ASN1.decode(@__algorithm).value[0].then { |x| x.ln || x.oid }
      end

      def sign(key, digest)
        Native.expect(key, PKey::PKey, "OpenSSL/EVP_PKEY")
        raise ArgumentError, "private key is needed" unless key.private?
        name = digest.nil? ? "SHA256" : Native.digest_name(digest)
        __change
        @__algorithm = Native.signature_algorithm(key, name)
        @__signature = key.sign(name, __body)
        self
      rescue PKey::PKeyError => e
        raise __error, e.message
      end

      def verify(key)
        Native.expect(key, PKey::PKey, "OpenSSL/EVP_PKEY")
        raise __error, "unknown signature algorithm" if @__algorithm.nil?
        return false if @__der && @__inner && @__inner != @__algorithm # only the one in the body is signed
        kind, digest, options = Native.signed_with(@__algorithm)
        raise __error, "unknown signature algorithm" if kind.nil?
        raise __error, "wrong public key type" if kind != key.class
        raise __error, "invalid bit string bits left" if @__der && @__unused != 0
        begin
          key.verify(digest, @__signature, __body, options)
        rescue PKey::PKeyError => e
          raise __error, e.message
        end
      end

      def to_der
        return @__der.dup if @__der
        body = __body
        raise __error, "illegal zero content" if @__algorithm.nil?
        Native.sequence(body, @__algorithm, ASN1::BitString.new(@__signature).to_der)
      end

      def to_pem = Native.pem(__pem[0], to_der)
      alias to_s to_pem

      def initialize_copy(other)
        # Lists are changed in place, and what is in them can be changed, too
        @__extensions = @__extensions.map(&:dup) if @__extensions
        @__attributes = @__attributes.map(&:dup) if @__attributes
        @__revoked = @__revoked.map(&:dup) if @__revoked
        self
      end

      private

      # Reads DER or PEM into @__der, and gives the parts of the body
      def __open(given)
        text = Native.contents(given)
        @__der = (Native.pem_blocks(text, *__pem).first || text).b
        raise __error, "PEM_read_bio_X509#{__short_name}: no start line (Expecting: #{__pem[0]})" unless @__der.start_with?("\x30".b)
        whole, stop = Native.read_one(@__der)
        @__der = @__der.byteslice(0, stop)
        body, algorithm, signature, more = whole.value
        raise ASN1::ASN1Error, "wrong tag" if more || !(ASN1::BitString === signature && ASN1::Sequence === algorithm && ASN1::ObjectId === algorithm.value[0] && ASN1::Sequence === body)
        # In requests nothing else covers the algorithm's parameters, so at least their form has to be right
        parameters = algorithm.value[1]
        if parameters&.tag_class == :UNIVERSAL && (parameters.tag == 0 || Array === parameters.value != [ASN1::SEQUENCE, ASN1::SET].include?(parameters.tag))
          raise ASN1::ASN1Error, "wrong tag"
        end
        @__algorithm, @__signature, @__unused = algorithm.to_der, signature.value, signature.unused_bits
        yield body.value.dup
      rescue ASN1::ASN1Error, ExtensionError, AttributeError, NoMethodError
        raise __error, "PEM_read_bio_X509#{__short_name}: ASN1 lib"
      end

      # As OpenSSL's messages have it
      def __short_name = { "CERTIFICATE REQUEST" => "_REQ", "X509 CRL" => "_CRL" }[__pem[0]]

      # The bytes that are signed: as they were read, or put together
      def __body = @__der ? Native.first_part(@__der) : __encoded

      # Before a field gets a new value
      def __change = @__der = nil

      def __need(field) = field || raise(__error, "illegal zero content")

      def __version(version)
        version = Native.int(version)
        raise __error, "version must be >= 0!" if version < 0
        version
      end

      def __key(key)
        PKey.read(key || raise(__error, "decode error"))
      rescue PKey::PKeyError => e
        raise __error, "decode error: #{e.message}"
      end

      # Extensions with the tag that they have here, or nothing
      def __extension_list(tag) = @__extensions.empty? ? "".b : Native.tagged(tag, Native.sequence(*@__extensions.map(&:to_der)))
    end
    private_constant :Signed

    # Things that have extensions
    module WithExtensions
      def extensions = @__extensions.map(&:dup)

      def extensions=(extensions)
        extensions = Native.list(extensions, Extension, "OpenSSL::X509::Extension")
        __change
        @__extensions = extensions.map(&:dup)
      end

      def add_extension(extension)
        Native.expect(extension, Extension, "OpenSSL/X509/EXTENSION")
        __change
        @__extensions << extension.dup
        extension
      end
    end
    private_constant :WithExtensions

    class Certificate
      include Signed
      include WithExtensions
      PEM = ["CERTIFICATE", "X509 CERTIFICATE", "TRUSTED CERTIFICATE"].freeze
      private_constant :PEM
      private def __error = CertificateError
      private def __pem = PEM

      def self.load(text)
        text = Native.text(text).b
        ders = text.include?("-----BEGIN ") ? Native.pem_blocks(text, *PEM) : [text]
        raise CertificateError, "PEM_read_bio_X509: no start line" if ders.empty?
        ders.map { |der| new(der) }
      end

      attr_reader :version

      def initialize(text = (none = true))
        @version, @__serial, @__extensions = 0, 0, []
        @__issuer = @__subject = Name.new.to_der
        return self if none
        __open(text) do |fields|
          @version = fields[0].tag_class == :CONTEXT_SPECIFIC ? fields.shift.value[0].value.to_i : 0
          serial, algorithm, issuer, times, subject, key, *rest = fields
          raise ASN1::ASN1Error, "wrong tag" unless ASN1::Sequence === key && ASN1::Integer === serial
          @__serial, @__issuer, @__subject, @__public = serial.value.to_i, issuer.to_der, subject.to_der, key.to_der
          @__from, @__to = times.value
          @__inner = algorithm.to_der
          @__more = rest.reject { |x| x.tag == 3 }.map(&:to_der).join.b
          @__extensions = (rest.find { |x| x.tag == 3 }&.value&.at(0)&.value || []).map { |x| Extension.new(x.to_der) }
          Native.certificate?(@__der) or raise ASN1::ASN1Error, "invalid certificate"
        end
        self
      end

      def serial = BN.new(@__serial)
      def subject = Name.new(@__subject)
      def issuer = Name.new(@__issuer)
      def not_before = Native.time(@__from)
      def not_after = Native.time(@__to)
      def public_key = __key(@__public)

      def version=(version)
        version = __version(version)
        __change
        @version = version
      end

      def serial=(serial)
        serial = Native.number(serial)
        __change
        @__serial = serial
      end

      def subject=(name)
        name = Native.expect(name, Name, "OpenSSL/X509/NAME").to_der
        __change
        @__subject = name
      end

      def issuer=(name)
        name = Native.expect(name, Name, "OpenSSL/X509/NAME").to_der
        __change
        @__issuer = name
      end

      def not_before=(time)
        time = Native.timestamp(time)
        __change
        @__from = time
      end

      def not_after=(time)
        time = Native.timestamp(time)
        __change
        @__to = time
      end

      def public_key=(key)
        key = Native.expect(key, PKey::PKey, "OpenSSL/EVP_PKEY").public_to_der
        __change
        @__public = key
      end

      def tbs_bytes
        __body
      rescue CertificateError => e
        raise CertificateError, "i2d_re_X509_tbs: #{e.message}"
      end

      def ==(other) = equal?(other) || Certificate === other && to_der == other.to_der

      def check_private_key(key)
        Native.expect(key, PKey::PKey, "OpenSSL/EVP_PKEY")
        public_key.public_to_der == key.public_to_der
      end

      def to_text = raise(NotImplementedError, "OpenSSL::X509::Certificate#to_text is not in Boule yet")

      private

      def __encoded
        version = @version == 0 ? "".b : Native.tagged(0, ASN1::Integer.new(@version).to_der)
        Native.sequence(
          version, ASN1::Integer.new(@__serial).to_der, __need(@__algorithm), @__issuer, Native.sequence(__need(@__from).to_der, __need(@__to).to_der),
          @__subject, __need(@__public), @__more || "".b, __extension_list(3)
        )
      end
    end

    class Request
      include Signed
      PEM = ["CERTIFICATE REQUEST", "NEW CERTIFICATE REQUEST"].freeze
      private_constant :PEM
      private def __error = RequestError
      private def instance_variables_to_inspect = []
      private def __pem = PEM

      def initialize(text = (none = true))
        @__attributes, @__subject = [], Name.new.to_der
        return self if none
        __open(text) do |version, subject, key, attributes|
          @__version, @__subject, @__public = version.value.to_i, subject.to_der, key.to_der
          @__attributes = (attributes&.value || []).map { |x| Attribute.new(x.to_der) }
        end
        self
      end

      def version = @__version || -1
      def subject = Name.new(@__subject)
      def public_key = __key(@__public)
      def attributes = @__attributes.map(&:dup)

      def version=(version)
        version = __version(version)
        raise RequestError, "X509_REQ_set_version: passed invalid argument" if version > 0
        __change
        @__version = version
      end

      def subject=(name)
        name = Native.expect(name, Name, "OpenSSL/X509/NAME").to_der
        __change
        @__subject = name
      end

      def public_key=(key)
        key = Native.expect(key, PKey::PKey, "OpenSSL/EVP_PKEY").public_to_der
        __change
        @__public = key
      end

      def attributes=(attributes)
        attributes = Native.list(attributes, Attribute, "OpenSSL::X509::Attribute")
        __change
        @__attributes = attributes.map(&:dup)
      end

      def add_attribute(attribute)
        Native.expect(attribute, Attribute, "OpenSSL/X509/ATTRIBUTE")
        __change
        @__attributes << attribute.dup
        attribute
      end

      def to_text = raise(NotImplementedError, "OpenSSL::X509::Request#to_text is not in Boule yet")

      private

      def __encoded
        Native.sequence(ASN1::Integer.new(@__version || 0).to_der, @__subject, __need(@__public), Native.tagged(0, @__attributes.map(&:to_der).sort.join.b))
      end
    end

    class Attribute
      private def instance_variables_to_inspect = []

      def initialize(oid, value = (alone = true))
        if alone
          begin
            oid, value = ASN1.decode(oid).value
            raise ASN1::ASN1Error, "wrong tag" unless ASN1::ObjectId === oid && ASN1::Set === value
          rescue ASN1::ASN1Error, NoMethodError
            raise AttributeError, "nested asn1 error (Type=X509_ATTRIBUTE)"
          end
          @__oid, @__value = oid.oid, value.to_der
        else
          self.oid, self.value = oid, value
        end
        self
      end

      def oid = (Native.object(@__oid)&.at(1) || @__oid).dup
      def value = ASN1.decode(@__value)
      def to_der = Native.sequence(ASN1::ObjectId.new(@__oid).to_der, @__value)

      def oid=(oid)
        @__oid =
          begin
            Native.oid(Native.text(oid))
          rescue ASN1::ASN1Error
            raise AttributeError, "OBJ_txt2obj: unknown object name"
          end
      end

      def value=(value)
        raise TypeError, "wrong argument (#{value.class})! (Expected kind of OpenSSL::ASN1::ASN1Data)" unless ASN1::ASN1Data === value
        value = value.to_der
        raise AttributeError, "attribute value must be ASN1::Set: nested asn1 error" unless value.getbyte(0) == 0x31
        @__value = value
      end
    end

    class CRL
      include Signed
      include WithExtensions
      PEM = ["X509 CRL"].freeze
      private_constant :PEM
      private def __error = CRLError
      private def instance_variables_to_inspect = []
      private def __pem = PEM

      def initialize(text = (none = true))
        @__revoked, @__extensions, @__issuer = [], [], Name.new.to_der
        return self if none
        __open(text) do |fields|
          @__version = fields.shift.value.to_i if ASN1::Integer === fields[0]
          algorithm, issuer, @__from, *rest = fields
          raise ASN1::ASN1Error, "wrong tag" unless Native.time?(@__from)
          @__issuer, @__inner = issuer.to_der, algorithm.to_der
          @__to = rest.shift if Native.time?(rest[0])
          @__revoked = rest.shift.value.map { |x| Revoked.new.tap { |made| made.__send__(:__read, x) } } if ASN1::Sequence === rest[0]
          @__extensions = (rest[0]&.value&.at(0)&.value || []).map { |x| Extension.new(x.to_der) }
        end
        self
      end

      def version = @__version || 0
      def issuer = Name.new(@__issuer)
      def last_update = Native.time(@__from)
      def next_update = @__to && Native.time(@__to)
      def revoked = @__revoked.map(&:dup)

      def version=(version)
        version = __version(version)
        __change
        @__version = version
      end

      def issuer=(name)
        name = Native.expect(name, Name, "OpenSSL/X509/NAME").to_der
        __change
        @__issuer = name
      end

      def last_update=(time)
        time = Native.timestamp(time)
        __change
        @__from = time
      end

      def next_update=(time)
        time = Native.timestamp(time)
        __change
        @__to = time
      end

      def revoked=(revoked)
        revoked = Native.list(revoked, Revoked, "OpenSSL::X509::Revoked")
        __change
        @__revoked = revoked.map(&:dup)
        __sort
        revoked
      end

      def add_revoked(revoked)
        Native.expect(revoked, Revoked, "OpenSSL/X509/REV")
        __change
        @__revoked << revoked.dup
        __sort
        revoked
      end

      def to_text = raise(NotImplementedError, "OpenSSL::X509::CRL#to_text is not in Boule yet")

      private

      def __sort = @__revoked = @__revoked.each_with_index.sort_by { |x, i| [x.serial.to_i, i] }.map(&:first)

      def __encoded
        Native.sequence(
          @__version ? ASN1::Integer.new(@__version).to_der : "".b, __need(@__algorithm), @__issuer, __need(@__from).to_der, @__to ? @__to.to_der : "".b,
          @__revoked.empty? ? "".b : Native.sequence(*@__revoked.map(&:to_der)), __extension_list(0)
        )
      end
    end

    class Revoked
      include WithExtensions
      private def instance_variables_to_inspect = []

      def initialize(*)
        @__serial, @__extensions = 0, []
        self
      end

      def initialize_copy(_)
        @__extensions = @__extensions.map(&:dup)
        self
      end

      def serial = BN.new(@__serial)
      def time = Native.time(@__time)

      def serial=(serial)
        @__serial = Native.number(serial)
      end

      def time=(time)
        @__time = Native.timestamp(time)
      end

      def to_der
        raise RevokedError, "illegal zero content" if @__time.nil?
        extensions = @__extensions.empty? ? "".b : Native.sequence(*@__extensions.map(&:to_der))
        Native.sequence(ASN1::Integer.new(@__serial).to_der, @__time.to_der, extensions)
      end

      private

      def __change = nil

      def __read(data)
        serial, @__time, extensions = data.value
        raise ASN1::ASN1Error, "wrong tag" unless ASN1::Integer === serial && Native.time?(@__time)
        @__serial = serial.value.to_i
        @__extensions = (extensions&.value || []).map { |x| Extension.new(x.to_der) }
      end
    end
  end

  class << Native
    def sequence(*parts)
      body = parts.join.b
      header(0, ASN1::SEQUENCE, true, body.bytesize) << body
    end

    # Bytes behind a tag of their own
    def tagged(tag, body) = header(0x80, tag, true, body.bytesize) << body

    def list(given, kind, name)
      raise TypeError, "wrong argument type #{given.class} (expected Array)" unless Array === given
      wrong = given.find { |x| !(kind === x) }
      raise TypeError, "wrong argument (#{wrong.class})! (Expected kind of #{name})" unless wrong.nil?
      given
    end

    def time?(data) = ASN1::UTCTime === data || ASN1::GeneralizedTime === data
    def time(data) = data ? Time.at(data.value).utc : raise(ASN1::ASN1Error, "ASN1_TIME_to_tm")

    # The kind of time that certificates have to use for a year
    def timestamp(time)
      raise TypeError, "can't convert nil into Integer" if time.nil?
      time = Time.at(Time === time ? time.to_i : Kernel.Integer(time)).utc
      time.year.between?(1950, 2049) ? ASN1::UTCTime.new(time) : ASN1::GeneralizedTime.new(time)
    end

    # The DER that says how something is signed
    def signature_algorithm(key, digest)
      if PKey::RSA === key
        name = digest.start_with?("SHA512-") ? digest.tr("-", "/") : digest
        ASN1.Sequence([ASN1.ObjectId("RSA-#{name}"), ASN1.Null(nil)]).to_der
      else
        name = digest.start_with?("SHA3-") ? "ecdsa_with_#{digest}" : "ecdsa-with-#{digest}"
        ASN1.Sequence([ASN1.ObjectId(name)]).to_der
      end
    rescue ASN1::ASN1Error
      raise PKey::PKeyError, "invalid digest: #{digest}"
    end

    # The other way: class of the key, digest, and options for PKey#verify. nil if this does not know the algorithm.
    def signed_with(der)
      algorithm, parameters = ASN1.decode(der).value
      long = algorithm.ln
      case algorithm.sn
      when "RSASSA-PSS"
        parts = (parameters&.value || []).to_h { |x| [x.tag, x.value[0]] }
        digest = parts[0] ? parts[0].value[0].value : "SHA1"
        mask = parts[1] ? parts[1].value[1].value[0].value : "SHA1"
        [PKey::RSA, digest, { rsa_padding_mode: "pss", rsa_mgf1_md: mask, rsa_pss_saltlen: (parts[2] ? parts[2].value.to_i : 20).to_s }]
      when /\Aecdsa-with-(SHA\d+)\z/ then [PKey::EC, $1]
      when "RSA-SHA1-2" then [PKey::RSA, "SHA1"]
      when /\ARSA-(MD5|SHA\d+|SHA512\/\d+|RIPEMD160)\z/ then [PKey::RSA, $1.tr("/", "-")]
      else
        case long
        when /\Aecdsa_with_(.+)\z/ then [PKey::EC, $1]
        when /\ARSA-(SHA3-\d+)\z/ then [PKey::RSA, $1]
        end
      end
    rescue NoMethodError
      nil
    end
  end
end
