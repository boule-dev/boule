# the source of a reopen is closed by another thread, and its number goes to another file
require "socket"
File.write("/tmp/ra","A"*10); File.write("/tmp/rb","B"*10); bad=Hash.new(0)
20000.times{ t=File.open("/dev/null"); s=File.open("/tmp/ra"); go=false
 q=Thread.new{ Thread.pass until go; s.close; x=File.open("/tmp/rb"); x }
 r=begin; go=true; t.reopen(s); t.read; rescue IOError, SystemCallError => e; e.class.to_s; end
 q.value.close; t.close rescue 0; bad[r]+=1 }
p bad
