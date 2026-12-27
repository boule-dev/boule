# Pipes between threads: IO.pipe, IO.select, reading without waiting, and catching what is printed.
reader, writer = IO.pipe
worker = Thread.new do
  while job = reader.gets(chomp: true)
    puts "working on #{job}"
  end
  puts "no more work"
end
writer.puts "tea", "bread"
writer.close # the reader sees the end
worker.join

# wait for whichever has something to say
fast, fast_in = IO.pipe
slow, slow_in = IO.pipe
Thread.new { sleep 0.2; slow_in.puts "slow"; slow_in.close }
Thread.new { fast_in.puts "fast"; fast_in.close }
open = [fast, slow]
until open.empty?
  ready, = IO.select(open, nil, nil, 5)
  ready.each do |io|
    line = io.gets
    line ? puts(line) : open.delete(io).close
  end
end

# do not wait at all, or not for long
reader, writer = IO.pipe
p reader.read_nonblock(100, exception: false)
begin
  reader.read_nonblock(100)
rescue IO::WaitReadable
  puts "nothing yet"
end
p reader.wait_readable(0.01)
reader.timeout = 0.01
begin
  reader.gets
rescue IO::TimeoutError => e
  puts e.message
end

# standard output goes into the pipe for a while
screen = $stdout.dup
$stdout.reopen(writer)
puts "not on the screen"
$stdout.reopen(screen)
writer.close
puts "caught: #{reader.read}"
