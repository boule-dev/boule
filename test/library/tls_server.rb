# A server and a client that both show a certificate, with keys of both kinds. Needs no network. packages_smoke.py runs this on every system.
require "openssl"
require "socket"

def make(name, key, by = nil, by_key = key)
  c = OpenSSL::X509::Certificate.new
  c.version, c.serial, c.public_key = 2, rand(1 << 60), key
  c.subject = OpenSSL::X509::Name.parse("/O=Boule test/CN=#{name}")
  c.issuer = by ? by.subject : c.subject
  c.not_before, c.not_after = Time.now - 3600, Time.now + 86400
  factory = OpenSSL::X509::ExtensionFactory.new(by || c, c)
  c.add_extension factory.create_extension("basicConstraints", by ? "CA:FALSE" : "CA:TRUE", true)
  c.add_extension factory.create_extension("subjectAltName", "DNS:localhost") if by
  c.sign(by_key, "SHA256")
end

root_key = OpenSSL::PKey::EC.generate("prime256v1")
root = make("root", root_key)
failed = false
listener = TCPServer.new("127.0.0.1", 0)
{ "EC" => OpenSSL::PKey::EC.generate("prime256v1"), "RSA" => OpenSSL::PKey::RSA.new(2048) }.each do |kind, key|
  settings = %w[server client].map do |name|
    OpenSSL::SSL::SSLContext.new.tap do |c|
      c.cert, c.key = make(name, key, root, root_key), key
      c.cert_store = OpenSSL::X509::Store.new.add_cert(root)
      c.verify_mode = OpenSSL::SSL::VERIFY_PEER | OpenSSL::SSL::VERIFY_FAIL_IF_NO_PEER_CERT
    end
  end
  2.times do
    server = Thread.new do
      s = OpenSSL::SSL::SSLSocket.new(listener.accept, settings[0]).accept
      s.puts "#{s.gets.chomp} from #{s.peer_cert.subject}"
      s.close
    rescue => e
      e.message
    end
    begin
      s = OpenSSL::SSL::SSLSocket.new(TCPSocket.new("127.0.0.1", listener.addr[1]), settings[1])
      s.hostname = "localhost"
      s.connect.post_connection_check("localhost")
      s.puts "hello"
      got = s.gets
    rescue => e
      got = e.message
    end
    s.close
    server.join
    next if got == "hello from /O=Boule test/CN=client\n"
    failed = true
    puts "FAIL #{kind}: #{got.inspect}, server: #{server.value.inspect}"
  end
end
puts "ok" unless failed
