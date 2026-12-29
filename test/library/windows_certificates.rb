# Which certificates OpenSSL::X509::Store#set_default_paths trusts on Windows. This adds certificates to the store of the computer and takes them out
# again, so packages_smoke.py runs it only on the machines of GitHub Actions.
require "fiddle"
require "openssl"
require "tmpdir"

module Windows
  LIBRARY = Fiddle.dlopen("crypt32.dll")
  POINTER, INT = Fiddle::TYPE_VOIDP, Fiddle::TYPE_INT
  def self.function(name, *types, result: INT) = Fiddle::Function.new(LIBRARY[name], types, result)

  OPEN = function("CertOpenStore", POINTER, INT, POINTER, INT, POINTER, result: POINTER)
  ADD = function("CertAddEncodedCertificateToStore", POINTER, INT, POINTER, INT, INT, POINTER)
  SET = function("CertSetCertificateContextProperty", POINTER, INT, INT, POINTER)
  DELETE = function("CertDeleteCertificateFromStore", POINTER)
  DONE = []

  def self.add(store, certificate, use: nil)
    system, local_machine, x509, replace, enhanced_key_usage = 10, 0x20000, 1, 3, 9
    handle = OPEN.call(system, 0, nil, local_machine, "#{store}\0".encode("UTF-16LE"))
    raise "cannot open #{store}" if handle.null?
    der, found = certificate.to_der, Fiddle::Pointer.malloc(8, Fiddle::RUBY_FREE)
    raise "cannot add to #{store}" if ADD.call(handle, x509, der, der.bytesize, replace, found) == 0
    DONE << found.ptr
    return unless use
    uses = OpenSSL::ASN1::Sequence([OpenSSL::ASN1::ObjectId(use)]).to_der
    data = Fiddle::Pointer[uses]
    raise "cannot set the use" if SET.call(found.ptr, enhanced_key_usage, 0, [uses.bytesize, data.to_i].pack("Lx4J")) == 0
  end

  def self.clean = DONE.each { |certificate| DELETE.call(certificate) }
end

KEY = OpenSSL::PKey::RSA.new(2048)
def certificate(name, by = nil, authority: true, ended: false)
  @number = (@number || Process.pid * 1000) + 1
  c = OpenSSL::X509::Certificate.new
  c.version, c.serial, c.public_key = 2, @number, KEY.public_key
  c.subject = OpenSSL::X509::Name.parse("/CN=Boule test #{name} #{@number}")
  c.issuer = by ? by.subject : c.subject
  c.not_before, c.not_after = Time.now - 7200, Time.now + (ended ? -3600 : 86400)
  factory = OpenSSL::X509::ExtensionFactory.new(by || c, c)
  c.add_extension(factory.create_extension("basicConstraints", authority ? "CA:TRUE" : "CA:FALSE", true))
  c.add_extension(factory.create_extension("extendedKeyUsage", "serverAuth")) unless authority
  c.sign(KEY, "SHA256")
end

$failed = 0
def check(name, expected, actual)
  $failed += 1 if expected != actual
  puts "#{expected == actual ? "ok  " : "FAIL"} #{name}#{": #{actual.inspect}, not #{expected.inspect}" if expected != actual}"
end

def store(file = nil, purpose: OpenSSL::X509::PURPOSE_SSL_SERVER)
  ENV["SSL_CERT_FILE"] = file
  OpenSSL::X509::Store.new.tap do |s|
    s.purpose = purpose if purpose
    s.set_default_paths
  end
end

trusted, unknown, signing = %w[trusted unknown signing].map { |name| certificate(name) }
good, refused = certificate("good", trusted), certificate("refused", trusted)
leaf = certificate("leaf", good, authority: false)
begin
  Windows.add("Root", trusted)
  Windows.add("Root", signing, use: "1.3.6.1.5.5.7.3.3")
  Windows.add("Disallowed", refused)

  one = store
  check "a root of Windows", true, one.verify(leaf, [good])
  check "a refused authority, below a root that was used before", false, one.verify(certificate("leaf", refused, authority: false), [refused])
  check "an unknown root", [false, 20], [one.verify(certificate("leaf", unknown, authority: false)), one.error]
  check "an unknown root that was sent", [false, 19], [one.verify(certificate("leaf", unknown, authority: false), [unknown]), one.error]
  [OpenSSL::X509::PURPOSE_SSL_SERVER, nil].each do |purpose|
    check "a root that is only for programs, purpose #{purpose.inspect}", false, store(purpose:).verify(certificate("leaf", signing, authority: false))
  end
  check "a root of Windows without a purpose", true, store(purpose: nil).verify(leaf, [good])

  too_late = ->(ok, context) { ok || context.error == OpenSSL::X509::V_ERR_CERT_HAS_EXPIRED }
  old = certificate("old", trusted, authority: false, ended: true)
  check "an expired certificate", [false, 10], [one.verify(old), one.error]
  check "an expired certificate that the program accepts", true, one.verify(old, &too_late)
  check "one that is unknown, too", false, one.verify(certificate("old", unknown, authority: false, ended: true), &too_late)

  check "SSL_CERT_FILE without a file", false, store("C:/no/such/file.pem").verify(leaf, [good])
  Dir.mktmpdir do |directory|
    File.write(file = "#{directory}/own.pem", unknown.to_pem)
    own = store(file)
    check "SSL_CERT_FILE", true, own.verify(certificate("leaf", unknown, authority: false))
    check "SSL_CERT_FILE and a root of Windows", false, own.verify(leaf, [good])
  end
  check "a store without set_default_paths", false, OpenSSL::X509::Store.new.verify(leaf, [good])
  check "the default file is next to Boule", true, OpenSSL::X509::DEFAULT_CERT_FILE.start_with?($LOADED_FEATURES.grep(/openssl/).first[%r{\A.*(?=/rubylib/)}])
ensure
  Windows.clean
end
exit $failed == 0
