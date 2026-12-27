# Running other programs: system, `command`, spawn, IO.popen and Open3.
system("echo", "no shell here: $HOME *")
puts "today is #{`echo a good day`}"
puts "false gave #{system("false").inspect}, with status #{$?.exitstatus}"

begin
  system("ls-of-nothing", exception: true)
rescue Errno::ENOENT => e
  puts e.message
end

# in the background, with its own environment, directory and output
reader, writer = IO.pipe
pid = spawn({ "NAME" => "Boule" }, "echo $NAME in $(pwd); echo oops >&2", chdir: "/usr", out: writer, err: [:child, :out])
writer.close
Process.wait(pid)
puts reader.read, $?.success?

# talking to a program
IO.popen("tr a-z A-Z", "r+") do |tr|
  tr.puts "louder"
  tr.close_write
  puts tr.read
end

# several at once: each thread has a $? of its own
puts [3, 1, 2].map { |n| Thread.new { `sleep 0.0#{n}; exit #{n}`; $?.exitstatus } }.map(&:value).inspect

require "open3"
out, err, status = Open3.capture3("sort; echo done >&2", stdin_data: "b\na\n")
p out, err, status.exitstatus
puts Open3.pipeline_r("printf '3\\n1\\n2\\n'", "sort", "head -n 2") { |last, _| last.read }

# this program becomes another one
$stdout.flush
exec("echo", "bye")
