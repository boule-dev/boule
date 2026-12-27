require "socket"; require "digest"; require "timeout"
R=Random.new(5)
def pair(k); return UNIXSocket.pair if k==1; s = TCPServer.new("127.0.0.1", 0); c = TCPSocket.new("127.0.0.1", s.addr[1]); [c, s.accept]; end
2.times{|k| %i[write write_nonblock syswrite send send_nb interrupted].each{|m| c,a=pair(k); c.setsockopt(:SOCKET,:SNDBUF,20000); d=Digest::SHA256.new; n=0
 th=Thread.new{ e=Digest::SHA256.new; z=0; r=Random.new(1); while x=(a.readpartial(r.rand(1..70000)) rescue nil); e<<x; z+=x.size; sleep 0.0002 if r.rand(4)==0; end; [z,e.hexdigest] }
 partial=0
 150.times{ s=R.bytes(R.rand(1..300000))
  if m==:interrupted
    t=Thread.new{ begin; c.write(s); nil; rescue ArgumentError; :i; end }; sleep 0.0005; t.raise(ArgumentError) if t.alive?; begin; t.value; rescue ArgumentError; end; next
  end
  o=0; while o<s.bytesize
   w= case m when :write then c.write(s) when :syswrite then c.syswrite(s.byteslice(o..)) when :send then c.send(s.byteslice(o..),0)
      when :write_nonblock then c.write_nonblock(s.byteslice(o..),exception:false) else c.sendmsg_nonblock(s.byteslice(o..),exception:false) end
   (IO.select(nil,[c]);next) if w==:wait_writable; partial+=1 if w<s.bytesize-o; d<<s.byteslice(o,w); o+=w; n+=w; end }
 c.close; got=th.value; puts "#{k} #{m} #{m==:interrupted ? got[0]>0 : got==[n,d.hexdigest]}"; $stderr.puts "partial #{partial}" } }
