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
if Boule::CCompiler.native?
  # They are in RbConfig now, together with the place of Boule's headers. Alone, they would compile with the wrong ones
  %w[CC CPP CXX].each { |name| ENV.delete(name) }
else
  # These name programs that compile for this machine, and options for them. Some gems and each configure prefer them to what RbConfig says
  %w[CC CPP CXX LD AR NM RANLIB CFLAGS CPPFLAGS CXXFLAGS LDFLAGS LIBS].each { |name| ENV.delete(name) }
  # The C libraries of the system are machine code, which cannot be linked. pkg-config should not find them, only those that a gem compiles itself
  system_packages = { "PKG_CONFIG_PATH" => ENV.delete("PKG_CONFIG_PATH"), "PKG_CONFIG_LIBDIR" => ENV["PKG_CONFIG_LIBDIR"] }
  ENV["PKG_CONFIG_LIBDIR"] = "#{Boule::CCompiler.directory}/musl/lib/pkgconfig"
end
require "boule_mkmf"

# A gem that can do without a library, such as puma without OpenSSL, would become IL without it, and nobody would notice. So if the system has a library
# that was not found, this stops, and `gem install` goes on with machine code, or says so if there is no compiler for that.
if (other = ENV["BOULE_C_SYSTEM_LIBRARIES"])
  MakeMakefile.prepend(Module.new do
    define_method(:have_library) { |name, function = nil, *more, &b| super(name, function, *more, &b) || boule_look_for(name, function) }
    define_method(:find_library) { |name, function, *more, &b| super(name, function, *more, &b) || boule_look_for(name, function) }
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
