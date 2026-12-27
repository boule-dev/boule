RUBY=ARGV.empty? ? ["ruby","--disable-gems"] : ARGV
def t(n,code,&k); r,w=IO.pipe; pid=spawn(*RUBY,"-e","$stdout.sync=true\n"+code,out: w,err: File::NULL,pgroup: true); w.close; r.gets; k&.call(pid); out=nil; th=Thread.new{r.read}; (Process.kill(:KILL,pid);out="HANG") unless th.join(20); out||=th.value; _,s=Process.wait2(pid); puts "#{n}: #{out.inspect} exit=#{s.exitstatus.inspect} sig=#{s.termsig.inspect}"; end
GC_="a=2.times.map{Thread.new{loop{ Array.new(1000){'x'*50}; GC.start }}};"
t("none, killed","puts 1; sleep 15"){sleep 0.5; Process.kill(:USR1,_1)}
t("trap under GC","n=0; trap(:USR1){n+=1}; #{GC_} puts 1; sleep 0.01 until n>=20; puts :ok; exit!(0)"){|q| 200.times{Process.kill(:USR1,q) rescue 0; sleep 0.01}}
t("ignore under GC","trap(:USR1,'IGNORE'); #{GC_} puts 1; sleep 2; puts :ok; exit!(0)"){|q| 100.times{Process.kill(:USR1,q) rescue 0; sleep 0.01}}
t("default again","trap(:USR1){}; trap(:USR1,'DEFAULT'); #{GC_} puts 1; sleep 10"){sleep 0.3; Process.kill(:USR1,_1)}
t("system default","trap(:USR1){}; trap(:USR1,'SYSTEM_DEFAULT'); #{GC_} puts 1; sleep 10"){sleep 0.3; Process.kill(:USR1,_1)}
t("self","trap(:USR1){puts :got}; puts 1; Process.kill(:USR1,$$); sleep 0.3; puts :ok")
t("self in a thread","trap(:USR1){puts :got}; puts 1; Thread.new{Process.kill(:USR1,$$)}.join; sleep 0.3; puts :ok")
t("own group","trap(:USR1){puts :got}; puts 1; Process.kill(:USR1,0); sleep 0.3; puts :ok")
t("own group by number","trap(:USR1){puts :got}; puts 1; Process.kill(:USR1,-Process.getpgrp); sleep 0.3; puts :ok")
t("child sends","trap(:USR1){puts :got}; puts 1; system('kill -USR1 '+$$.to_s); sleep 0.3; puts :ok")
t("child ignores","trap(:USR1,'IGNORE'); puts 1; system('kill -USR1 $$; echo alive'); IO.popen(['/bin/sh','-c','kill -USR1 $$; echo alive2']){puts _1.read}; puts :ok")
t("child default","trap(:USR1){}; puts 1; system('kill -USR1 $$; echo alive'); p $?.termsig")
t("exec ignores","trap(:USR1,'IGNORE'); puts 1; exec('/bin/sh','-c','kill -USR1 $$; echo alive')")
t("exec default","trap(:USR1){}; puts 1; exec('/bin/sh','-c','kill -USR1 $$; echo alive')")
t("sleep ends","trap(:USR1){Thread.main.raise 'x'}; puts 1; begin; sleep 10; rescue => e; puts e.message; end"){sleep 0.5; Process.kill(:USR1,_1)}
