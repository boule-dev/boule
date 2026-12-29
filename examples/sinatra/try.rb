# Starts the program that `boule build` has made and sends it some requests: boule try.rb [directory of the program]
require "net/http"
require "socket"

program = File.expand_path("server", ARGV[0] || "#{__dir__}/out")
port = Addrinfo.tcp("127.0.0.1", 0).bind { it.local_address.ip_port }
log = IO.popen([{ "APP_ENV" => "production" }, program, "-o", "127.0.0.1", "-p", port.to_s, err: %i[child out]])

begin
  http = Net::HTTP.new("127.0.0.1", port)
  tries = 0
  begin
    http.start
  rescue Errno::ECONNREFUSED
    raise "the server does not start" if (tries += 1) > 600
    sleep 0.1
    retry
  end

  puts "GET /", http.get("/").body[/<p>.*<\/p>/]
  puts "POST /", http.post("/", "name=Ada+%3C3").code
  puts "GET /", http.get("/").body[/<li>.*<\/li>/]
  puts "POST / without a name", http.post("/", "").then { "#{it.code} #{it.body}" }
  puts "GET /style.css", http.get("/style.css").then { "#{it.code} #{it["content-type"]}" }
  puts "GET /app.rb", http.get("/app.rb").code
ensure
  http&.finish if http&.started?
  Process.kill("TERM", log.pid)
  output = log.read
  puts output if $!
end
