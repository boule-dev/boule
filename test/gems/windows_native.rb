# Uses gems whose C extensions are machine code. Prints one line for each gem.
def try(name)
  puts "#{name}: #{yield}"
rescue Exception => e
  puts "#{name}: FAILED #{e.class}: #{e.message}", e.backtrace.first(4)
end
USES = {
  "pg" => lambda do
    c = PG.connect(host: "127.0.0.1", user: "postgres", password: ENV["PGPASSWORD"] || "root", dbname: "postgres")
    c.type_map_for_results = PG::BasicTypeMapForResults.new(c)
    c.exec("create temp table t (a int, b text)")
    c.copy_data("copy t from stdin") { 3.times { |i| c.put_copy_data("#{i}\tああ#{i}\n") } }
    error = (c.exec("select nothing") rescue $!)
    late = Thread.new { c.exec("select pg_sleep(20)") }
    sleep 0.3
    start = Time.now
    c.cancel
    [c.exec_params("select * from t where a > $1", [0]).to_a, error.class, error.message[/.*/], (late.value rescue $!.class), Time.now - start < 5, PG.library_version].inspect
  end,
  "mysql2" => lambda do
    c = Mysql2::Client.new(host: "127.0.0.1", username: "root")
    ended = (Mysql2::Client.new(host: "127.0.0.1", username: "root", read_timeout: 1).query("select sleep(5)") rescue $!)
    [c.query("select 1 as a, 'ああ' as b, 1.5 as c, now() > 0 as d").to_a, (c.query("select nothing") rescue $!.message), ended.class, c.server_info[:version]].inspect
  end,
  "hiredis-client" => lambda { [RedisClient::HiredisConnection, (RedisClient.config(host: "127.0.0.1", port: 1, driver: :hiredis).new_client.call("PING") rescue $!)].inspect },
  "eventmachine" => lambda do
    seen = []
    EM.run do
      server = Module.new { define_method(:receive_data) { |x| send_data(x.upcase); close_connection_after_writing } }
      client = Module.new { define_method(:post_init) { send_data("abc") }; define_method(:receive_data) { |x| seen << x }; define_method(:unbind) { EM.stop } }
      EM.start_server("127.0.0.1", 18099, server)
      EM.connect("127.0.0.1", 18099, client)
      EM.add_timer(5) { seen << :late; EM.stop }
    end
    seen.inspect
  end,
  "nio4r" => lambda do
    s = NIO::Selector.new
    r, w = Socket.tcp_server_sockets("127.0.0.1", 0).first.then { |server| c = TCPSocket.new("127.0.0.1", server.local_address.ip_port); [server.accept[0], c] }
    s.register(r, :r).value = 5
    before = s.select(0.1)
    w << "a"
    [s.backend, before, s.select(2)&.map(&:value)].inspect
  end,
  "snappy" => lambda { Snappy.inflate(Snappy.deflate("abc" * 1000)) == "abc" * 1000 },
  "google-protobuf" => lambda { require "google/protobuf/struct_pb"; Google::Protobuf::Value.decode(Google::Protobuf::Value.encode(Google::Protobuf::Value.new(string_value: "ああ"))).inspect },
  "puma" => lambda { require "puma/puma_http11"; [Puma::HttpParser.new.execute({}, "GET / HTTP/1.1\r\n\r\n", 0), Puma.ssl?].inspect },
  "bigdecimal" => lambda { BigDecimal("1.25").sqrt(20).to_s },
  "hiredis" => lambda { require "hiredis/reader"; r = Hiredis::Reader.new; r.feed("*2\r\n:1\r\n$3\r\nabc\r\n"); r.gets.inspect },
  "unf_ext" => lambda { UNF::Normalizer.new.normalize("か\u3099", :nfc) }
}
require "socket"
ARGV.each do |name|
  try(name) do
    require({ "google-protobuf" => "google/protobuf", "nio4r" => "nio", "hiredis-client" => "hiredis-client" }.fetch(name, name))
    file = $LOADED_FEATURES.grep(/\.so\.dll\z/).last
    "#{File.binread(file, 4096).include?("BSJB") ? "IL?" : ""}#{file && File.basename(file)} #{USES.fetch(name).call}"
  end
end
