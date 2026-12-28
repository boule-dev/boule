# Starts the program that `boule build` has made and sends it some requests: boule try.rb [directory of the program]
require "net/http"
require "socket"

directory = File.expand_path(ARGV[0] || "#{__dir__}/out")
port = Addrinfo.tcp("127.0.0.1", 0).bind { it.local_address.ip_port }
environment = { "RAILS_ENV" => "production", "SECRET_KEY_BASE" => "only for this", "PORT" => port.to_s }
rails = "#{directory}/bin/rails"
# db:prepare looks for a Rakefile in the current directory, as it does with Ruby, so both commands run in that of the program

output = IO.popen([environment, rails, "db:prepare", chdir: directory, err: %i[child out]], &:read)
abort output unless $?.success?
puts "db:prepare", output[/^== .*: migrated/]

log = IO.popen([environment, rails, "server", "-b", "127.0.0.1", chdir: directory, err: %i[child out]])
begin
  http = Net::HTTP.new("127.0.0.1", port)
  tries = 0
  begin
    http.start
  rescue Errno::ECONNREFUSED
    raise "the server does not start" if (tries += 1) > 1200
    sleep 0.1
    retry
  end

  cookie = nil
  show = lambda do |response|
    cookie = response["set-cookie"]&.[](/[^;]+/) || cookie
    puts response.code, response.body.scan(/<h1>.*?<\/h1>|<li>[^<]*|<p class="error">.*?<\/p>/).map(&:strip)
    response.body
  end
  puts "GET /"
  page = show[http.get("/")]
  # the forms have a token against requests from other sites
  add = lambda do |text|
    token = page[/<form action="\/notes".*?name="authenticity_token" value="([^"]+)"/m, 1]
    puts "POST /notes #{text.inspect}"
    show[http.post("/notes", URI.encode_www_form("authenticity_token" => token, "note[text]" => text), "Cookie" => cookie)]
  end
  add["Water the <plants>"]
  puts "GET /notes"
  page = show[http.get("/notes", "Cookie" => cookie)]
  add[""]
  puts "GET /style.css", http.get("/style.css").code
ensure
  http&.finish if http&.started?
  Process.kill("TERM", log.pid)
  output = log.read
  puts output if $! || ENV["LOG"]
end
