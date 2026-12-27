require "socket"
# random opening, closing, dup, reopen from 4 threads: own data only
srv=TCPServer.new("127.0.0.1",0); P=srv.addr[1]
Thread.new{ loop{ a=srv.accept; Thread.new{ while l=a.gets; a.write l; end; a.close rescue 0 } } }
Thread.new{ loop{ GC.start; sleep 0.003 } }
bad=Queue.new
4.times.map{|i| Thread.new{ r=Random.new(i); File.write("/tmp/fd#{i}","file#{i}\n"*3)
 400.times{|k| begin
  c=TCPSocket.new("127.0.0.1",P); id="t#{i}-#{k}\n"
  case r.rand(6)
  when 0 then d=c.dup; c.close; c=d
  when 1 then d=TCPSocket.new("127.0.0.1",P); c.reopen(d); d.close
  when 2 then th=Thread.new{c.read rescue 0}; sleep 0.0002; c.close; th.join; c=TCPSocket.new("127.0.0.1",P)
  when 3 then d=TCPSocket.for_fd(c.fileno); c.autoclose=false; c=d
  when 4 then th=Thread.new{ begin; c.read; rescue ArgumentError; end }; sleep 0.0002; th.raise ArgumentError; th.join
  end
  f=File.open("/tmp/fd#{i}"); c.write id; g=c.gets; bad<<[i,k,g] if g!=id; bad<<[i,k,:file] if f.read!="file#{i}\n"*3; f.close; r.rand(3)==0 ? c=nil : c.close
 rescue => e; bad<<[i,k,e.class,e.message,e.backtrace[0]]; end } } }.each(&:join)
p bad.size; 5.times{ p bad.pop unless bad.empty?}
