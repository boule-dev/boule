require "socket"
s=TCPServer.new("127.0.0.1",0)
pid=spawn(*ARGV,"-e",'require "socket"; c=TCPSocket.new("127.0.0.1",'+s.addr[1].to_s+'); c.sync=false; c.write "at exit"; d=TCPSocket.new("127.0.0.1",'+s.addr[1].to_s+'); d.sync=false; d.write "lost"; d=nil; e=c.dup; e.sync=false; e.write "+dup"; ')
a=s.accept; b=s.accept; p [a.read,b.read].map{_1.chars.sort.join}; Process.wait pid; p $?.exitstatus
