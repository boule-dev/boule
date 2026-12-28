# Runs a program in a terminal of its own and answers its questions, with `pty` and `expect`. Many programs ask only in a terminal, or write
# their output at once only there. Not for Windows.
require "pty"
require "expect"

SETUP = <<~SH
  test -t 0 && echo "This is a terminal."
  printf "Your name? "; read name
  stty -echo; printf "Your password? "; read password; stty echo; echo
  echo "Welcome, $name! Your password has ${#password} characters."
SH

PTY.spawn("sh", "-c", SETUP) do |output, input, pid|
  output.expect("name? ", 10)
  input.puts "Matz"
  shown, = output.expect("password? ", 10)
  puts shown # what was typed is there, too
  input.puts "secret"
  puts output.expect(/Welcome, .*\n/, 10).first # but not the password
  Process.wait(pid)
  puts "It ended with #{$?.exitstatus}."
end

# A terminal without a program: what is written to one end can be read from the other.
PTY.open do |master, slave|
  slave.puts "from the program"
  p master.gets
  master.puts "typed"
  p slave.gets
end
