# On Windows, Boule uses the libraries of Windows, the time zones of Windows, and the certificates next to itself or of Windows. Files that have their
# names or places from other systems make no difference. packages_smoke.py runs this on Windows, in a drive of its own that is only a name for a
# temporary directory.
require "fileutils"
require "openssl"
require "rbconfig"
require "tmpdir"

LIBRARIES = %w[libm.so.6 libm.dylib libcrypt.so.1 libcrypt.so.2 libc].flat_map { |name| [name, "#{name}.dll"] }
CERTIFICATES = %w[/etc/ssl/cert.pem /etc/ssl/certs/ca-certificates.crt /etc/pki/tls/certs/ca-bundle.crt]

if ARGV[0] == "look" # in that drive
  zone = Time.at(0).then { |t| [t.utc_offset, t.zone] }
  ENV["TZ"] = "Boule/Test"
  other = Time.at(0).utc_offset
  numbers = [Math.gamma(5), Math.hypot(3, 4), Math.erf(0)]
  hash = "a".crypt("$6$ab").size
  loaded = DotNet::System::Diagnostics::Process.get_current_process.modules.map { |m| m.file_name.to_s.tr("\\", "/") }
  store = OpenSSL::X509::Store.new.tap(&:set_default_paths)
  trusted = store.verify(OpenSSL::X509::Certificate.new(File.read("/leaf.pem")))
  default = [OpenSSL::X509::DEFAULT_CERT_FILE, OpenSSL::X509::DEFAULT_CERT_DIR].map { |path| path.start_with?(Dir.pwd) }
  puts File.exist?("/usr/share/zoneinfo/Boule/Test") ? "with" : "without"
  p [zone, other, numbers, hash, loaded.any? { |path| LIBRARIES.include?(File.basename(path)) }, trusted, default]
  exit
end

def certificate(name, key, by = nil, by_key = key)
  c = OpenSSL::X509::Certificate.new
  c.version, c.serial, c.public_key = 2, rand(1 << 60), key
  c.subject = OpenSSL::X509::Name.parse("/O=Boule test/CN=#{name}")
  c.issuer = by ? by.subject : c.subject
  c.not_before, c.not_after = Time.now - 3600, Time.now + 86400
  c.add_extension OpenSSL::X509::ExtensionFactory.new(by || c, c).create_extension("basicConstraints", by ? "CA:FALSE" : "CA:TRUE", true)
  c.sign(by_key, "SHA256")
end

def look(directory)
  drive = ("G".."Y").find { |letter| !File.exist?("#{letter}:/") } or raise "no free drive"
  system("subst", "#{drive}:", directory.tr("/", "\\"), exception: true)
  IO.popen([{ "SSL_CERT_FILE" => nil, "SSL_CERT_DIR" => nil, "TZ" => nil, "TZDIR" => nil }, RbConfig.ruby, File.expand_path(__FILE__), "look", err: %i[child out], chdir: "#{drive}:/"], &:read)
ensure
  system("subst", "#{drive}:", "/D") if drive
end

Dir.mktmpdir do |directory|
  directory = File.realpath(directory)
  key = OpenSSL::PKey::RSA.new(2048)
  root = certificate("root", key)
  File.write("#{directory}/leaf.pem", certificate("leaf", key, root).to_pem)
  without = look(directory)

  LIBRARIES.each { |name| FileUtils.cp("#{ENV["SystemRoot"]}/System32/version.dll", "#{directory}/#{name}") }
  zone = "TZif".b + [0, 0, 0, 0, 1, 4].pack("x16N6") + [12_345, 0, 0].pack("NCC") + "OWN\0" # no changes, one kind of time
  { "/etc/localtime" => zone, "/usr/share/zoneinfo/Boule/Test" => zone, **CERTIFICATES.to_h { |path| [path, root.to_pem] } }.each do |path, content|
    FileUtils.mkdir_p(File.dirname(directory + path))
    File.binwrite(directory + path, content)
  end
  with = look(directory)
  named = OpenSSL::X509::Store.new.add_file(directory + CERTIFICATES[0]).verify(OpenSSL::X509::Certificate.new(File.read("#{directory}/leaf.pem")))
  good = named && without.sub("without", "with") == with && with.start_with?("with\n") && with.end_with?("[24.0, 5.0, 0.0], #{"a".crypt("$6$ab").size}, false, false, [false, false]]\n")
  puts good ? "ok" : "FAIL #{without}#{with}a store that names the root: #{named}"
end
