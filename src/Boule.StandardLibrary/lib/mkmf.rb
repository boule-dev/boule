# CRuby's own mkmf, which extconf.rb uses to write a makefile, with Boule's C compiler
require "rbconfig"
require "tmpdir"
require "boule/c_compiler"

problem = Boule::CCompiler.problem and abort("mkmf: Boule cannot compile C extensions here: #{problem}")
[RbConfig::CONFIG, RbConfig::MAKEFILE_CONFIG].each { |c| c.update(Boule::CCompiler.config.transform_values(&:dup)) }
RbConfig::CONFIG.each_value { |v| RbConfig.expand(v) }
Object.__send__(:remove_const, :CROSS_COMPILING) if defined?(CROSS_COMPILING)
# With IL, mkmf finds out about sizes and constants without running a program
CROSS_COMPILING = Boule::CCompiler.native? ? nil : true
# Some gems, such as stringio, only compile their C files for an engine called "ruby", and otherwise install nothing without a word. What they mean is
# one with CRuby's C API, and Boule has that. If too much of it is missing, the C files do not compile, and `gem install` says so.
Gem.path if defined?(Gem) # which is loaded late, and keeps the real name for the directories
Object.__send__(:remove_const, :RUBY_ENGINE)
RUBY_ENGINE = "ruby"
# In IL, C runs on Linux, whatever the system is
if !Boule::CCompiler.native? && !Boule::CCompiler.linux?
  Object.__send__(:remove_const, :RUBY_PLATFORM)
  RUBY_PLATFORM = "aarch64-linux"
end
if Boule::CCompiler.windows?
  ENV["MAKE"] ||= "make.exe" # `make` alone would be the make.bat of SQLite, which is for another compiler
  ENV["BOULE_LINK"] = Boule::CCompiler.link # for CCompiler.linker
  # Which means that gems start scripts such as `configure` as on Linux
  through_shell = lambda do |command, chdir|
    at = command[0].is_a?(Hash) ? 1 : 0
    file = Array(command[at])[0]
    chdir ||= command.last[:chdir] if command.last.is_a?(Hash)
    # A line that was quoted for the shell means something else to that of Windows: Shellwords puts a \ in front of each letter that is not ASCII
    next [*command[0, at], "sh", "-c", file, *command[at + 1..]] if command[at].is_a?(String) && file.match?(/[\\']/) && command[at + 1..].none?(String)
    next command unless file.is_a?(String) && (command[at].is_a?(Array) || command[at + 1..].any?(String)) && File.file?(path = File.expand_path(file, chdir || "."))
    first = File.open(path, "rb") { |f| f.gets(256) }
    next command unless first&.start_with?("#!")
    # Programs of MSYS2 look for C:/clang.exe in each directory of the PATH, and divide a list of directories at each colon. /c/clang.exe they understand
    rest = command[at + 1..].map { |x| x.is_a?(String) ? x.sub(%r{\A((?:CC|CPP|CXX|--with-[\w-]+)=)([a-z]):/}i) { "#{$1}/#{$2.downcase}/" } : x }
    # A script for another program than the shell: exec looks at the first line
    shell = first.match?(%r{\A#!\s*\S*/(?:env\s+)?(?:ba|da)?sh\b}) ? ["sh"] : ["sh", "-c", 'exec "$0" "$@"']
    [*command[0, at], *shell, file, *rest]
  end
  { Process.singleton_class => %i[spawn], Kernel.singleton_class => %i[spawn system], Kernel => %i[spawn system] }.each do |all, names|
    all.prepend(Module.new do
      names.each { |name| define_method(name) { |*command, **options| super(*through_shell.(command, options[:chdir]), **options) } }
      private(*names) if all == Kernel
    end)
  end
end
if Boule::CCompiler.native?
  # They are in RbConfig now, together with the place of Boule's headers. Alone, they would compile with the wrong ones
  %w[CC CPP CXX].each { |name| ENV.delete(name) }
else
  # These name programs that compile for this machine, and options for them. Some gems and each configure prefer them to what RbConfig says
  %w[CC CPP CXX LD AR NM RANLIB CFLAGS CPPFLAGS CXXFLAGS LDFLAGS LIBS].each { |name| ENV.delete(name) }
  # For C libraries that a gem brings along
  tools = Boule::CCompiler.tools
  tools = tools.tr("/", "\\") if Boule::CCompiler.windows?
  ENV["PATH"] = "#{tools}#{File::PATH_SEPARATOR}#{ENV["PATH"]}" if File.directory?(tools)
  ENV["LD"] = Boule::CCompiler.linker(false)&.sub(%r{\A([a-z]):/}i) { "/#{$1.downcase}/" } if Boule::CCompiler.windows? # which has no other `ld`, and configure stops without one
  # The C libraries of the system are machine code, which cannot be linked. pkg-config should not find them, only those that a gem compiles itself
  system_packages = { "PKG_CONFIG_PATH" => ENV.delete("PKG_CONFIG_PATH"), "PKG_CONFIG_LIBDIR" => ENV["PKG_CONFIG_LIBDIR"] }
  ENV["PKG_CONFIG_LIBDIR"] = "#{Boule::CCompiler.directory}/musl/lib/pkgconfig"
end
require "boule_mkmf"
if Boule::CCompiler.native?
  MakeMakefile.prepend(Module.new do
    def create_makefile(...)
      $LDFLAGS, $DLDFLAGS = [$LDFLAGS, $DLDFLAGS].map { |x| Boule::CCompiler.with_exports(x.to_s) }
      super
    end
  end)
else
  MakeMakefile.prepend(Module.new do
    # IL has the headers of aarch64, but no processor for the assembler code that this C file then has. It has plain C for others.
    def create_makefile(target, ...)
      $CPPFLAGS += " -U__aarch64__ -U__ARM_NEON" if target == "google/protobuf_c"
      super
    end
  end)
end
if Boule::CCompiler.windows?
  MakeMakefile.prepend(Module.new do
    # With /bin/sh, make starts simple commands itself. On Windows it then leaves the \ in each word that Shellwords has quoted. Another name of the shell prevents that.
    def configuration(srcdir) = super.map { |line| line.sub(%r{^SHELL = /bin/sh$}, "SHELL = /usr/bin/sh") }
  end)
end

# A gem that can do without a library, such as puma without OpenSSL, would become IL without it, and nobody would notice. So if the system has a library
# that was not found, this stops, and `gem install` goes on with machine code, or says so if there is no compiler for that.
if (other = ENV["BOULE_C_SYSTEM_LIBRARIES"])
  MakeMakefile.prepend(Module.new do
    define_method(:have_library) { |name, function = nil, *more, &b| super(name, function, *more, &b) || boule_look_for(name, function) }
    define_method(:find_library) { |name, function, *more, &b| super(name, function, *more, &b) || boule_look_for(name, function) }
    define_method(:have_framework) do |name, &b|
      super(name, &b) || (boule_stop(Array(name)[0]) if File.directory?("/System/Library/Frameworks/#{Array(name)[0]}.framework"))
    end
    define_method(:pkg_config) do |package, *options|
      super(package, *options) || (boule_stop(package) if system(system_packages, "pkg-config", "--exists", package, err: File::NULL))
    end

    private

    def boule_look_for(name, function)
      return false if %w[nsl ssp].include?(name) # parts of the C library in some systems
      function = function.to_s[/\A\w+/]
      Dir.mktmpdir("boule") do |t|
        File.write("#{t}/a.c", "#{"char #{function}();" if function} int main(void) { return #{function ? "(long)#{function} == 1" : 0}; }\n")
        found = system(*Boule::CCompiler.cc.split, "-w", "-fno-builtin", "#{t}/a.c", "-o", "#{t}/a", "-l#{name}", out: File::NULL, err: File::NULL)
        boule_stop(name) if found
      end
      false
    end

    define_method(:boule_stop) do |name|
      abort("cannot link the library #{name} of the system to IL") if other == "native"
      puts "the library #{name} of the system is left out" # nothing here can make machine code
    end
  end)
end
