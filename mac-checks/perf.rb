require "socket"
def m(n); t=Process.clock_gettime(1); yield; puts "#{n} #{(Process.clock_gettime(1)-t).round(3)}"; end
2.times{
s=TCPServer.new("127.0.0.1",0); P=s.addr[1] unless defined?(P)
m("connect"){ 3000.times{ c=TCPSocket.new("127.0.0.1",s.addr[1]); a=s.accept; c.close; a.close } }
m("refused"){ 3000.times{ TCPSocket.new("127.0.0.1",1) rescue 0 } }
m("accept_nb none"){ 20000.times{ s.accept_nonblock(exception:false) } }
c=TCPSocket.new("127.0.0.1",s.addr[1]); a=s.accept
m("read_nb none"){ 20000.times{ c.read_nonblock(10,exception:false) } }
Thread.new{ while x=a.gets; a.write x; end }
m("roundtrip"){ 20000.times{ c.write "abc\n"; c.gets } }
m("new"){ 5000.times{ Socket.new(:INET,:STREAM).close } } }
