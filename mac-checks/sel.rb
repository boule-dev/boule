require "socket"
def e; yield; rescue Exception=>x; "#{x.class}: #{x.message}"; end
def cpu = Process.clock_gettime(Process::CLOCK_PROCESS_CPUTIME_ID)
Process.setrlimit(:NOFILE,4096) rescue p $!
l=1200.times.map{IO.pipe}; l[1100][1].write "x"; r=IO.select(l.map(&:first),nil,nil,2); p r&.first&.map{|q| l.index{|a,_|a==q}}, l[1150][0].fileno>1024
th=Thread.new{l[1150][0].read(1)}; sleep 0.1; l[1150][1].write "q"; p th.value; th=Thread.new{e{l[1151][0].read(1)}}; sleep 0.1; l[1151][0].close; p th.value; l.flatten.each{_1.close unless _1.closed?}
a,b=IO.pipe; c=cpu; IO.select([a],nil,nil,1); th=Thread.new{a.read}; sleep 1; p idle: cpu-c<0.4; b.close; p th.value
a,b=IO.pipe; p IO.select([a,a],[b],[a],0).map(&:size), IO.select([a],[b,b],nil,0).map(&:size); a.close; p IO.select(nil,[b],nil,1)&.map(&:size), e{b.write_nonblock "x"}
File.delete("/tmp/ff") rescue 0; File.mkfifo("/tmp/ff"); th=Thread.new{File.open("/tmp/ff"){_1.read}}; sleep 0.1; File.open("/tmp/ff","w"){_1.write "f"}; p th.join(3)&.value
f=File.open("/etc/hosts"); p IO.select([f],nil,nil,0)&.first&.size; f.close; p e{IO.select([f],nil,nil,0)}
s=TCPServer.new("127.0.0.1",0); p IO.select([s],nil,nil,0); c=TCPSocket.new("127.0.0.1",s.addr[1]); p IO.select([s],nil,nil,1)&.first&.size; x=s.accept; c.send "!",Socket::MSG_OOB; p IO.select(nil,nil,[x],1)&.last&.size
