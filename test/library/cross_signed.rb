# Certificates of an authority X that has two: one of its own, and one that the authority R has signed, as with Let's Encrypt. Whatever .NET takes
# first, a server is trusted if there is a way to a root of the store, and only then. packages_smoke.py runs this on every system.
require "openssl"

K = Hash.new { |all, n| all[n] = OpenSSL::PKey::EC.generate("prime256v1") }
$number = 0
def make(name, key, by, by_key, ca: true, from: Time.utc(2026), to: Time.utc(2126), limits: nil, constraints: ca ? "CA:TRUE" : "CA:FALSE")
  c = OpenSSL::X509::Certificate.new
  c.version, c.serial, c.public_key = 2, $number += 1, K[key]
  c.subject, c.issuer = [name, by].map { |n| OpenSSL::X509::Name.parse("/O=Boule test/CN=#{n}") }
  c.not_before, c.not_after = from, to
  factory = OpenSSL::X509::ExtensionFactory.new(c, c)
  c.add_extension factory.create_extension("basicConstraints", constraints, true)
  c.add_extension factory.create_extension("nameConstraints", limits, true) if limits
  c.add_extension factory.create_extension("subjectAltName", "DNS:localhost") unless ca
  c.sign(K[by_key], "SHA256")
end
root, own, cross = make("R", :r, "R", :r), make("X", :x, "X", :x), make("X", :x, "R", :r)
mid = make("M", :m, "X", :x)
leaf, old = make("L", :l, "M", :m, ca: false), make("L", :l, "M", :m, ca: false, from: Time.utc(2020), to: Time.utc(2021))
expired = make("X", :x, "R", :r, from: Time.utc(2020), to: Time.utc(2021))
other_key, false_root = make("X", :y, "R", :r), make("X", :x, "R", :q)
no_ca, short = make("X", :x, "R", :r, constraints: "CA:FALSE"), make("X", :x, "R", :r, constraints: "CA:TRUE,pathlen:0")
limited = make("X", :x, "R", :r, limits: "DER:" + "0\x0F\xA0\x0D0\x0B\x82\x09otherhost".b.unpack1("H*")) # permitted;DNS:otherhost
other = make("X", :x, "Q", :q)
forged = make("M", :m, "X", :z) # says that it is from X, but another key has signed it

$failed = 0
def check(name, expected, trusted, sent, certificate)
  sent.permutation do |list|
    store = OpenSSL::X509::Store.new
    trusted.each { |c| store.add_cert(c) }
    result = store.verify(certificate, list)
    next if result == expected
    $failed += 1
    puts "FAIL #{name}: #{result}, #{store.error_string}, #{store.chain.map { |c| "#{c.subject.to_a.last[1]}#{c.serial}" }}, sent #{list.map(&:serial)}"
  end
end

check "only the one from R", true, [root], [mid, cross], leaf
check "both", true, [root], [mid, own, cross], leaf
check "only the one from R, and X is trusted", true, [own], [mid, cross], leaf
check "the first one is expired", true, [root], [mid, expired, cross], leaf
check "one from an authority that nobody knows", true, [root], [mid, own, other, cross], leaf
check "an expired server", false, [root], [mid, own, cross], old
check "only its own", false, [root], [mid, own], leaf
check "nothing is trusted", false, [], [mid, own, cross], leaf
check "the one from R is expired", false, [root], [mid, own, expired], leaf
check "the one from R is for another key", false, [root], [mid, own, other_key], leaf
check "R has not signed it", false, [root], [mid, own, false_root], leaf
check "X has not signed the one below", false, [root], [forged, own, cross], leaf
check "it is not for an authority", false, [root], [mid, own, no_ca], leaf
check "it allows no authority below X", false, [root], [mid, own, short], leaf
check "it is for other names", false, [root], [mid, own, limited], leaf

# a program that accepts expired certificates gets no others by that
too_late = ->(ok, context) { ok || context.error == OpenSSL::X509::V_ERR_CERT_HAS_EXPIRED }
[[[root], mid, true], [[], mid, false], [[root], forged, false]].each do |trusted, middle, expected|
  store = OpenSSL::X509::Store.new
  trusted.each { |c| store.add_cert(c) }
  [middle, own, cross].permutation do |list|
    next if store.verify(old, list, &too_late) == expected
    $failed += 1
    puts "FAIL an expired server that the program accepts: #{!expected}, #{trusted.size} roots, sent #{list.map(&:serial)}"
  end
end

# A connection: the program sees what the server has sent, and not what the system knows. Not on Windows, where .NET
# puts what a server sends besides its own certificate into the store of the user, and leaves it there.
require "socket"
listener = TCPServer.new("127.0.0.1", 0)
(Gem.win_platform? ? [] : [[[root], true], [[], false]]).each do |trusted, expected|
  server = Thread.new do
    context = OpenSSL::SSL::SSLContext.new
    context.cert, context.key, context.extra_chain_cert = leaf, K[:l], [mid, cross]
    OpenSSL::SSL::SSLSocket.new(listener.accept, context).tap { |s| s.sync_close = true }.accept.close
  rescue OpenSSL::SSL::SSLError, SystemCallError
    nil # the client does not like it
  end
  context = OpenSSL::SSL::SSLContext.new
  context.verify_mode, context.cert_store = OpenSSL::SSL::VERIFY_PEER, OpenSSL::X509::Store.new
  trusted.each { |c| context.cert_store.add_cert(c) }
  client = OpenSSL::SSL::SSLSocket.new(TCPSocket.new("127.0.0.1", listener.addr[1]), context)
  client.sync_close = true
  result = (client.connect.peer_cert_chain.map { |c| c.serial.to_i } rescue $!.class)
  client.close
  server.join
  next if result == (expected ? [leaf, mid, cross].map { |c| c.serial.to_i } : OpenSSL::SSL::SSLError)
  $failed += 1
  puts "FAIL a connection, #{trusted.size} roots: #{result}"
end
puts "ok" if $failed == 0
exit $failed == 0
