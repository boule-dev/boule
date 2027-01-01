# The linker of the makefiles that mkmf writes: makes one x.so.dll of object files, which are LLVM bitcode. With --program it only looks whether a C file
# can be compiled and has all functions that it uses, for have_func and have_library.
require "rbconfig"
require "tmpdir"
require "boule/c_compiler"

program = false
output = nil
objects, libraries, directories, compile = [], [], [], []
# in the C library, or in Boule
known = %w[c m dl pthread rt util crypt resolv xnet ruby ruby-static gcc gcc_s ssp_nonshared]
until ARGV.empty?
  case a = ARGV.shift
  when "--program" then program = true
  when "-o" then output = ARGV.shift
  when "-L" then directories << ARGV.shift
  when /\A-L(.+)/ then directories << $1
  when /\A-l(.+)/ then libraries << $1
  when "-I", "-isystem", "-include", "-D", "-U" then compile << a << ARGV.shift
  # What clang says when it starts this as its linker, for a configure script
  when "-m", "-z", "-dynamic-linker", "-plugin", "-soname", "-rpath" then ARGV.shift
  when "-framework" then abort("cannot link the library #{ARGV.shift} of the system to IL")
  when %r{(?:\A|/)[SM]?crt\w+\.o\z} then nil # from the system's directories if it has them
  when /\A-Wl,/, "-shared", /\A-rdynamic/ then nil
  when /\A-/ then compile << a
  else objects << a
  end
end

C = Boule::CCompiler
def run(*command)
  text = IO.popen(command, err: [:child, :out], &:read)
  $stderr.print(text) unless text.empty?
  exit(1) unless $?.success?
end

# What an object file or an archive has: :bitcode, :machine_code or nil. An assembler file for other processors makes an object file without any code
def content(file)
  File.open(file, "rb") do |f|
    unless f.read(8) == "!<arch>\n"
      f.rewind
      return content_of(f, File.size(file))
    end
    found = nil
    while (header = f.read(60))
      size = header[48, 10].to_i
      last = f.pos + size + size % 2
      # On macOS, a long name is there before the file
      name = header.start_with?("#1/") ? f.read(header[3, 13].to_i) : ""
      size -= name.size
      unless header.start_with?("/ ", "// ", "/SYM64/", "__.SYMDEF") || name.start_with?("__.SYMDEF") # the index and the long names
        found = content_of(f, size) || found
        break if found == :bitcode
      end
      f.seek(last)
    end
    found
  end
end

def content_of(f, size)
  return if size == 0
  start = f.pos
  head = f.read([64, size].min)
  return :bitcode if head.start_with?("BC\xC0\xDE".b, "\xDE\xC0\x17\x0B".b)
  return :machine_code unless head.start_with?("\x7FELF\x02\x01".b) && head.size == 64 # 64 bits, little endian
  at, section_size, sections = head.unpack("@40Q<@58S<S<")
  f.seek(start + at)
  :machine_code if sections.times.any? do
    type, flags, length = f.read(section_size).unpack("@4L<Q<@32Q<")
    flags.anybits?(2) && type != 7 && length > 0 # what is loaded and is no note
  end
end

# As for the linker of the system. pkg-config therefore leaves out the -L of these directories, and mini_portile2 adds that of each library it compiles
directories.concat(ENV["LIBRARY_PATH"].to_s.split(File::PATH_SEPARATOR).reject(&:empty?))

machine_code = "is machine code of this system, which Boule cannot use"
(libraries - known).uniq.each do |l|
  all = directories.map { |d| "#{d}/lib#{l}.a" }.select { |f| File.exist?(f) }
  objects << (all.find { |f| content(f) != :machine_code } or abort("cannot find -l#{l}, compiled for Boule#{": #{all[0]} #{machine_code}" if all[0]}"))
end
objects.each { |f| abort("cannot link #{f}: it #{machine_code}") if File.file?(f) && !f.match?(/\.c\z/i) && content(f) == :machine_code }

# The C library of IL numbers the files, pipes and sockets of a C program itself. The numbers of the system, which these functions give or take, mean something else there
FILE_NUMBERS = /rb_(?:io_descriptor|io_open_descriptor|io_fdopen|io_wait_readable|io_wait_writable|io_make_open_file|close_before_exec|io_stdio_file|wait_for_single_fd|thread_wait_fd|thread_fd_writable|thread_fd_close|thread_fd_select|fd_select)/n
!program && objects.each do |f|
  name = File.binread(f)[FILE_NUMBERS] and abort("cannot link #{f}: #{name} is for the file numbers of the system, which only machine code can use")
end

# No signals reach IL, so timers that send one do not exist there
!program && objects.each { |f| name = File.binread(f)[/setitimer|timer_create/n] and abort("cannot link #{f}: #{name} needs signals, which only machine code gets") }

# These open a library of the system that they bring with them. Others, such as SQLite, can do without dlopen, so its name tells nothing
!program && objects.any? { |f| File.binread(f).include?("sky_load_libskylight") } and abort("cannot link skylight: only machine code can open its library")

# Some functions of the API are in C. A program that only looks for another one does without them, because compiling them takes a moment
own = %w[boule.c methods.c trace.c transcode.c profile.c scheduler.c regexp.c memory_view.c st.c include/ruby/digest.h].flat_map { |f| File.read("#{C::OWN}/#{f}").scan(/\b(?:rb|ruby|onig|onigenc)_\w+/) }
needs_own = !program || objects.any? { |o| o.match?(/\.c\z/i) && File.read(o).scan(/\b(?:rb|ruby|onig|onigenc)_\w+/).intersect?(own) }

Dir.mktmpdir("boule") do |t|
  objects = objects.map.with_index do |o, i|
    next o unless o.match?(/\.c\z/i)
    run(C.clang, *C.flags, "-I#{C.directory}/ruby", "-I#{C.directory}/ruby/arch", *compile, "-emit-llvm", "-c", o, "-o", "#{t}/#{i}.o")
    "#{t}/#{i}.o"
  end
  if needs_own
    run(C.clang, *C.flags, "-I#{C.directory}/ruby", "-I#{C.directory}/ruby/arch", "-O2", "-w", "-emit-llvm", "-c", "#{C::OWN}/boule.c", "-o", "#{t}/boule.o")
    objects.unshift("#{t}/boule.o")
  end
  musl = "#{C.directory}/musl/lib"
  rilica = "#{C.directory}/rilica"
  boule = File.dirname(C::OWN)
  strings = ->(all) { DotNet::System::Linq::Enumerable.to_array(all) }
  if program
    check = DotNet::System::Reflection::Assembly.load("Boule.CApi").get_type("Boule.CApi.ProgramCheck")
    missing = check.get_method("Missing").invoke(nil, [rilica, strings.(objects), strings.(["#{musl}/libc.a"])])
    missing.each { |name| $stderr.puts "undefined symbol: #{name}" }
    exit(1) unless missing.to_a.empty?
    File.write(output, "#!/bin/sh\necho 'It was only looked whether this can be linked' >&2\nexit 1\n") # configure wants a file
    File.chmod(0755, output)
    exit
  end
  exports = %w[boule_start boule_call_method boule_call_block boule_call_data boule_call_any] << "Init_#{File.basename(output, ".so.dll")}"
  made = "#{t}/#{File.basename(output, ".so.dll")}.so.dll"
  # Its program is a .NET assembly, so it runs in here: nobody needs the command dotnet
  arguments = [
    "compile", *objects, "#{musl}/crt1-reactor.o", "#{musl}/libc.a", "--address-model", "host", "--lto", *exports.flat_map { |e| ["--export", e] },
    *["#{boule}/Boule.CApi.dll", "#{boule}/Boule.Runtime.dll", "#{rilica}/Rilica.LinuxSyscalls.dll"].flat_map { |r| ["--reference", r] },
    "--start", "Rilica.LinuxSyscalls.LibraryStart,Rilica.LinuxSyscalls", "--import", "env=Boule.CApi.Api,Boule.CApi", "-o", made
  ]
  program_class = DotNet::System::Reflection::Assembly.load("Boule.CApi").get_type("Boule.CApi.RilicaProgram")
  status = program_class.get_method("Run").invoke(nil, [rilica, strings.(arguments)])
  exit(1) unless status == 0 && File.exist?(made)
  # Boule has the two assemblies that it needs, unless it was built without clang. Then they go to its end, so that it is one file, as mkmf expects.
  # Boule.CApi.Extension reads them
  needed = %w[Rilica.Runtime.dll Rilica.LinuxSyscalls.dll]
  unless needed.all? { |name| File.file?("#{boule}/#{name}") }
    File.open(made, "ab") do |f|
      needed.each do |name|
        bytes = File.binread("#{rilica}/#{name}")
        f.write(bytes, [bytes.bytesize].pack("q<"))
      end
      f.write([needed.size].pack("q<"), "BOULE.SO")
    end
  end
  require "fileutils"
  FileUtils.mv(made, output)
  File.chmod(0755, output)
end
