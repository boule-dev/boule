# A server that runs in the background and keeps a list: reminder start, add TEXT, list or stop. Its files are in the directory REMINDER_HOME.
require "socket"

HOME = File.expand_path(ENV.fetch("REMINDER_HOME", Dir.home))
SOCKET = "#{HOME}/reminder.socket"
PID = "#{HOME}/reminder.pid"

def ask(line)
  UNIXSocket.open(SOCKET) do |server|
    server.puts line
    server.read
  end
rescue Errno::ENOENT, Errno::ECONNREFUSED
  abort "It is not running. Start it with: reminder start"
end

def serve
  abort "It is already running." if File.exist?(PID)
  # what goes wrong here still reaches the terminal
  server = UNIXServer.new(SOCKET)
  puts "It runs in the background now."

  Process.daemon # the program that was started ends here, and this goes on in "/", without the terminal

  File.write(PID, "#{$$}\n")
  trap(:TERM) { exit }
  notes = []
  loop do
    client = server.accept
    case client.gets.chomp.split(" ", 2)
    in ["add", text] then client.puts "#{notes.push(text).size}. #{text}"
    in ["list"] then client.puts notes.empty? ? "Nothing to do." : notes
    end
    client.close
  end
ensure
  File.delete(SOCKET, PID) if server && $$ == File.read(PID).to_i
end

case ARGV
in ["start"] then serve
in ["add", *words] if words.any? then puts ask("add #{words.join(" ")}")
in ["list"] then puts ask("list")
in ["stop"]
  abort "It is not running." unless File.exist?(PID)
  Process.kill(:TERM, File.read(PID).to_i)
  sleep 0.05 while File.exist?(PID)
  puts "It has stopped."
else abort "usage: reminder start | add TEXT | list | stop"
end
