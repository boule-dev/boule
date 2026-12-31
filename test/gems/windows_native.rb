# Uses gems whose C extensions are machine code. The output has to be the same in CRuby, except for what goes to $stderr.
require "timeout"
$stdout.sync = true
def try(name)
  puts "#{name}: #{yield}"
rescue Exception => e
  puts "#{name}: FAILED #{e.class}: #{e.message}", e.backtrace.first(4)
end
USES = {
  "pg" => lambda do
    c = PG.connect(host: "127.0.0.1", user: "postgres", password: ENV["PGPASSWORD"] || "root", dbname: "postgres")
    step = ->(name, &b) { puts "  #{name}: #{(b.call rescue "#{$!.class}: #{$!.message[/.*/]}").inspect}" }
    step.(:select) { c.exec("select 1 as a, 'ああ' as b").to_a }
    step.(:types) { c.type_map_for_results = PG::BasicTypeMapForResults.new(c); c.exec_params("select $1::int + 1 as a, now() > '2020-01-01' as b", [1]).to_a }
    step.(:copy) { c.exec("create temp table t (a int, b text)"); c.copy_data("copy t from stdin") { 3.times { |i| c.put_copy_data("#{i}\tああ#{i}\n") } }; c.exec("select * from t").values }
    step.(:error) { c.exec("select nothing") }
    step.(:others_run) { n = 0; x = Thread.new { loop { n += 1; sleep 0.01 } }; c.exec("select pg_sleep(0.5)"); x.kill; n > 5 }
    step.(:cancel) do
      late = Thread.new { c.exec("select pg_sleep(10)") rescue $!.class }
      sleep 0.3
      start = Time.now
      c.cancel
      [late.value, Time.now - start < 5]
    end
    step.(:timeout) { start = Time.now; [(Timeout.timeout(0.5) { c.exec("select pg_sleep(10)") } rescue $!.class), Time.now - start < 5] }
    step.(:after) { PG.connect(host: "127.0.0.1", user: "postgres", password: ENV["PGPASSWORD"] || "root", dbname: "postgres").exec("select 2 as a").to_a }
    step.(:nobody) { PG.connect(host: "127.0.0.1", port: 1) }
    PG.library_version / 10000
  end,
  "mysql2" => lambda do
    c = Mysql2::Client.new(host: "127.0.0.1", username: "root")
    ended = (Mysql2::Client.new(host: "127.0.0.1", username: "root", read_timeout: 1).query("select sleep(5)") rescue $!)
    [c.query("select 1 as a, 'ああ' as b, 1.5 as c, now() > 0 as d").to_a, (c.query("select nothing") rescue $!.message), ended.class, c.server_info[:version]].inspect
  end,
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
  "snappy" => lambda { Snappy.inflate(Snappy.deflate("abc" * 1000)) == "abc" * 1000 },
  "google-protobuf" => lambda { require "google/protobuf/struct_pb"; Google::Protobuf::Value.decode(Google::Protobuf::Value.encode(Google::Protobuf::Value.new(string_value: "ああ"))).inspect },
  "puma" => lambda { require "puma/puma_http11"; [Puma::HttpParser.new.execute({}, "GET / HTTP/1.1\r\n\r\n", 0), Puma.ssl?].inspect },
  "openssl" => lambda { [OpenSSL::Digest.hexdigest("SHA256", "a")[0, 8], OpenSSL::OPENSSL_LIBRARY_VERSION[/\AOpenSSL \d/], OpenSSL::PKey::EC.generate("prime256v1").dsa_sign_asn1("x" * 32).size > 60].inspect },
  "ox" => lambda { Ox.dump(Ox.parse("<a><b>1</b></a>")).delete("\n") },
  "nokogiri" => lambda { Nokogiri::HTML("<p>ああ<b>1</b>").css("b").text },
  "thin" => lambda { Thin::HttpParser.new.execute({}, "GET / HTTP/1.1\r\n\r\n", 0) },
  "unf_ext" => lambda { UNF::Normalizer.new.normalize("か\u3099", :nfc) }
}
require "socket"
ARGV.each do |name|
  try(name) do
    gem name
    require({ "google-protobuf" => "google/protobuf" }.fetch(name, name))
    file = $LOADED_FEATURES.grep(/\/extensions\/.*\.so\.dll\z|\/gems\/#{name}-.*\.so\.dll\z/).last
    warn "#{name}: #{file ? "#{File.basename(file)} (#{File.binread(file).include?("BSJB") ? "IL" : "machine code"})" : "no extension of Boule"}"
    USES.fetch(name).call
  end
end
