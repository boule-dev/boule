# What the system knows about files: size, times, permissions, links. And copying them.
require "find"

root = File.join(ENV.fetch("TMPDIR", "/tmp"), "boule-example-#{rand(1 << 60)}")
Dir.mkdir(root)

begin
  report, copy, link = %w[report.txt copy.txt latest].map { |name| File.join(root, name) }
  File.write(report, "tea 3\nmilk 2\n")
  File.utime(Time.utc(2026, 1, 1), Time.utc(2026, 1, 2, 3, 4, 5), report)
  File.chmod(0640, report)
  File.symlink("report.txt", link)

  status = File.stat(report)
  puts "#{status.ftype}, #{status.size} bytes, mode #{status.mode.to_s(8)}, changed #{status.mtime.utc}"
  p status.readable?, status.world_readable?

  # stat follows a link, lstat looks at the link itself
  p File.stat(link).ftype, File.lstat(link).ftype
  p File.identical?(link, report), File.realpath(link) == File.realpath(report)

  # copy, all of it or a part
  p IO.copy_stream(report, copy), File.read(copy)
  p IO.copy_stream(report, copy, 4, 6), File.read(copy)

  # the newest file: File::Stat objects compare by time
  puts File.basename([report, copy].max_by { |path| File.stat(path) })

  Find.find(root) { |path| puts "#{File.lstat(path).ftype}: #{path.delete_prefix(root)}" }

  begin
    File.stat(File.join(root, "none"))
  rescue Errno::ENOENT => e
    puts e.class
  end
ensure
  Dir.children(root).each { |name| File.delete(File.join(root, name)) }
  Dir.rmdir(root)
end
