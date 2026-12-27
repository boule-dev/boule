# fileutils, tmpdir, tempfile, logger, timeout, ostruct and pp: CRuby's own files, unchanged.
require "fileutils"
require "logger"
require "ostruct"
require "tempfile"
require "timeout"
require "tmpdir"

log = Logger.new($stdout, progname: "build", formatter: ->(level, _time, name, text) { "#{level} #{name}: #{text}\n" })

# a directory that is gone after the block
Dir.mktmpdir("example") do |dir|
  FileUtils.cd(dir) do
    FileUtils.mkdir_p("src/lib")
    File.write("src/lib/a.rb", "puts 1\n")
    FileUtils.cp_r("src", "copy")
    FileUtils.mv("copy/lib/a.rb", "copy/lib/b.rb")
    FileUtils.rm_rf("src", verbose: false)
    log.info { Dir.glob("**/*").sort.join(" ") }
    FileUtils.rm_r("copy", noop: true, verbose: true) # only says what it would do, on standard error
    log.warn("still there") if File.exist?("copy")
  end
end

# a file that is gone after the block
Tempfile.create(["report", ".txt"]) do |file|
  file.puts "one", "two"
  file.rewind
  log.info("#{File.extname(file.path)} with #{file.readlines.size} lines")
end

begin
  Timeout.timeout(0.05) { sleep }
rescue Timeout::Error => e
  log.error(e.message)
end

settings = OpenStruct.new(name: "example", paths: %w[lib test])
settings.level = 3
p settings.level, settings[:name], settings.respond_to?(:other)

# pp needs no require. It breaks lines that are too long, and notices what contains itself.
tree = { name: "example", files: Array.new(4) { |i| "directory/file_#{i}.rb" } }
tree[:parent] = tree
pp tree
