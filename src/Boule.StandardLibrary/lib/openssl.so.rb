# What CRuby's openssl has in C, on .NET's TLS and cryptography. CRuby's own Ruby files (openssl/*.rb) are on top.
# This has TLS, certificates, keys, ciphers, digests, HMAC, key derivation and random numbers; docs/status/standard-library.md lists what is missing.
# What is missing raises NotImplementedError or is not defined. The newer gem has it, if its C files are compiled (docs/gems.md).
module OpenSSL
  class OpenSSLError < StandardError
    # OpenSSL's list of errors, which .NET does not give
    def errors = @errors ||= []
  end

  OPENSSL_VERSION = "OpenSSL (.NET)"
  OPENSSL_LIBRARY_VERSION = OPENSSL_VERSION
  # What this behaves like: keys cannot be changed, as from version 3 on
  OPENSSL_VERSION_NUMBER = 0x30000000
  LIBRESSL_VERSION_NUMBER = 0
  OPENSSL_FIPS = false

  @debug = false

  # The .NET side
  module Native
    Primitive.load_library "OpenSsl"
  end
  private_constant :Native

  class << self
    attr_accessor :debug

    def errors = []
    def fips_mode = false

    def fips_mode=(on)
      raise OpenSSLError, "This version of OpenSSL does not support FIPS mode" if on
    end

    def fixed_length_secure_compare(a, b)
      a, b = Primitive.str(a), Primitive.str(b)
      raise ArgumentError, "inputs must be of equal length" if a.bytesize != b.bytesize
      Native.same?(a, b)
    end
  end
end

require_relative "boule/openssl/bn"
require_relative "boule/openssl/digest"
require_relative "boule/openssl/cipher"
require_relative "boule/openssl/objects"
require_relative "boule/openssl/asn1"
require_relative "boule/openssl/pkey"
require_relative "boule/openssl/x509"
require_relative "boule/openssl/extensions"
require_relative "boule/openssl/certificates"
require_relative "boule/openssl/ssl"
