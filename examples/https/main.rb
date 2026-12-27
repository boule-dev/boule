# HTTPS with net/http, and a small server for it with openssl. Also digests and signatures.
require "net/http"
require "openssl"
require "socket"

# A certificate that this server made for itself, and its key. They are only for this example.
pem = File.read("#{__dir__}/localhost.pem")
context = OpenSSL::SSL::SSLContext.new
context.cert = OpenSSL::X509::Certificate.new(pem)
context.key = OpenSSL::PKey.read(pem)
server = OpenSSL::SSL::SSLServer.new(TCPServer.new("127.0.0.1", 0), context)

Thread.new do
  loop do
    client = server.accept
    path = client.gets.split[1]
    nil until client.gets == "\r\n"
    text = "You asked for #{path} over #{client.ssl_version}"
    client.write "HTTP/1.1 200 OK\r\nContent-Length: #{text.bytesize}\r\nConnection: close\r\n\r\n#{text}"
    client.close
  rescue OpenSSL::SSL::SSLError, SystemCallError
    # a client that did not like the certificate
  end
end

uri = URI("https://localhost:#{server.addr[1]}/tea")

# Whoever signed the certificate has to be trusted. For servers on the net, the system's list is enough, and ca_file is not needed.
Net::HTTP.start(uri.host, uri.port, use_ssl: true, ca_file: "#{__dir__}/localhost.pem") do |http|
  puts http.get(uri.path).body
  certificate = http.peer_cert
  puts "#{certificate.subject}, valid until #{certificate.not_after.year}"
end

begin
  Net::HTTP.get(uri)
rescue OpenSSL::SSL::SSLError => e
  puts e.message[/certificate verify failed.*/]
end

puts OpenSSL::Digest::SHA256.hexdigest("tea")
puts OpenSSL::HMAC.hexdigest("SHA256", "secret", "tea")

signature = context.key.sign("SHA256", "two teas")
p context.cert.public_key.verify("SHA256", signature, "two teas"), context.cert.public_key.verify("SHA256", signature, "ten teas")
