require "socket"; require "timeout"
def t(n); s=Process.clock_gettime(1); r=begin; Timeout.timeout(40) { yield }; rescue Exception => e; "#{e.class}: #{e.message}"; end; puts "#{n}: #{r.inspect}"; $stderr.puts "#{n} #{(Process.clock_gettime(1)-s).round(2)}"; end
def e; yield; rescue Exception => x; "#{x.class}: #{x.message}".gsub(/\d{4,}/,"N"); end
def pair; s = TCPServer.new("127.0.0.1", 0); c = TCPSocket.new("127.0.0.1", s.addr[1]); [c, s.accept, s]; end
def fds = Dir.children("/dev/fd").size
A6=Addrinfo.tcp("127.0.0.1",0)
t("proto6 bind") { a=Socket.new(:INET,:STREAM,6); a.bind A6; b=Socket.new(:INET,:STREAM,6); [a.getsockopt(:SOCKET,:REUSEADDR).int, e{b.bind a.local_address}] }
t("proto6 timewait") { s=TCPServer.new("127.0.0.1",0); port=s.addr[1]; c=TCPSocket.new("127.0.0.1",port); a=s.accept; a.close; c.read; c.close; s.close; b=Socket.new(:INET,:STREAM,6); e{b.bind Addrinfo.tcp("127.0.0.1",port)} }
t("Socket.tcp local port twice") { s=TCPServer.new("127.0.0.1",0); s2=TCPServer.new("127.0.0.1",0); c=Socket.tcp("127.0.0.1",s.addr[1],"127.0.0.1",0); port=c.local_address.ip_port; e{Socket.tcp("127.0.0.1",s2.addr[1],"127.0.0.1",port).class} }
t("TCPSocket local port twice") { s=TCPServer.new("127.0.0.1",0); s2=TCPServer.new("127.0.0.1",0); c=TCPSocket.new("127.0.0.1",s.addr[1],"127.0.0.1",0); port=c.addr[1]; [e{TCPSocket.new("127.0.0.1",s2.addr[1],"127.0.0.1",port).class}, e{TCPServer.new("127.0.0.1",port).class}] }
t("rebind while accept") { h=Hash.new(0); port=nil; 400.times { s=nil; s=begin; TCPServer.new("127.0.0.1",port||0); rescue => x; h[x.class]+=1; port=nil; next; end; port=s.addr[1]; th=Thread.new{e{s.accept}}; Thread.pass; sleep 0.0005; s.close; h[th.value]+=1 }; h.keys }
t("close while read, reused") { bad=0; 600.times { c,a,s=pair; th=Thread.new{ e{c.read} }; sleep 0.0003 if rand<0.5; c.close; f=File.open("/etc/hostname"); r=f.read; bad+=1 if r!=File.read("/etc/hostname"); a.close; s.close; v=th.value; bad+=1 unless v=~/IOError/||v==""; f.close }; bad }
t("double close") { bad=[]; 300.times { c,a,s=pair; q=4.times.map{Thread.new{e{c.close}}}; f=5.times.map{File.open("/dev/null")}; q.each{(v=_1.value)&&bad<<v}; f.each{|x| x.stat; x.close}; a.close; s.close }; bad.uniq }
t("raise in read") { h=Hash.new(0); 300.times { c,a,s=pair; th=Thread.new{ begin; c.read; rescue RuntimeError=>x; h[x.message]+=1; end; e{c.write "k"} }; sleep 0.0004; th.raise "stop"; th.join; c.close; h[a.read]+=1; a.close; s.close }; h }
t("timeout read") { c,a,s=pair; r=50.times.map{ begin; Timeout.timeout(0.002){c.read 1}; rescue Timeout::Error; :t; end }.tally; a.write "z"; [r,c.read(1)] }
t("timeout write") { c,a,s=pair; n=0; r=(begin; Timeout.timeout(0.3){ loop{ n+=c.write("x"*100000) } }; rescue Timeout::Error; :t; end); c.close; got=a.read.size; [r, got>=n] }
t("close while write") { h=Hash.new(0); 60.times { c,a,s=pair; th=Thread.new{ e{ loop{ c.write "x"*200000 } } }; sleep 0.003; c.close; h[th.value]+=1; a.read; a.close; s.close }; h }
t("kill accept") { 200.times { s=TCPServer.new("127.0.0.1",0); th=Thread.new{s.accept}; sleep 0.0004; th.kill; th.join; c=TCPSocket.new("127.0.0.1",s.addr[1]); x=s.accept; c.write "1"; raise "bad" if x.read(1)!="1"; [c,x,s].each(&:close) }; :ok }
t("child keeps") { 30.times.map { c,a,s=pair; pid=spawn("cat >/dev/null; echo done >&2",in: a, err: a); th=Thread.new{e{a.read}}; sleep 0.002; a.close; c.write "q"; c.close_write; r=c.read; Process.wait pid; th.value; r }.tally }
t("child listener") { s=TCPServer.new("127.0.0.1",0); port=s.addr[1]; pid=spawn("sleep 0.5",3=>s); th=Thread.new{e{s.accept}}; sleep 0.02; s.close; r=[e{TCPSocket.new("127.0.0.1",port).class}]; Process.wait pid; r<<e{TCPSocket.new("127.0.0.1",port).class}<<th.value }
t("popen inherits") { c,a,s=pair; io=IO.popen("cat","r+"); a.close; r=IO.select([c],nil,nil,1)&&c.read; io.close; r }
t("lost while child") { c,a,s=pair; pid=spawn("sleep 0.4; echo late",out: a); a=nil; 4.times{GC.start; sleep 0.02}; r=c.read; Process.wait pid; r }
def lose(n,p) = n.times { x=TCPSocket.new("127.0.0.1",p); x.sync=false; x.write "w" }
t("gc") { s=TCPServer.new("127.0.0.1",0); f=fds; got=0; 20.times { lose(50,s.addr[1]); l=50.times.map{s.accept}; 3.times{GC.start; sleep 0.01}; l.each{IO.select([_1],nil,nil,2)&& (got+=_1.read.size)}; l.each(&:close) }; 5.times{GC.start;sleep 0.02}; [got>=980, fds-f<8] }
t("gc threads") { s=TCPServer.new("127.0.0.1",0); port=s.addr[1]; stop=false; g=Thread.new{ until stop; GC.start; sleep 0.002; end }; srv=Thread.new{ loop{ a=s.accept; Thread.new{ a.write(a.gets); a.close } } }; r=6.times.map{|i| Thread.new{ 200.times.map{|k| c=TCPSocket.new("127.0.0.1",port); c.puts "#{i}-#{k}"; c.gets=="#{i}-#{k}\n" }.all? } }.map(&:value); stop=true; srv.kill; g.join; r }
t("gc temp") { r=200.times.map { a,b=UNIXSocket.pair; b.write "ab"; b.close; b=nil; GC.start if rand<0.2; a.read }.tally }
t("select lost") { c,a,s=pair; th=Thread.new{ sleep 0.05; GC.start; a.write "s" }; IO.select([c],nil,nil,3)&.first&.size }
t("trap close") { c,a,s=pair; trap("USR1"){ c.close }; Thread.new{sleep 0.1; Process.kill("USR1",$$)}; r=e{c.read}; [r,c.closed?,a.read] }
t("trap close write") { c,a,s=pair; trap("USR1"){ c.close }; Thread.new{sleep 0.2; Process.kill("USR1",$$)}; r=e{loop{c.write "x"*100000}}; [r,c.closed?] }
t("reopen while read") { h=Hash.new(0); 100.times { c,a,s=pair; c2,a2,s2=pair; th=Thread.new{e{c.read(1)}}; sleep 0.0005; c.reopen c2; a2.write "n"; a.close; h[th.join(2)&.value]+=1; [c,c2,a2,s,s2].each{_1.close} }; h.keys.size<=2 && h }
t("autoclose") { c,a,s=pair; c.autoclose=false; c.autoclose=true; c.autoclose=false; n=c.fileno; c.close; i=IO.for_fd(n); e{i.write "y"}.tap{e{i.close}} }
t("autoclose dup") { c,a,s=pair; d=c.dup; c.autoclose=false; c.reopen d; n=c.fileno; c=nil; 3.times{GC.start;sleep 0.02}; i=IO.for_fd(n); i.write "y"; i.close; d.close; a.read }
t("emfile") { l=[]; r=e{loop{l<<Socket.new(:INET,:STREAM)}}; l.each(&:close); r } if Process.setrlimit(:NOFILE,300)||true
t("emfile gc") { 900.times{Socket.new(:INET,:STREAM)}; :ok }
t("emfile accept") { s=TCPServer.new("127.0.0.1",0); 700.times{ c=TCPSocket.new("127.0.0.1",s.addr[1]); s.accept }; :ok }
t("exit flush") { 2.times.map { r,w=UNIXSocket.pair; r.read_nonblock(1,exception:false) } }
