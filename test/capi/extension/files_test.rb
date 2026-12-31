# Uses files_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/files_test"
require "tmpdir"
require "timeout"
require "socket"
WINDOWS = RUBY_PLATFORM.include?("mingw")
T = FilesTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

Dir.mktmpdir do |d|
  Dir.chdir(d) do
    File.write("a", "one\ntwo\nthree\n")
    %w[r r+ w w+ a a+ rb wb rt].each do |m|
      File.open("m", "w") { }
      File.open("m", m) { |f| t(m) { [T.fields(f), T.same(f), T.mode(f), T.path(f)] } }
    end
    File.open("a") do |f|
      f.gets
      t { T.fields(f) }
      f.sync = true
      f.timeout = 2
      f.binmode
      t { T.fields(f) }
      t { T.check(f, true) }
      t { T.check(f, false) }
      f.close
      t { T.fields(f) }
      t { T.number(f) }
      t { T.path(f) }
      t { T.mode(f) }
      t { T.read_line(f) }
    end
    t { T.number(IO.allocate) }
    t { T.fields(IO.allocate) }
    t { T.number($stdin) }

    # writing with stdio: what Ruby wrote before comes before, and closing the IO writes the rest
    File.open("w", "w") { |f| f << "ruby "; f.flush; t { T.print(f, "c ", true) }; f << "ruby again"; f.flush; t { T.print(f, " rest", false) } }
    t { File.read("w") }
    File.open("w", "a") { |f| t { T.print(f, " more", false) } }
    t { File.read("w") }
    f = File.open("w", "w")
    t { T.print(f, "closed", false) }
    f.close
    t { File.read("w") }
    f = File.open("w", "w")
    t { T.print(f, "reopened", false) }
    t { f.close; T.print(f, "x", true) }
    # the other end of a pipe sees that it is closed
    r, w = IO.pipe
    t { T.print(w, "pipe\n", false) }
    w.close
    t { Timeout.timeout(10) { r.read } }
    r, w = IO.pipe
    w << "x\ny\n"
    w.close
    t { [T.read_line(r), T.read_line(r), T.read_line(r)] }

    # reading
    File.open("a") { |f| t { [T.read_line(f), T.read_line(f), T.read_line(f), T.read_line(f)] } }
    File.open("a") { |f| t { T.print(f, "x", true) } } # C is not told
    $stdout.sync = false
    puts "ruby first"
    $stdout.flush
    t { T.print($stdout, "then C\n", true) }
    t { T.print(STDERR, "to stderr\n", true) }
    500.times { File.open("a") { |f| T.read_line(f) } }
    t { File.open("a") { |f| f.fileno < 100 } }

    # after a reopen it is another FILE
    [-> f { f.reopen("n", "w") }, -> f { File.open("n", "w") { |g| f.reopen(g) } }].each do |change|
      f = File.open("w", "w")
      T.print(f, "one", false)
      change.(f)
      t { T.print(f, "two", false) }
      f.close
      t { [File.read("w"), File.read("n")] }
    end
    File.write("n", "other\n")
    File.open("a") { |f| t { [T.read_line(f), T.read_line(f.reopen("n"))] } }

    # a popen for both directions
    p = IO.popen("cat", "r+")
    t { [T.kind(p), T.kind(T.writer(p)), T.writer(p).equal?(p), T.writer(p).equal?(T.writer(p))] }
    p << "ruby\n"
    t { T.print(T.writer(p), "c\n", false) }
    w = T.writer(p)
    t { p.close_write; [w.closed?, T.writer(p).equal?(p)] }
    t { p.read }
    t { p.close }
    p = IO.popen("cat > together", "r+")
    p.sync = false
    pid = p.pid
    t do
      p << "ruby "
      T.writer(p) << "c "
      p << "again "
      T.writer(p) << "c"
      T.writer(p).close # the end of cat's input
      Process.wait(pid)
      [File.read("together"), (p.write("x") rescue $!.class)]
    end
    # it keeps the pipe open
    writers = Array.new(20) { T.writer(IO.popen("cat > lost", "r+")) }
    3.times { GC.start }
    files = Array.new(100) { |i| File.open("other#{i}", "w") }
    writers.each { |x| x.syswrite("lost") rescue 0 }
    t { files.count { |x| File.size(x.path) > 0 } }
    files.each(&:close)
    t { [IO.popen("true"), IO.popen("true", "w")].map { |x| T.kind(x) } }
    t { UNIXSocket.pair.map { |x| T.kind(x) } }
    t { File.open("a") { |f| T.writer(f).equal?(f) } }

    # what C keeps
    T.keep(f = File.open("a"))
    200.times { T.path(File.open("n")) }
    GC.start
    t { a = T.kept_fields; [a[0].equal?(f), *a[1..]] }
    f.close
    t { T.kept_fields[2] }
    t { T.closed_meanwhile(File.open("a")) }
    t { f = File.open("/dev/full", "w"); T.print(f, "x", false); f.close } if File.exist?("/dev/full")

    t { T.cloexec("a") } unless RUBY_PLATFORM.include?("mingw") # CRuby ends there

    # files that C opens
    class Port < IO; attr_accessor :name; end
    [[Port, "a", File::RDONLY], [File, "a", File::RDONLY], [IO, "made", File::RDWR | File::CREAT], [Port, "made", File::WRONLY | File::APPEND]].each do |c, path, flags|
      t([c, path, flags]) do
        x = T.make(c, path, flags)
        x.write("text\nmore\n") unless flags == File::RDONLY
        x.rewind if flags & File::RDWR != 0
        r = [x.class, x.sync, x.closed?, (x.gets if flags & File::WRONLY == 0), (x.read(3) if flags & File::WRONLY == 0), T.number(x), T.fields(x)[0, 2], x.to_io.equal?(x)]
        x.close
        [*r, x.closed?, (x.read rescue $!.message)]
      end
    end
    t { x = T.make(Port, "a", File::RDONLY); T.make(Port, "missing", File::RDONLY) }
    # one that nobody uses is closed when it is freed, so that who reads from a pipe learns of its end
    WINDOWS || t(:freed) do
      r, w = IO.pipe
      Thread.new { 20.times { T.make(IO, "/dev/fd/#{w.fileno}", File::WRONLY) }; nil }.join
      w.close
      at_end = 100.times.any? { GC.start; Array.new(1000) { "x" * 100 }; sleep 0.01; r.read_nonblock(1, exception: false).nil? }
      r.close
      at_end
    end
    t { x = T.make_nothing; (x.read rescue $!.class) }
    t { T.check_uninitialized }
    t { x = T.fdopen_of("a", File::RDONLY, nil); r = [x.class, x.read, x.path]; x.close; r }
    t { x = T.fdopen_of("a", File::RDONLY, "some name"); r = [x.class, x.gets, x.path]; x.close; r }
    t { x = T.fdopen_of("a", File::RDONLY, "-"); r = [x.class, x.gets, x.path]; x.close; r }
    t { x = T.fdopen_of("made", File::WRONLY | File::TRUNC, nil); x.write("new"); x.close; File.read("made") }
    t { T.stdio("a") }
    unless RUBY_PLATFORM.include?("mingw")
      t { r, w = IO.pipe; Thread.new { sleep 0.05; w.write("ab") }; T.wait_read(r) }
      t { r, w = IO.pipe; T.wait_write(w) }
      t { T.wait_closed }
      t { File.open("a") { |f| [false, true].map { |x| T.before_exec(f, x) } } }
    end
    t { File.open("a") { |f| [T.pending(f), f.gets, T.pending(f), f.read, T.pending(f)] } }
    t { T.finalize(File.open("a")) }

    t { T.threads }
    t { Thread.new { T.threads }.value }
  end
end rescue RUBY_PLATFORM.include?("mingw") || raise # files are still open, which Windows does not delete
