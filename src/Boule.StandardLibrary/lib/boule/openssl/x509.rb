# OpenSSL::X509: certificates and names are DER that Ruby takes apart. .NET checks chains and signatures.
module OpenSSL
  module X509
    {
      V_OK: 0, V_ERR_UNSPECIFIED: 1, V_ERR_UNABLE_TO_GET_ISSUER_CERT: 2, V_ERR_UNABLE_TO_GET_CRL: 3, V_ERR_UNABLE_TO_DECRYPT_CERT_SIGNATURE: 4,
      V_ERR_UNABLE_TO_DECRYPT_CRL_SIGNATURE: 5, V_ERR_UNABLE_TO_DECODE_ISSUER_PUBLIC_KEY: 6, V_ERR_CERT_SIGNATURE_FAILURE: 7,
      V_ERR_CRL_SIGNATURE_FAILURE: 8, V_ERR_CERT_NOT_YET_VALID: 9, V_ERR_CERT_HAS_EXPIRED: 10, V_ERR_CRL_NOT_YET_VALID: 11,
      V_ERR_ERROR_IN_CERT_NOT_BEFORE_FIELD: 13, V_ERR_ERROR_IN_CERT_NOT_AFTER_FIELD: 14, V_ERR_CRL_HAS_EXPIRED: 12,
      V_ERR_ERROR_IN_CRL_NEXT_UPDATE_FIELD: 16, V_ERR_OUT_OF_MEM: 17, V_ERR_DEPTH_ZERO_SELF_SIGNED_CERT: 18,
      V_ERR_SELF_SIGNED_CERT_IN_CHAIN: 19, V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY: 20, V_ERR_UNABLE_TO_VERIFY_LEAF_SIGNATURE: 21,
      V_ERR_CERT_CHAIN_TOO_LONG: 22, V_ERR_CERT_REVOKED: 23, V_ERR_INVALID_CA: 79, V_ERR_ERROR_IN_CRL_LAST_UPDATE_FIELD: 15,
      V_ERR_PATH_LENGTH_EXCEEDED: 25, V_ERR_INVALID_PURPOSE: 26, V_ERR_CERT_UNTRUSTED: 27, V_ERR_CERT_REJECTED: 28,
      V_ERR_SUBJECT_ISSUER_MISMATCH: 29, V_ERR_AKID_SKID_MISMATCH: 30, V_ERR_AKID_ISSUER_SERIAL_MISMATCH: 31, V_ERR_KEYUSAGE_NO_CERTSIGN: 32,
      V_ERR_UNABLE_TO_GET_CRL_ISSUER: 33, V_ERR_UNHANDLED_CRITICAL_EXTENSION: 34, V_ERR_KEYUSAGE_NO_CRL_SIGN: 35,
      V_ERR_UNHANDLED_CRITICAL_CRL_EXTENSION: 36, V_ERR_INVALID_NON_CA: 37, V_ERR_PROXY_PATH_LENGTH_EXCEEDED: 38,
      V_ERR_KEYUSAGE_NO_DIGITAL_SIGNATURE: 39, V_ERR_PROXY_CERTIFICATES_NOT_ALLOWED: 40, V_ERR_INVALID_EXTENSION: 41,
      V_ERR_INVALID_POLICY_EXTENSION: 42, V_ERR_NO_EXPLICIT_POLICY: 43, V_ERR_DIFFERENT_CRL_SCOPE: 44, V_ERR_UNSUPPORTED_EXTENSION_FEATURE: 45,
      V_ERR_UNNESTED_RESOURCE: 46, V_ERR_PERMITTED_VIOLATION: 47, V_ERR_EXCLUDED_VIOLATION: 48, V_ERR_SUBTREE_MINMAX: 49,
      V_ERR_APPLICATION_VERIFICATION: 50, V_ERR_UNSUPPORTED_CONSTRAINT_TYPE: 51, V_ERR_UNSUPPORTED_CONSTRAINT_SYNTAX: 52,
      V_ERR_UNSUPPORTED_NAME_SYNTAX: 53, V_ERR_PATH_LOOP: 55, V_ERR_SUITE_B_INVALID_VERSION: 56, V_ERR_CRL_PATH_VALIDATION_ERROR: 54,
      V_ERR_SUITE_B_INVALID_CURVE: 58, V_ERR_SUITE_B_INVALID_SIGNATURE_ALGORITHM: 59, V_ERR_SUITE_B_INVALID_ALGORITHM: 57,
      V_ERR_SUITE_B_CANNOT_SIGN_P_384_WITH_P_256: 61, V_ERR_HOSTNAME_MISMATCH: 62, V_ERR_SUITE_B_LOS_NOT_ALLOWED: 60,
      V_ERR_IP_ADDRESS_MISMATCH: 64, V_ERR_DANE_NO_MATCH: 65, V_ERR_EMAIL_MISMATCH: 63, V_ERR_EE_KEY_TOO_SMALL: 66, V_ERR_CA_KEY_TOO_SMALL: 67,
      V_ERR_CA_MD_TOO_WEAK: 68, V_ERR_INVALID_CALL: 69, V_ERR_STORE_LOOKUP: 70, V_ERR_NO_VALID_SCTS: 71, V_ERR_PROXY_SUBJECT_NAME_VIOLATION: 72,
      V_ERR_OCSP_VERIFY_NEEDED: 73, V_ERR_OCSP_VERIFY_FAILED: 74, V_ERR_OCSP_CERT_UNKNOWN: 75, V_FLAG_USE_CHECK_TIME: 2, V_FLAG_CRL_CHECK: 4,
      V_FLAG_CRL_CHECK_ALL: 8, V_FLAG_IGNORE_CRITICAL: 16, V_FLAG_X509_STRICT: 32, V_FLAG_ALLOW_PROXY_CERTS: 64, V_FLAG_POLICY_CHECK: 128,
      V_FLAG_EXPLICIT_POLICY: 256, V_FLAG_INHIBIT_ANY: 512, V_FLAG_INHIBIT_MAP: 1024, V_FLAG_NOTIFY_POLICY: 2048,
      V_FLAG_EXTENDED_CRL_SUPPORT: 4096, V_FLAG_USE_DELTAS: 8192, V_FLAG_CHECK_SS_SIGNATURE: 16384, V_FLAG_TRUSTED_FIRST: 32768,
      V_FLAG_SUITEB_128_LOS_ONLY: 65536, V_FLAG_SUITEB_192_LOS: 131072, V_FLAG_SUITEB_128_LOS: 196608, V_FLAG_PARTIAL_CHAIN: 524288,
      V_FLAG_NO_ALT_CHAINS: 1048576, V_FLAG_NO_CHECK_TIME: 2097152, PURPOSE_SSL_CLIENT: 1, PURPOSE_SSL_SERVER: 2, PURPOSE_NS_SSL_SERVER: 3,
      PURPOSE_SMIME_SIGN: 4, PURPOSE_SMIME_ENCRYPT: 5, PURPOSE_CRL_SIGN: 6, PURPOSE_ANY: 7, PURPOSE_OCSP_HELPER: 8, PURPOSE_TIMESTAMP_SIGN: 9,
      TRUST_COMPAT: 1, TRUST_SSL_CLIENT: 2, TRUST_SSL_SERVER: 3, TRUST_EMAIL: 4, TRUST_OBJECT_SIGN: 5, TRUST_OCSP_SIGN: 6,
      TRUST_OCSP_REQUEST: 7, TRUST_TSA: 8
    }.each { |name, value| const_set(name, value) }
    DEFAULT_CERT_AREA, DEFAULT_CERT_DIR, DEFAULT_CERT_FILE = *Native.default_places
    DEFAULT_PRIVATE_DIR = "#{DEFAULT_CERT_AREA}/private"
    DEFAULT_CERT_DIR_ENV = "SSL_CERT_DIR"
    DEFAULT_CERT_FILE_ENV = "SSL_CERT_FILE"

    class AttributeError < OpenSSLError; end
    class CertificateError < OpenSSLError; end
    class CRLError < OpenSSLError; end
    class ExtensionError < OpenSSLError; end
    class NameError < OpenSSLError; end
    class RequestError < OpenSSLError; end
    class RevokedError < OpenSSLError; end
    class StoreError < OpenSSLError; end

    # These cannot be made yet
    %w[Attribute CRL ExtensionFactory Request Revoked].each do |name|
      const_set(name, Class.new { define_method(:initialize) { |*| raise NotImplementedError, "OpenSSL::X509::#{name} is not in Boule yet" } })
    end

    class Name
      include Comparable

      DEFAULT_OBJECT_TYPE = ASN1::UTF8STRING
      OBJECT_TYPE_TEMPLATE = Hash.new(ASN1::UTF8STRING).update(
        "C" => ASN1::PRINTABLESTRING, "countryName" => ASN1::PRINTABLESTRING, "serialNumber" => ASN1::PRINTABLESTRING,
        "dnQualifier" => ASN1::PRINTABLESTRING, "DC" => ASN1::IA5STRING, "domainComponent" => ASN1::IA5STRING, "emailAddress" => ASN1::IA5STRING
      ).freeze
      COMPAT, RFC2253, ONELINE, MULTILINE = 0, 17892119, 8520479, 44302342

      # One part: number of its attribute, bytes, type of string, and the set it is in
      Entry = Struct.new(:oid, :text, :type, :set)
      private_constant :Entry

      def initialize(given = nil, template = nil)
        @__entries = []
        return if given.nil?
        if list = Array.try_convert(given)
          template = OBJECT_TYPE_TEMPLATE if template.nil?
          list.each do |oid, value, type|
            add_entry(oid, value, type.nil? ? template[oid] : type)
          end
        else
          __read(Native.der(given))
        end
      end

      def initialize_copy(other)
        @__entries = other.instance_variable_get(:@__entries).map(&:dup)
        self
      end

      def add_entry(oid, value, type = nil, loc: -1, set: 0)
        oid, value = Primitive.str(oid), Primitive.str(value)
        type = OBJECT_TYPE_TEMPLATE[oid] if type.nil?
        number =
          begin
            Native.oid(oid)
          rescue ASN1::ASN1Error
            raise NameError, "X509_NAME_add_entry_by_txt: invalid field name (name=#{oid})"
          end
        loc, set = Primitive.int(loc), Primitive.int(set)
        loc = @__entries.size if loc < 0 || loc > @__entries.size
        group =
          if set == -1 && loc > 0 then @__entries[loc - 1].set
          elsif set == 1 && loc < @__entries.size then @__entries[loc].set
          else Object.new
          end
        @__entries.insert(loc, Entry.new(number, value.b, Primitive.int(type), group))
        self
      end

      def to_a = @__entries.map { |e| [__short(e.oid), e.text.dup, e.type] }

      def to_der
        sets = @__entries.chunk_while { |a, b| a.set.equal?(b.set) }.map do |entries|
          ASN1::Set.new(entries.map { |e| ASN1::Sequence.new([ASN1::ObjectId.new(e.oid), __string(e)]).to_der }.sort)
        end
        ASN1::Sequence.new(sets).to_der
      end

      def to_s(format = nil)
        return @__entries.map { |e| "/#{__short(e.oid)}=#{__escaped(e.text)}" }.join if format.nil?
        case format = Primitive.int(format)
        when COMPAT then __joined(", ") { |e| "#{__short(e.oid)}=#{__escaped(e.text)}" }
        when RFC2253 then __joined(",", true) { |e| "#{__short(e.oid)}=#{__rfc2253(e, true)}" }
        when ONELINE then __joined(", ") { |e| "#{__short(e.oid)} = #{__rfc2253(e, true, true)}" }
        when MULTILINE
          @__entries.map { |e| "#{(Native.object(e.oid)&.at(2) || e.oid).ljust(25)} = #{__utf8(e).gsub(/[\0-\x1f\x7f]/) { |c| "\\%02X" % c.ord }}" }.join("\n")
        else raise NotImplementedError, "OpenSSL::X509::Name#to_s with this format is not in Boule yet"
        end
      end

      def to_utf8 = __joined(",", true) { |e| "#{__short(e.oid)}=#{__rfc2253(e, false)}" }
      def inspect = "#<#{self.class} #{to_utf8}>"

      # As X509_NAME_cmp: letters are the same in either case, and spaces count once
      def cmp(other)
        return nil unless Name === other
        mine, theirs = [self, other].map { |x| x.__send__(:__canonical) }
        order = mine.bytesize <=> theirs.bytesize
        order == 0 ? mine <=> theirs : order
      end
      alias <=> cmp
      def eql?(other) = Name === other && cmp(other) == 0
      def hash = ::Digest::SHA1.digest(__canonical).unpack1("V")
      def hash_old = ::Digest::MD5.digest(to_der).unpack1("V")

      private

      def __read(der)
        name = ASN1.decode(der)
        raise NameError, "wrong tag" unless ASN1::Sequence === name
        name.value.each do |set|
          raise NameError, "wrong tag" unless ASN1::Set === set
          group = Object.new
          set.value.each do |pair|
            oid, value = pair.value
            raise NameError, "wrong tag" unless ASN1::ObjectId === oid && String === value.value
            @__entries << Entry.new(oid.oid, value.value.b, value.tag, group)
          end
        end
      rescue ASN1::ASN1Error => e
        raise NameError, e.message
      end

      def __short(oid) = Native.object(oid)&.at(1) || oid
      def __string(entry) = Native.header(0, entry.type, false, entry.text.bytesize) << entry.text

      def __utf8(entry)
        text =
          case entry.type
          when ASN1::BMPSTRING then entry.text.dup.force_encoding("UTF-16BE").encode("UTF-8", invalid: :replace, undef: :replace)
          when ASN1::UNIVERSALSTRING then entry.text.dup.force_encoding("UTF-32BE").encode("UTF-8", invalid: :replace, undef: :replace)
          when ASN1::UTF8STRING then entry.text.dup.force_encoding("UTF-8")
          else entry.text.dup.force_encoding("ISO-8859-1").encode("UTF-8")
          end
        text.scrub
      end

      def __escaped(text) = text.gsub(/[^ -~]/n) { |c| "\\x%02X" % c.ord }

      def __rfc2253(entry, ascii, quotes = false)
        text = __utf8(entry)
        special = text.match?(/\A[ #]|[,+"\\<>;]| \z/)
        text = text.gsub(/[\0-\x1f\x7f]/) { |c| "\\%02X" % c.ord }
        text = text.gsub(/[^\0-\x7f]/) { |c| c.bytes.map { |b| "\\%02X" % b }.join } if ascii
        return text unless special
        return "\"#{text.gsub(/["\\](?!\h\h)/) { "\\#{$&}" }}\"" if quotes
        text.gsub(/[,+"<>;]|\\(?!\h\h)/) { "\\#{$&}" }.sub(/\A[ #]/) { "\\#{$&}" }.sub(/(?<!\\) \z/, "\\ ")
      end

      # Entries of one set are joined with +
      def __joined(between, backwards = false)
        sets = @__entries.chunk_while { |a, b| a.set.equal?(b.set) }.map { |all| (backwards ? all.reverse : all).map { |e| yield e }.join(between == "," ? "+" : " + ") }
        (backwards ? sets.reverse : sets).join(between)
      end

      def __canonical
        sets = @__entries.chunk_while { |a, b| a.set.equal?(b.set) }.map do |entries|
          parts = entries.map do |e|
            string =
              if e.type.between?(ASN1::NUMERICSTRING, ASN1::PRINTABLESTRING) || [12, 20, 22, 28, 30].include?(e.type)
                ASN1::UTF8String.new(__utf8(e).b.gsub(/\A[ \t-\r]+|[ \t-\r]+\z/n, "").gsub(/[ \t-\r]+/n, " ").downcase(:ascii)).to_der
              else
                __string(e)
              end
            ASN1::Sequence.new([ASN1::ObjectId.new(e.oid), string]).to_der
          end
          ASN1::Set.new(parts.sort).to_der
        end
        sets.join.b
      end
    end

    class Extension
      def initialize(oid, value = (alone = true), critical = false)
        if alone
          whole = ASN1.decode(oid)
          oid, *rest = whole.value
          raise ExtensionError, "d2i_X509_EXTENSION" unless ASN1::ObjectId === oid && ASN1::OctetString === rest.last
          @__oid, @__critical, @__value = oid.oid, rest.size > 1 && rest[0].value, rest.last.value
        else
          self.oid, self.value, self.critical = oid, value, critical
        end
      rescue ASN1::ASN1Error => e
        raise ExtensionError, e.message
      end

      def oid = (Native.object(@__oid)&.at(1) || @__oid).dup
      def value_der = @__value.dup
      def critical? = @__critical

      def oid=(oid)
        @__oid = Native.oid(Primitive.str(oid))
      end

      def value=(value)
        @__value = Native.der(value).b
      end

      def critical=(critical)
        @__critical = !!critical
      end

      def to_der
        ASN1::Sequence.new([ASN1::ObjectId.new(@__oid), *(ASN1::Boolean.new(true) if @__critical), ASN1::OctetString.new(@__value)]).to_der
      end

      # The value in words, for the kinds that most certificates have. Others are given as they are.
      def value
        case oid
        when "basicConstraints"
          ca, length = ASN1.decode(@__value).value.then { |x| ASN1::Boolean === x[0] ? [x[0].value, x[1]] : [false, x[0]] }
          "CA:#{ca ? "TRUE" : "FALSE"}#{", pathlen:#{length.value.to_i}" if length}"
        when "keyUsage"
          bits = ASN1.decode(@__value).value.unpack1("B*")
          ["Digital Signature", "Non Repudiation", "Key Encipherment", "Data Encipherment", "Key Agreement", "Certificate Sign", "CRL Sign",
            "Encipher Only", "Decipher Only"].select.with_index { |_, i| bits[i] == "1" }.join(", ")
        when "extendedKeyUsage" then ASN1.decode(@__value).value.map { |x| x.ln || x.oid }.join(", ")
        when "subjectKeyIdentifier" then __hex(ASN1.decode(@__value).value)
        when "authorityKeyIdentifier"
          parts = ASN1.decode(@__value).value
          key = parts.find { |x| x.tag == 0 }
          return @__value.dup if parts.size != 1 || !key
          __hex(key.value)
        when "subjectAltName", "issuerAltName" then ASN1.decode(@__value).value.map { |x| __general_name(x) }.join(", ")
        else @__value.dup
        end
      rescue ASN1::ASN1Error, NoMethodError
        @__value.dup
      end

      private

      def __hex(bytes) = bytes.unpack1("H*").upcase.scan(/../).join(":")

      def __general_name(name)
        case name.tag
        when 1 then "email:#{name.value}"
        when 2 then "DNS:#{name.value}"
        when 4 then "DirName:#{Name.new(name.value[0].to_der).to_s(Name::COMPAT)}"
        when 6 then "URI:#{name.value}"
        when 7
          case name.value.bytesize
          when 4 then "IP Address:#{name.value.bytes.join(".")}"
          when 16 then "IP Address:#{name.value.unpack("n8").map { |x| "%X" % x }.join(":")}"
          else "IP Address:<invalid>"
          end
        when 8 then "Registered ID:#{Native.oid_of(name.value).then { |x| Native.object(x)&.at(2) || x }}"
        else "othername:<unsupported>"
        end
      end
    end

    class Certificate
      def self.load(text)
        text = Primitive.str(text).b
        ders = text.include?("-----BEGIN ") ? Native.pem_blocks(text, "CERTIFICATE", "X509 CERTIFICATE", "TRUSTED CERTIFICATE") : [text]
        raise CertificateError, "PEM_read_bio_X509: no start line" if ders.empty?
        ders.map { |der| new(der) }
      end

      def initialize(text = (none = true))
        raise NotImplementedError, "making certificates is not in Boule yet, only reading them" if none
        text = Native.contents(text)
        @__der = (Native.pem_blocks(text, "CERTIFICATE", "X509 CERTIFICATE", "TRUSTED CERTIFICATE").first || text).b
        raise CertificateError, "PEM_read_bio_X509: no start line (Expecting: CERTIFICATE)" unless @__der.start_with?("\x30".b)
        begin
          whole, stop = Native.read_one(@__der)
          @__der = @__der.byteslice(0, stop)
          body, @__algorithm, @__signature = whole.value
          fields = body.value.dup
          @__version = fields[0].tag_class == :CONTEXT_SPECIFIC ? fields.shift.value[0].value.to_i : 0
          @__serial, _, @__issuer, @__times, @__subject, @__key, *rest = fields
          raise ASN1::ASN1Error, "wrong tag" unless ASN1::BitString === @__signature && ASN1::Sequence === @__key && ASN1::Integer === @__serial
          @__extensions = rest.find { |x| x.tag == 3 }&.value&.at(0)&.value || []
          Native.certificate?(@__der) or raise ASN1::ASN1Error, "invalid certificate"
        rescue ASN1::ASN1Error, NoMethodError
          raise CertificateError, "PEM_read_bio_X509: ASN1 lib"
        end
      end

      def initialize_copy(other) = self

      def to_der = @__der.dup
      def to_pem = Native.pem("CERTIFICATE", @__der)
      alias to_s to_pem
      def version = @__version
      def serial = @__serial.value.dup
      def signature_algorithm = @__algorithm.value[0].then { |x| x.ln || x.oid }
      def subject = Name.new(@__subject.to_der)
      def issuer = Name.new(@__issuer.to_der)
      def not_before = @__times.value[0].value.dup
      def not_after = @__times.value[1].value.dup
      def extensions = @__extensions.map { |x| Extension.new(x.to_der) }
      def tbs_bytes = Native.first_part(@__der)
      def ==(other) = Certificate === other && @__der == other.to_der

      def public_key
        PKey.read(@__key.to_der)
      rescue PKey::PKeyError => e
        raise CertificateError, "X509_get_pubkey: #{e.message}"
      end

      def verify(key)
        raise TypeError, "wrong argument type #{key.class} (expected OpenSSL::PKey::PKey)" unless PKey::PKey === key
        digest = signature_algorithm[/sha\d+|md5/i]
        return false if !digest || (@__algorithm.value[0].sn == "RSASSA-PSS")
        key.verify(digest, @__signature.value, tbs_bytes)
      rescue PKey::PKeyError, Digest::DigestError
        false
      end

      def check_private_key(key) = public_key.public_to_der == key.public_to_der

      %i[to_text version= serial= subject= issuer= not_before= not_after= public_key= sign extensions= add_extension].each do |method|
        define_method(method) { |*| raise NotImplementedError, "OpenSSL::X509::Certificate##{method} is not in Boule yet" }
      end
    end

    class Store
      attr_reader :verify_callback, :error, :error_string, :chain

      # Flags that change nothing here, or for the better. What the others ask for would be missing, so they are refused.
      HARMLESS = V_FLAG_X509_STRICT | V_FLAG_TRUSTED_FIRST | V_FLAG_NO_ALT_CHAINS
      private_constant :HARMLESS

      def initialize(*)
        @__trusted = Native.new_store
        @error = @error_string = @chain = @__time = @__purpose = nil
        @__default = false
      end

      def initialize_copy(_) = raise(TypeError, "allocator undefined for OpenSSL::X509::Store")

      def verify_callback=(callback)
        @verify_callback = callback
      end

      def flags=(flags)
        refused = Primitive.int(flags) & ~HARMLESS
        raise NotImplementedError, "these flags of OpenSSL::X509::Store are not in Boule yet: 0x#{refused.to_s(16)}" if refused != 0
      end

      def purpose=(purpose)
        @__purpose = Primitive.int(purpose)
      end

      def trust=(trust)
        raise NotImplementedError, "OpenSSL::X509::Store#trust= is not in Boule yet"
      end

      def time=(time)
        @__time = time.nil? ? nil : Kernel.Integer(time)
      end

      def add_cert(certificate)
        raise TypeError, "wrong argument type #{certificate.class} (expected OpenSSL/X509)" unless Certificate === certificate
        Native.store_add(@__trusted, certificate.to_der)
        self
      end

      def add_file(path)
        path = File.path(path)
        text =
          begin
            File.binread(path)
          rescue SystemCallError => e
            raise StoreError, "X509_LOOKUP_load_file: BIO lib (#{e.message})"
          end
        raise StoreError, "X509_LOOKUP_load_file: no certificate or crl found" if Native.store_add_pem(@__trusted, text) == 0
        raise NotImplementedError, "lists of revoked certificates are not in Boule yet" if text.include?("-----BEGIN X509 CRL-----")
        self
      end

      # OpenSSL looks into the directory when it checks a certificate. This too, since files may come later.
      def add_path(path)
        Native.store_add_directory(@__trusted, File.path(path))
        self
      end

      def set_default_paths
        Native.store_add_default(@__trusted, ENV[DEFAULT_CERT_FILE_ENV] || DEFAULT_CERT_FILE, ENV[DEFAULT_CERT_DIR_ENV] || DEFAULT_CERT_DIR)
        nil
      end

      private def instance_variables_to_inspect = instance_variables

      def add_crl(_) = raise(NotImplementedError, "OpenSSL::X509::Store#add_crl is not in Boule yet")

      def verify(certificate, chain = nil, &block)
        context = StoreContext.new(self, certificate, chain)
        context.instance_variable_set(:@verify_callback, block || @verify_callback)
        good = context.verify
        @error, @error_string, @chain = context.error, context.error_string, context.chain
        good
      end
    end

    class StoreContext
      attr_reader :error, :error_depth, :chain

      def initialize(store, certificate = nil, chain = nil)
        raise TypeError, "wrong argument type #{store.class} (expected OpenSSL/X509/STORE)" unless Store === store
        @__store, @__certificate, @__others = store, certificate, chain
        @error, @error_depth = V_OK, 0
        @verify_callback = store.verify_callback
        @__time, @__purpose = store.instance_variable_get(:@__time), store.instance_variable_get(:@__purpose)
      end

      def error=(error)
        @error = Primitive.int(error)
      end
      def error_string = Native.verify_problem(@error)
      def current_cert = @chain&.at(@error_depth)
      def current_crl = nil
      def purpose=(purpose)
        @__purpose = Primitive.int(purpose)
      end
      def time=(time)
        @__time = Kernel.Integer(time)
      end
      def flags=(flags)
        @__store.flags = flags
      end
      def trust=(trust)
        @__store.trust = trust
      end

      def verify
        raise StoreError, "X509_verify_cert: no certificate given to verify" if @__certificate.nil?
        found = Native.verify_chain(@__store.instance_variable_get(:@__trusted), @__certificate.to_der, (@__others || []).map(&:to_der), @__time, @__purpose)
        __take(found) { |good| Native.ask(@verify_callback, good, self) }
      end

      private

      # The result of .NET: the chain, then [depth, error] of each problem. As OpenSSL does it, this asks about problems with the way to the root
      # first, and then, from the root on, about those of each certificate alone and whether the certificate is fine. Names that an authority may not sign for come last.
      def __take(found, &)
        ders, problems = found
        @chain = ders.map { |der| Certificate.new(der) }
        own, way = problems.partition { |_, error| [V_ERR_CERT_SIGNATURE_FAILURE, V_ERR_CERT_NOT_YET_VALID, V_ERR_CERT_HAS_EXPIRED].include?(error) }
        names, way = way.partition { |_, error| [V_ERR_PERMITTED_VIOLATION, V_ERR_EXCLUDED_VIOLATION].include?(error) }
        first, way = way.partition { |_, error| error.between?(V_ERR_UNABLE_TO_GET_ISSUER_CERT, V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY) }
        way = first + way
        way << [0, V_ERR_UNABLE_TO_VERIFY_LEAF_SIGNATURE] if way.include?([0, V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY])
        return false unless way.all? { |depth, error| __asked(depth, error, &) }
        top = @chain.size - 1
        top -= 1 if top > 0 && way.any? { |_, error| [V_ERR_UNABLE_TO_GET_ISSUER_CERT, V_ERR_UNABLE_TO_GET_ISSUER_CERT_LOCALLY].include?(error) }
        top.downto(0) do |depth|
          return false unless own.all? { |at, error| at != depth || __asked(depth, error, &) }
          return false unless __asked(depth, @error || V_OK, true, &)
        end
        names.all? { |depth, error| __asked(depth, error, &) }
      end

      def __asked(depth, error, good = false)
        @error_depth, @error = depth, error
        yield good
      end
    end
  end

  class << Native
    # A callback that raises or gives something else than true or false refuses, as in OpenSSL
    def ask(callback, good, context)
      return good unless callback
      answer =
        begin
          callback.call(good, context)
        rescue StandardError => e
          warn "exception in verify_callback is ignored: #{e.message} (#{e.class})"
          false
        end
      if answer == true
        context.error = X509::V_OK
        true
      else
        context.error = X509::V_ERR_CERT_REJECTED if context.error == X509::V_OK
        false
      end
    end

    # The bytes of a String, an IO, or an object of this library
    def contents(given)
      return der(given) if given.respond_to?(:to_der)
      return given.tap(&:rewind).read.b if IO === given
      Primitive.str(given)
    end

    def pem_blocks(text, *kinds)
      return [] unless text.b.include?("-----BEGIN ".b)
      text.b.scan(/-----BEGIN ([A-Z0-9 ]+)-----[ \t]*\r?\n(.*?)-----END \1-----/mn).filter_map { |kind, body| body.unpack1("m") if kinds.include?(kind) }
    end

    def pem(kind, der) = "-----BEGIN #{kind}-----\n#{[der].pack("m48")}-----END #{kind}-----\n"

    def read_one(der) = ASN1.const_get(:Reader).new(der, nil).read(0, der.bytesize)

    # The DER of the first object in a sequence
    def first_part(der)
      _, at, stop = part(der, 0)
      _, _, stop = part(der, at)
      der.byteslice(at, stop - at)
    end

    # Where the content of an object starts and stops
    def part(der, at)
      start = at
      length = der.getbyte(at += 1)
      at += 1
      if length > 0x80
        count = length & 0x7f
        length = der.byteslice(at, count).unpack1("H*").to_i(16)
        at += count
      end
      [start, at, at + length]
    end

    def verify_problem(error) = Native::VERIFY_PROBLEMS[error] || "unknown certificate verification error"
  end

  # What OpenSSL says for each error
  Native::VERIFY_PROBLEMS = {
    0 => "ok",
    1 => "unspecified certificate verification error",
    2 => "unable to get issuer certificate",
    3 => "unable to get certificate CRL",
    4 => "unable to decrypt certificate's signature",
    5 => "unable to decrypt CRL's signature",
    6 => "unable to decode issuer public key",
    7 => "certificate signature failure",
    8 => "CRL signature failure",
    9 => "certificate is not yet valid",
    10 => "certificate has expired",
    11 => "CRL is not yet valid",
    12 => "CRL has expired",
    13 => "format error in certificate's notBefore field",
    14 => "format error in certificate's notAfter field",
    15 => "format error in CRL's lastUpdate field",
    16 => "format error in CRL's nextUpdate field",
    17 => "out of memory",
    18 => "self-signed certificate",
    19 => "self-signed certificate in certificate chain",
    20 => "unable to get local issuer certificate",
    21 => "unable to verify the first certificate",
    22 => "certificate chain too long",
    23 => "certificate revoked",
    25 => "path length constraint exceeded",
    26 => "unsuitable certificate purpose",
    27 => "certificate not trusted",
    28 => "certificate rejected",
    29 => "subject issuer mismatch",
    30 => "authority and subject key identifier mismatch",
    31 => "authority and issuer serial number mismatch",
    32 => "key usage does not include certificate signing",
    33 => "unable to get CRL issuer certificate",
    34 => "unhandled critical extension",
    35 => "key usage does not include CRL signing",
    36 => "unhandled critical CRL extension",
    37 => "invalid non-CA certificate (has CA markings)",
    38 => "proxy path length constraint exceeded",
    39 => "key usage does not include digital signature",
    40 => "proxy certificates not allowed, please set the appropriate flag",
    41 => "invalid or inconsistent certificate extension",
    42 => "invalid or inconsistent certificate policy extension",
    43 => "no explicit policy",
    44 => "different CRL scope",
    45 => "unsupported extension feature",
    46 => "RFC 3779 resource not subset of parent's resources",
    47 => "permitted subtree violation",
    48 => "excluded subtree violation",
    49 => "name constraints minimum and maximum not supported",
    50 => "application verification failure",
    51 => "unsupported name constraint type",
    52 => "unsupported or invalid name constraint syntax",
    53 => "unsupported or invalid name syntax",
    54 => "CRL path validation error",
    55 => "path loop",
    56 => "Suite B: certificate version invalid",
    57 => "Suite B: invalid public key algorithm",
    58 => "Suite B: invalid ECC curve",
    59 => "Suite B: invalid signature algorithm",
    60 => "Suite B: curve not allowed for this LOS",
    61 => "Suite B: cannot sign P-384 with P-256",
    62 => "hostname mismatch",
    63 => "email address mismatch",
    64 => "IP address mismatch",
    65 => "no matching DANE TLSA records",
    66 => "EE certificate key too weak",
    67 => "CA certificate key too weak",
    68 => "CA signature digest algorithm too weak",
    69 => "invalid certificate verification context",
    70 => "issuer certificate lookup error",
    71 => "Certificate Transparency required, but no valid SCTs found",
    72 => "proxy subject name violation",
    73 => "OCSP verification needed",
    74 => "OCSP verification failed",
    75 => "OCSP unknown cert",
    79 => "invalid CA certificate"
  }.freeze
end
