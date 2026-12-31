# Uses windows_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "socket"
require "#{ARGV[0]}/windows_test"
T = WindowsTest
$stdout.sync = true

def t(name)
  puts "#{name}: #{yield.inspect}"
rescue Exception => e
  puts "#{name}: #{e.class}: #{e.message}"
end
def pair
  server = TCPServer.new("127.0.0.1", 0)
  [TCPSocket.new("127.0.0.1", server.addr[1]), server.accept]
end

a, b = pair
t(:is_socket) { [T.socket?(a.fileno), T.socket?(0), T.socket?(987)] }
t(:close) do
  number, handle = a.fileno, T.handle_of(a.fileno)
  [T.close_number(number), b.read, T.open?(handle), T.close_number(number)]
end
b.close
t(:unwrap) do
  c, d = pair
  number, handle = c.fileno, T.handle_of(c.fileno)
  [T.unwrap(number), T.open?(handle), T.socket?(number), T.send_to_socket(handle, "abc"), d.readpartial(9), T.close_handle(handle), d.read]
end
t(:unwrap_pipe) do
  r, w = IO.pipe
  number, handle = w.fileno, T.handle_of(w.fileno)
  [T.unwrap(number), T.open?(handle), T.close_number(number), T.send_to_handle(handle, "abc"), T.close_handle(handle), r.read]
end
t(:wrap) do
  c, d = pair
  number = T.wrap(T.handle_of(c.fileno))
  [T.socket?(number), T.unwrap(number), c.write("abc"), d.readpartial(9)]
end

t(:wait_events) { [T.wait_events(true, 1000), T.wait_events(false, 20)] }
t(:end_wait) do
  start = Time.now
  x = Thread.new { T.wait_events(false, 9000) }
  x.report_on_exception = false
  others = 0
  5.times { sleep 0.02; others += 1 }
  x.raise("stop")
  [others, (x.value rescue $!), Time.now - start < 5]
end

t(:exists) { T.send_signal($$, 0) }
t(:nobody) { T.send_signal(999_999, 0) }
t(:negative) { T.send_signal(-1, 9) }
t(:unknown) { T.send_signal($$, 55) }
child = spawn("ping -n 20 127.0.0.1", out: File::NULL)
t(:other_term) { T.send_signal(child, 15) }
t(:kill) { [T.send_signal(child, 9), Process.wait2(child)[1].exited?] }
t(:own_int) { T.send_signal($$, 2); sleep 2 }
t(:own_trapped) do
  seen = Queue.new
  trap("INT") { |n| seen << n }
  [T.send_signal($$, 2), seen.pop(timeout: 2)]
end
