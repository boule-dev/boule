# The linker of the makefiles that mkmf writes: makes one x.so.dll of object files, which are LLVM bitcode. With --program it only looks whether a C file
# can be compiled and has all functions that it uses, for have_func and have_library.
require "rbconfig"
require "tmpdir"
require "boule/c_compiler"

program = false
output = nil
objects, libraries, directories, compile = [], [], [], []
# in the C library, or in Boule
known = %w[c m dl pthread rt util crypt resolv xnet ruby ruby-static gcc gcc_s]
until ARGV.empty?
  case a = ARGV.shift
  when "--program" then program = true
  when "-o" then output = ARGV.shift
  when "-L" then directories << ARGV.shift
  when /\A-L(.+)/ then directories << $1
  when /\A-l(.+)/ then libraries << $1
  when "-I", "-isystem", "-include", "-D", "-U" then compile << a << ARGV.shift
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

(libraries - known).each do |l|
  found = directories.map { |d| "#{d}/lib#{l}.a" }.find { |f| File.exist?(f) } or abort("cannot find -l#{l}, compiled to bitcode")
  objects << found
end

# Some functions of the API are in C. A program that only looks for another one does without them, because compiling them takes a moment
own = File.read("#{C::OWN}/boule.c").scan(/\brb_\w+/)
needs_own = !program || objects.any? { |o| o.match?(/\.c\z/i) && File.read(o).scan(/\brb_\w+/).intersect?(own) }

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
  exports = program ? %w[main] : %w[boule_start boule_call_method boule_call_block boule_call_data boule_call_any] << "Init_#{File.basename(output, ".so.dll")}"
  made = "#{t}/#{File.basename(output, ".so.dll")}.so.dll"
  # Its program is a .NET assembly, so it runs in here: nobody needs the command dotnet
  arguments = [
    "compile", *objects, "#{musl}/crt1-reactor.o", "#{musl}/libc.a", "--address-model", "host",
    *("--lto" unless program), *exports.flat_map { |e| ["--export", e] },
    *["#{boule}/Boule.CApi.dll", "#{boule}/Boule.Runtime.dll", "#{rilica}/Rilica.LinuxSyscalls.dll"].flat_map { |r| ["--reference", r] },
    "--start", "Rilica.LinuxSyscalls.LibraryStart,Rilica.LinuxSyscalls", "--import", "env=Boule.CApi.Api,Boule.CApi", "-o", made
  ]
  program_class = DotNet::System::Reflection::Assembly.load("Boule.CApi").get_type("Boule.CApi.RilicaProgram")
  status = program_class.get_method("Run").invoke(nil, [rilica, DotNet::System::Linq::Enumerable.to_array(arguments)])
  exit(1) unless status == 0 && File.exist?(made)
  unless program
    # The two assemblies that it needs go to its end, so that it is one file, as mkmf expects. Boule.CApi.Extension reads them
    File.open(made, "ab") do |f|
      %w[Rilica.Runtime.dll Rilica.LinuxSyscalls.dll].each do |name|
        needed = File.binread("#{rilica}/#{name}")
        f.write(needed, [needed.bytesize].pack("q<"))
      end
      f.write([2].pack("q<"), "BOULE.SO")
    end
  end
  require "fileutils"
  FileUtils.mv(made, output)
  File.chmod(0755, output)
end
