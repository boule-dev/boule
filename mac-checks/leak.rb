# A server that starts programs: no connection, pipe or socket pair may reach a program by chance. It would keep the connection open.
require "socket"
srv=TCPServer.new("127.0.0.1",0); port=srv.addr[1]; stop=false; pids=Queue.new
sp=2.times.map{ Thread.new{ until stop; pids<<spawn("/bin/sleep","2"); sleep 0.001; end } }
acc=Thread.new{ loop{ a=srv.accept; a.write "x"; a.close } }
late=Hash.new(0); n=0; t0=Process.clock_gettime(Process::CLOCK_MONOTONIC)
while Process.clock_gettime(Process::CLOCK_MONOTONIC)-t0<8
  c=TCPSocket.new("127.0.0.1",port); s=Process.clock_gettime(Process::CLOCK_MONOTONIC); c.read; late[:accept]+=1 if Process.clock_gettime(Process::CLOCK_MONOTONIC)-s>0.5; c.close
  r,w=IO.pipe; w.close; late[:pipe]+=1 unless IO.select([r],nil,nil,0.5); r.close
  u,v=UNIXSocket.pair; v.close; late[:pair]+=1 unless IO.select([u],nil,nil,0.5); u.close; n+=1
end
stop=true; sp.each(&:join); (Process.kill(:KILL,pids.pop) rescue 0) until pids.empty?; Process.waitall
p late: late, rounds_over_100: n>100
