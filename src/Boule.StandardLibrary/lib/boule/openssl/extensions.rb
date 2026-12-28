# OpenSSL::X509::Extension and ExtensionFactory. The texts, and the DER that the factory makes of words, are those of OpenSSL.
module OpenSSL
  module X509
    class Extension
      private def instance_variables_to_inspect = []

      def initialize(oid, value = (alone = true), critical = false)
        if alone
          whole = ASN1.decode(oid)
          raise ExtensionError, "nested asn1 error (Type=X509_EXTENSION)" unless ASN1::Sequence === whole
          oid, *rest = whole.value
          raise ExtensionError, "nested asn1 error (Type=X509_EXTENSION)" unless ASN1::ObjectId === oid && ASN1::OctetString === rest.last
          @__oid, @__critical, @__value = oid.oid, rest.size > 1 && rest[0].value, rest.last.value
        else
          self.oid, self.value, self.critical = oid, value, critical
        end
        self
      rescue ASN1::ASN1Error
        raise ExtensionError, "nested asn1 error (Type=X509_EXTENSION)"
      end

      def oid = (Native.object(@__oid)&.at(1) || @__oid).dup
      def value_der = @__value.dup
      def critical? = @__critical

      def oid=(oid)
        @__oid =
          begin
            Native.oid(Native.text(oid))
          rescue ASN1::ASN1Error
            raise ExtensionError, "OBJ_txt2obj: unknown object name"
          end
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

      # The value in words, for the kinds that certificates usually have. Of others and of broken ones, the letters are shown.
      def value
        (@__value.empty? ? nil : Native.extension_text(oid, ASN1.decode(@__value))) || __letters
      rescue OpenSSLError, NoMethodError, TypeError
        __letters
      end

      private

      def __letters = @__value.gsub(/[^ -~\r\n]/n, ".")
    end

    class ExtensionFactory
      private def instance_variables_to_inspect = []
      attr_reader :issuer_certificate, :subject_certificate, :subject_request, :crl, :config

      def initialize(issuer = nil, subject = nil, request = nil, crl = nil)
        self.issuer_certificate = issuer unless issuer.nil?
        self.subject_certificate = subject unless subject.nil?
        self.subject_request = request unless request.nil?
        self.crl = crl unless crl.nil?
        self
      end

      def issuer_certificate=(certificate)
        @issuer_certificate = Native.expect(certificate, Certificate, "OpenSSL/X509")
      end

      def subject_certificate=(certificate)
        @subject_certificate = Native.expect(certificate, Certificate, "OpenSSL/X509")
      end

      def subject_request=(request)
        @subject_request = Native.expect(request, Request, "OpenSSL/X509/REQ")
      end

      def crl=(crl)
        @crl = Native.expect(crl, CRL, "OpenSSL/X509/CRL")
      end

      def config=(_)
        raise NotImplementedError, "OpenSSL::X509::ExtensionFactory#config= is not in Boule yet"
      end

      def create_ext(oid, value, critical = false)
        oid, value = Native.text(oid), Native.text(value)
        whole = critical ? "critical,#{value}" : value
        problem = "#{oid} = #{whole}: error in extension (name=#{oid}, value=#{value})"
        begin
          critical, value = true, $1 if whole =~ /\Acritical,\s*(.*)\z/m
          return Extension.new(oid, Native.bytes_of($1), critical) if value =~ /\ADER:\s*(.*)\z/m
          raise NotImplementedError, "values with ASN1: of OpenSSL::X509::ExtensionFactory are not in Boule yet" if value.start_with?("ASN1:")
          known = Native.object(oid)
          raise ExtensionError, problem if known.nil? || known[0] == oid
          Extension.new(oid, __der(known[1], value), critical)
        rescue ASN1::ASN1Error, ArgumentError
          raise ExtensionError, problem
        end
      end

      private

      # The DER of an extension given in words. ArgumentError: they are wrong.
      def __der(name, value)
        case name
        when "basicConstraints" then __basic_constraints(value)
        when "keyUsage" then __bits(value, Native::KEY_USAGES)
        when "nsCertType" then __bits(value, Native::NETSCAPE_TYPES)
        when "extendedKeyUsage" then ASN1.Sequence(__list(value).map { |key, text| ASN1.ObjectId(Native.oid(text || key)) }).to_der
        when "subjectKeyIdentifier" then ASN1.OctetString(value == "hash" ? __key_hash : Native.bytes_of(value)).to_der
        when "authorityKeyIdentifier" then __authority(value)
        when "subjectAltName", "issuerAltName" then __alternative_names(name, value)
        when "crlDistributionPoints"
          raise NotImplementedError, "crlDistributionPoints with a section of a configuration is not in Boule yet" if __list(value).any? { |_, text| text.nil? }
          points = __list(value).map { |key, text| ASN1.Sequence([ASN1::ASN1Data.new([ASN1::ASN1Data.new([Native.general_name(key, text)], 0, :CONTEXT_SPECIFIC)], 0, :CONTEXT_SPECIFIC)]) }
          ASN1.Sequence(points).to_der
        when "authorityInfoAccess", "subjectInfoAccess"
          ASN1.Sequence(__list(value).map do |key, text|
            way, kind = key.split(";", 2)
            raise ArgumentError, "invalid syntax" if kind.nil? || text.nil?
            ASN1.Sequence([ASN1.ObjectId(Native.oid(way)), Native.general_name(kind, text)])
          end).to_der
        when "nsComment", "nsBaseUrl", "nsRevocationUrl", "nsCaRevocationUrl", "nsRenewalUrl", "nsCaPolicyUrl", "nsSslServerName" then ASN1.IA5String(value).to_der
        when "crlNumber", "CRLReason", "authorityKeyIdentifiers" then raise ArgumentError, "extension setting not supported"
        else raise NotImplementedError, "OpenSSL::X509::ExtensionFactory does not make #{name} of words in Boule yet. Give its bytes, as in \"DER:0500\"."
        end
      end

      # "a:b, c" as [["a", "b"], ["c", nil]]
      def __list(value)
        value.split(",", -1).map do |part|
          key, text = part.split(":", 2).map(&:strip)
          raise ArgumentError, "invalid null name" if key.nil? || key.empty? || text&.empty?
          [key, text]
        end.tap { |all| raise ArgumentError, "invalid extension string" if all.empty? }
      end

      def __basic_constraints(value)
        ca = length = nil
        __list(value).each do |key, text|
          case key
          when "CA"
            ca = %w[TRUE true Y y YES yes].include?(text) || (%w[FALSE false N n NO no].include?(text) ? false : raise(ArgumentError, "invalid boolean string"))
          when "pathlen" then length = Kernel.Integer(text || raise(ArgumentError, "invalid null value"))
          else raise ArgumentError, "invalid name"
          end
        end
        ASN1.Sequence([*(ASN1.Boolean(true) if ca), *(ASN1.Integer(length) if length)]).to_der
      end

      def __bits(value, names)
        bits = "0" * names.size
        __list(value).each do |key, _|
          bits[names.index { |pair| pair.include?(key) } || raise(ArgumentError, "unknown bit string argument")] = "1"
        end
        bits = bits.sub(/0+\z/, "")
        string = ASN1.BitString([bits].pack("B*"))
        string.unused_bits = -bits.size % 8
        string.to_der
      end

      def __key_hash
        owner = @subject_request || @subject_certificate or raise ArgumentError, "no subject details"
        ::Digest::SHA1.digest(ASN1.decode(owner.public_key.public_to_der).value[1].value)
      end

      def __authority(value)
        wanted = __list(value).to_h
        raise ArgumentError, "unknown option" unless (wanted.keys - %w[keyid issuer]).empty?
        raise ArgumentError, "no issuer certificate" if @issuer_certificate.nil?
        own = @issuer_certificate.equal?(@subject_certificate)
        parts = []
        if wanted["keyid"] == "always" || wanted.key?("keyid") && !own
          identifier = @issuer_certificate.extensions.find { |x| x.oid == "subjectKeyIdentifier" }
          parts << ASN1::ASN1Data.new(ASN1.decode(identifier.value_der).value, 0, :CONTEXT_SPECIFIC) if identifier
          raise ArgumentError, "unable to get issuer keyid" if parts.empty? && wanted["keyid"] == "always"
        end
        if wanted["issuer"] == "always" || wanted.key?("issuer") && !own && parts.empty?
          parts << ASN1::ASN1Data.new([ASN1::ASN1Data.new([@issuer_certificate.issuer], 4, :CONTEXT_SPECIFIC)], 1, :CONTEXT_SPECIFIC)
          parts << ASN1::ASN1Data.new(Native.integer(@issuer_certificate.serial.to_i), 2, :CONTEXT_SPECIFIC)
        end
        ASN1.Sequence(parts).to_der
      end

      def __alternative_names(name, value)
        names = __list(value).flat_map do |key, text|
          if key == "email" && text == "copy"
            owner = @subject_request || @subject_certificate or raise ArgumentError, "no subject details"
            owner.subject.to_a.filter_map { |kind, address, _| Native.general_name("email", address) if kind == "emailAddress" }
          elsif name == "issuerAltName" && key == "issuer" && text == "copy"
            raise ArgumentError, "no issuer details" if @issuer_certificate.nil?
            found = @issuer_certificate.extensions.find { |x| x.oid == "subjectAltName" }
            found ? ASN1.decode(found.value_der).value : []
          else
            [Native.general_name(key, text)]
          end
        end
        ASN1.Sequence(names).to_der
      end
    end
  end

  Native::KEY_USAGES = [
    ["Digital Signature", "digitalSignature"], ["Non Repudiation", "nonRepudiation"], ["Key Encipherment", "keyEncipherment"],
    ["Data Encipherment", "dataEncipherment"], ["Key Agreement", "keyAgreement"], ["Certificate Sign", "keyCertSign"], ["CRL Sign", "cRLSign"],
    ["Encipher Only", "encipherOnly"], ["Decipher Only", "decipherOnly"]
  ].freeze
  Native::NETSCAPE_TYPES = [
    ["SSL Client", "client"], ["SSL Server", "server"], ["S/MIME", "email"], ["Object Signing", "objsign"], ["Unused", "reserved"], ["SSL CA", "sslCA"],
    ["S/MIME CA", "emailCA"], ["Object Signing CA", "objCA"]
  ].freeze
  Native::REVOCATION_REASONS = {
    0 => "Unspecified", 1 => "Key Compromise", 2 => "CA Compromise", 3 => "Affiliation Changed", 4 => "Superseded", 5 => "Cessation Of Operation",
    6 => "Certificate Hold", 8 => "Remove From CRL", 9 => "Privilege Withdrawn", 10 => "AA Compromise"
  }.freeze

  class << Native
    def expect(object, kind, name)
      kind === object ? object : raise(TypeError, "wrong argument type #{object.class} (expected #{name})")
    end

    # Hexadecimal digits, with or without a colon after each byte
    def bytes_of(text)
      raise ArgumentError, "illegal hex digit" unless text.match?(/\A(\h\h:?)*\z/)
      [text.delete(":")].pack("H*")
    end

    # A GeneralName given by words
    def general_name(kind, text)
      raise ArgumentError, "missing value" if text.nil?
      tag, body =
        case kind
        when "email" then [1, text]
        when "DNS" then [2, text]
        when "URI" then [6, text]
        when "RID" then [8, object_body(oid(text))]
        when "IP" then [7, address(text)]
        when "dirName", "otherName" then raise NotImplementedError, "#{kind} in the words for an extension is not in Boule yet"
        else raise ArgumentError, "unsupported option"
        end
      ASN1::ASN1Data.new(body.b, tag, :CONTEXT_SPECIFIC)
    end

    def address(text)
      if !text.include?(":")
        parts = text.split(".", -1)
        raise ArgumentError, "bad ip address" unless parts.size == 4 && parts.all? { |x| x.match?(/\A\d{1,3}\z/) && x.to_i < 256 }
        return parts.map(&:to_i).pack("C4")
      end
      front, back, more = text.split("::", -1)
      halves = [front, back].map do |half|
        (half || "").split(":", -1).flat_map do |x|
          next address(x).unpack("n2") if x.include?(".")
          x.match?(/\A\h{1,4}\z/) ? x.hex : raise(ArgumentError, "bad ip address")
        end
      end
      missing = 8 - halves.sum(&:size)
      raise ArgumentError, "bad ip address" if more || (back ? missing < 1 : missing != 0)
      [*halves[0], *[0] * missing, *halves[1]].pack("n8")
    end

    # What OpenSSL prints for an extension, or nil if this does not know it
    def extension_text(name, data)
      case name
      when "basicConstraints"
        parts = data.value
        ca = ASN1::Boolean === parts[0] && parts[0].value
        length = parts.find { |x| ASN1::Integer === x }
        "CA:#{ca ? "TRUE" : "FALSE"}#{", pathlen:#{length.value.to_i}" if length}"
      when "keyUsage", "nsCertType"
        bits = data.value.unpack1("B*")
        found = (name == "keyUsage" ? Native::KEY_USAGES : Native::NETSCAPE_TYPES).each_with_index.filter_map { |pair, i| pair[0] if bits[i] == "1" }
        found.join(", ") unless found.empty?
      when "extendedKeyUsage" then data.value.map { |x| x.ln || x.oid }.join(", ")
      when "subjectKeyIdentifier" then ASN1::OctetString === data ? hex(data.value) : nil
      when "authorityKeyIdentifier"
        return "0." if data.value.empty?
        key, issuer, serial = (0..2).map { |tag| data.value.find { |x| x.tag == tag }&.value }
        lines = []
        lines << (issuer || serial ? "keyid:#{hex(key)}" : hex(key)) if key
        lines.concat(issuer.map { |x| name_text(x, false) }) if issuer
        lines << "serial:#{hex(serial)}" if serial
        lines.join("\n")
      when "subjectAltName", "issuerAltName" then data.value.empty? ? "<EMPTY>\n" : data.value.map { |x| name_text(x) }.join(", ")
      when "crlDistributionPoints"
        data.value.map do |point|
          names = point.value.find { |x| x.tag == 0 }.value.find { |x| x.tag == 0 }.value
          return nil if point.value.size > 1
          "Full Name:\n#{names.map { |x| "  #{name_text(x)}\n" }.join}"
        end.join("\n")
      when "authorityInfoAccess", "subjectInfoAccess"
        data.value.map { |x| "#{x.value[0].ln || x.value[0].oid} - #{name_text(x.value[1])}" }.join("\n")
      when "certificatePolicies"
        data.value.map do |policy|
          oid, more = policy.value
          rules = (more&.value || []).map { |x| x.value[0].oid == "1.3.6.1.5.5.7.2.1" ? "\n  CPS: #{x.value[1].value}" : (return nil) }
          "Policy: #{oid.ln || oid.oid}#{rules.join}"
        end.join("\n")
      when "crlNumber", "deltaCRL", "inhibitAnyPolicy"
        number = data.value.to_i
        number.bit_length < 128 ? number.to_s : "0x%X" % number
      when "CRLReason" then Native::REVOCATION_REASONS[data.value.to_i]
      when /\Ans/ then ASN1::IA5String === data ? data.value : nil
      when "noCheck" then ""
      end
    end

    def hex(bytes) = bytes.unpack1("H*").upcase.scan(/../).join(":")

    private

    def name_text(name, short = true)
      case name.tag
      when 1 then "email:#{name.value}"
      when 2 then "DNS:#{name.value}"
      when 4 then "DirName:#{X509::Name.new(name.value[0].to_der).then { |x| short ? x.to_s(X509::Name::ONELINE) : x.to_s }}"
      when 6 then "URI:#{name.value}"
      when 7
        case name.value.bytesize
        when 4 then "IP Address:#{name.value.bytes.join(".")}"
        when 16 then "IP Address:#{name.value.unpack("n8").map { |x| "%X" % x }.join(":")}"
        else "IP Address:<invalid length=#{name.value.bytesize}>"
        end
      when 8 then "Registered ID:#{oid_of(name.value).then { |x| object(x)&.at(2) || x }}"
      else "othername:<unsupported>"
      end
    end
  end
end
