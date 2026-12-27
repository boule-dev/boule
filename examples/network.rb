# TCP servers and clients with socket, and HTTP requests with net/http.
require "net/http"
require "socket"

# a server that answers each line
server = TCPServer.new("127.0.0.1", 0) # 0: any free port
Thread.new do
  while client = server.accept
    Thread.new(client) do |io|
      while line = io.gets(chomp: true)
        io.puts line.reverse
      end
      io.close
    end
  end
end

TCPSocket.open("127.0.0.1", server.local_address.ip_port) do |socket|
  %w[tea bread].each do |word|
    socket.puts word
    puts "#{word} -> #{socket.gets}"
  end
end

# a very small web server
web = TCPServer.new("127.0.0.1", 0)
Thread.new do
  while client = web.accept
    verb, path, = client.gets.split
    size = 0
    while (header = client.gets(chomp: true)) != ""
      size = header[/\d+/].to_i if header.downcase.start_with?("content-length:")
    end
    body = client.read(size)
    text = path == "/lost" ? "" : "#{verb} #{path} #{body}".strip
    status = path == "/lost" ? "404 Not Found" : "200 OK"
    client.write "HTTP/1.1 #{status}\r\nContent-Type: text/plain\r\nContent-Length: #{text.bytesize}\r\nConnection: close\r\n\r\n#{text}"
    client.close
  end
end

uri = URI("http://127.0.0.1:#{web.local_address.ip_port}")
puts Net::HTTP.get(uri + "/menu?day=1")
puts Net::HTTP.post(uri + "/orders", "two teas").body
answer = Net::HTTP.get_response(uri + "/lost")
puts "#{answer.code} #{answer.message}: #{answer.class}"

# the other end may not be there
begin
  TCPSocket.new("127.0.0.1", 1)
rescue Errno::ECONNREFUSED => e
  puts e.class
end
