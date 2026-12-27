require "socket"
def e; yield; rescue Exception => x; x.message; end
3.times{ bad=0; port=nil; tm=[]; 1000.times { s=begin; TCPServer.new("127.0.0.1",port||0); rescue Errno::EADDRINUSE; bad+=1; sleep 0.01; retry; end; port=s.addr[1]; th=Thread.new{e{s.accept}}; sleep 0.0005; q=Process.clock_gettime(1); s.close; tm<<Process.clock_gettime(1)-q; }; p rebind: bad, close_us: (tm.sort[500]*1e6).round, max: (tm.max*1e6).round }




