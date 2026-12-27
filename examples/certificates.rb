# A small certificate authority: it signs what a server asks for, and a client that trusts it accepts the server.
require "openssl"
require "socket"

X509 = OpenSSL::X509

def certificate(subject, public_key, serial, by: nil, extensions: [])
  made = X509::Certificate.new
  made.version = 2 # that is version 3
  made.serial = serial
  made.subject = subject
  made.issuer = by ? by.subject : subject
  made.public_key = public_key
  made.not_before = Time.now - 60
  made.not_after = Time.now + 90 * 24 * 60 * 60
  factory = X509::ExtensionFactory.new(by || made, made)
  extensions.each { |extension| made.add_extension(factory.create_extension(*extension)) }
  made
end

# 1. the authority signs its own certificate
ca_key = OpenSSL::PKey::EC.generate("prime256v1")
ca = certificate(X509::Name.parse("/O=Example/CN=Example CA"), ca_key, 1, extensions: [
  ["basicConstraints", "CA:TRUE", true], ["keyUsage", "keyCertSign, cRLSign", true], ["subjectKeyIdentifier", "hash"]
])
ca.sign(ca_key, "SHA256")

# 2. the server makes a request with its public key
server_key = OpenSSL::PKey::EC.generate("prime256v1")
request = X509::Request.new
request.version = 0
request.subject = X509::Name.parse("/CN=localhost")
request.public_key = server_key
request.sign(server_key, "SHA256")

# 3. the authority checks the request and signs a certificate
raise "the request is not from the owner of the key" unless request.verify(request.public_key)
server_certificate = certificate(request.subject, request.public_key, 2, by: ca, extensions: [
  ["basicConstraints", "CA:FALSE", true], ["authorityKeyIdentifier", "keyid:always"], ["subjectAltName", "DNS:localhost,IP:127.0.0.1"],
  ["extendedKeyUsage", "serverAuth"]
])
server_certificate.sign(ca_key, "SHA256")
puts "#{server_certificate.subject} was signed by #{server_certificate.issuer}"
server_certificate.extensions.first(1).chain(server_certificate.extensions.last(2)).each { |extension| puts "  #{extension}" }

# 4. a server with it, and a client that trusts the authority
listener = TCPServer.new("127.0.0.1", 0)
server = Thread.new do
  context = OpenSSL::SSL::SSLContext.new
  context.cert, context.key = server_certificate, server_key
  socket = OpenSSL::SSL::SSLServer.new(listener, context).accept
  socket.puts "Hello, #{socket.gets.chomp}"
  socket.close
end
context = OpenSSL::SSL::SSLContext.new
context.set_params(cert_store: X509::Store.new.tap { |store| store.add_cert(ca) })
socket = OpenSSL::SSL::SSLSocket.new(TCPSocket.new("127.0.0.1", listener.addr[1]), context)
socket.hostname = "localhost"
socket.sync_close = true
socket.connect
socket.puts "Ruby"
puts socket.gets
socket.close
server.join

# 5. the authority takes the certificate back
list = X509::CRL.new
list.version = 1
list.issuer = ca.subject
list.last_update, list.next_update = Time.now, Time.now + 24 * 60 * 60
revoked = X509::Revoked.new
revoked.serial, revoked.time = server_certificate.serial, Time.now
list.add_revoked(revoked)
list.sign(ca_key, "SHA256")
puts "revoked: #{list.revoked.map { |x| x.serial.to_i }}, signed by the authority: #{list.verify(ca.public_key)}"
