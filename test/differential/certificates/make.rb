# Makes the certificates of the snippets in cases/openssl.txt with CRuby. They are only for these tests, and valid until about 2126.
# usage: ruby make.rb   makes those that are missing
require "openssl"
$number = 0
def make(name, by: nil, ca: false, from: Time.utc(2026), to: Time.utc(2126), key: OpenSSL::PKey::EC.generate("prime256v1"), names: "DNS:localhost,IP:127.0.0.1", use: nil,
         usage: ca ? "keyCertSign,cRLSign" : nil, digest: "SHA256", limits: nil)
  file = "#{__dir__}/#{name}.pem"
  $number += 1
  return [OpenSSL::X509::Certificate.new(File.read(file)), OpenSSL::PKey.read(File.read(file))] if File.exist?(file)
  made = OpenSSL::X509::Certificate.new
  made.version = 2
  made.serial = $number
  made.subject = OpenSSL::X509::Name.parse("/O=Boule test/CN=#{name}")
  made.public_key = key
  made.not_before, made.not_after = from, to
  issuer, issuer_key = by || [made, key]
  made.issuer = issuer.subject
  factory = OpenSSL::X509::ExtensionFactory.new(issuer, made)
  made.add_extension factory.create_extension("basicConstraints", ca ? "CA:TRUE" : "CA:FALSE", true)
  made.add_extension factory.create_extension("subjectKeyIdentifier", "hash")
  made.add_extension factory.create_extension("keyUsage", usage, true) if usage
  made.add_extension factory.create_extension("subjectAltName", names) unless ca
  made.add_extension factory.create_extension("extendedKeyUsage", use) if use
  made.add_extension factory.create_extension("nameConstraints", limits, true) if limits
  made.sign(issuer_key, digest)
  File.write(file, made.to_pem + key.private_to_pem)
  [made, key]
end
ca = make("ca", ca: true)
make("good", by: ca, use: "serverAuth")
make("rsa", by: ca, key: OpenSSL::PKey::RSA.new(2048))
make("expired", by: ca, from: Time.utc(2020), to: Time.utc(2021))
make("self")
make("user", by: ca, names: "email:a@example.com", use: "clientAuth")
make("chain", by: make("mid", by: ca, ca: true))
make("sha1", by: ca, digest: "SHA1")
make("signer", by: ca, usage: "keyCertSign") # its key is not for connections
make("anyuse", by: ca, use: "anyExtendedKeyUsage")
make("outside", by: make("limited", by: ca, ca: true, limits: "permitted;DNS:example.com"))
