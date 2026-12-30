# What turns the C files of a gem into a DLL that Boule can load: clang, which has to be installed, and a directory with Rilica, the C library musl
# and the headers of CRuby. The directory is downloaded the first time that a gem needs it. eng/build-c-compiler.sh makes it.
# That gives IL. Gems with C++ or libraries of the system cannot become IL. The compiler of the system makes them machine code, with the same headers.
module Boule
  module CCompiler
    # Extensions carry the two assemblies of Rilica that they need, and in a program the first one's are used for all. So a new version may only change
    # them in ways that extensions made with an older one can live with, and the other way round. If not, give the assemblies other names.
    VERSION = "1"
    CLANG = 22 # the newest version whose bitcode the LLVM of Rilica can read
    GLIBC = "2.38" # the oldest that libLLVM and the libraries next to it work with
    STDCXX = "3.4.32" # the version of libstdc++ that they need: GLIBCXX_3.4.32, of GCC 13.2. It is that of the system, which .NET needs as well
    STDCXX_SYMBOL = "_ZSt21ios_base_library_initv" # which is new in it
    ODD = /[^[:word:]\/.+@%,:~-]/ # what a path in a makefile cannot have
    SUMS = { # of the archives, by the platform
      "x86_64-linux" => "32a84e27e5abd33d816804c2d6f9d2dd890edb1aa8e0925a018e8fc478b2efa9",
      "aarch64-linux" => "edd3b0d7a17b4023122be0fe561613012438b45da8aad22e4ec8ab2b473cfe3d"
    }

    class Error < StandardError; end

    # The part of CRuby's API and the headers that belong to this version of Boule
    OWN = File.join(File.dirname(RbConfig::CONFIG["rubylibdir"]), "capi")
    # Rilica and the C files behind the API are for this machine, whatever the C program runs on: C sees 64-bit Linux with musl everywhere
    TARGET = "aarch64-unknown-linux-musl"

    LOCK = Mutex.new # Bundler installs several gems at once

    module_function

    def clang = ENV["BOULE_CLANG"] || "clang"

    def given = ENV["BOULE_C_COMPILER"].then { |x| x unless x.to_s.empty? }

    def directory
      given || downloaded
    end

    def downloaded
      data = ENV["XDG_DATA_HOME"].to_s
      data = File.join(Dir.home, ".local", "share") if data.empty?
      File.join(data, "boule", "c-compiler", "#{VERSION}-#{RbConfig::CONFIG["arch"]}")
    end

    # What extensions become: "il" and, if that fails, "native", which is machine code. BOULE_C_EXTENSIONS allows only one of them.
    def kinds
      only = ENV["BOULE_C_EXTENSIONS"].to_s
      only.empty? ? %w[il native] : [only]
    end

    def native? = kinds.first == "native"

    # Why it cannot compile, or nil. Downloads what is missing.
    def problem(kind = kinds.first)
      case kind
      when "il" then il_problem
      when "native" then native_problem
      when "library" then system_problem
      else "BOULE_C_EXTENSIONS is #{kind}, and has to be il or native"
      end
    rescue Error => e
      e.message
    end

    def native_problem
      return "machine code can only be made on Linux so far" unless RbConfig::CONFIG["host_os"].include?("linux")
      system_problem || odd_path(directory, OWN, RbConfig.ruby) || LOCK.synchronize { download unless complete? }
    end

    # For a C library that knows nothing about Ruby, on any system
    def system_problem
      return "#{cc} is not installed" unless output(*cc.split, "--version")
      "#{make} is not installed" unless output(*make.split, "--version")
    end

    def cc = ENV["CC"].then { |x| x.to_s.strip.empty? ? "cc" : x }

    def cxx = ENV["CXX"].then { |x| x.to_s.strip.empty? ? "c++" : x }

    def make = ENV["MAKE"] || ENV["make"] || "make" # as in RubyGems

    def il_problem
      return "that does not work on Alpine Linux and others with musl yet" if RUBY_PLATFORM.include?("musl")
      version = output(clang, "--version")&.[](/version (\d+)/, 1)
      return "clang is not installed" unless version
      return "clang #{version} is too new, the newest that works is #{CLANG}. BOULE_CLANG can name another one" if version.to_i > CLANG
      return "#{make} is not installed" unless output(*make.split, "--version")
      glibc = output("getconf", "GNU_LIBC_VERSION")&.[](/[\d.]+/)
      return "it needs Linux with glibc #{GLIBC} or newer#{", and this is #{glibc}" if glibc}" unless glibc && Gem::Version.new(glibc) >= Gem::Version.new(GLIBC)
      return "it needs the libstdc++ of GCC 13.2 or newer, with GLIBCXX_#{STDCXX}, and the one of this system is older" unless new_stdcxx?
      odd_path(clang, directory, OWN, RbConfig.ruby) || LOCK.synchronize { download unless complete? }
    end

    # Makefiles, and mkmf with them, cannot cope with spaces and the like
    def odd_path(*paths)
      odd = paths.find { |x| x.match?(ODD) }
      # The gems of the user are in XDG_DATA_HOME, too, so the one that was installed now is not there afterwards
      other = ". Set XDG_DATA_HOME to another place for good, and install the gem again" if odd == directory && !given
      "a makefile cannot have the path #{odd}#{other}" if odd
    end

    def new_stdcxx?
      require "ffi" # not fiddle, which a Gemfile has to name
      !FFI::DynamicLibrary.open("libstdc++.so.6", FFI::DynamicLibrary::RTLD_LAZY).find_symbol(STDCXX_SYMBOL).nil?
    rescue LoadError
      false
    end

    def complete? = File.file?("#{directory}/rilica/rilica.dll")

    def output(*command)
      text = IO.popen(command, err: File::NULL, &:read)
      text if $?.success?
    rescue SystemCallError
      nil
    end

    def download
      raise Error, "BOULE_C_COMPILER is no C compiler for Boule: #{given}" if given
      require "digest"
      require "fileutils"
      require "tmpdir"
      raise Error, "tar is not installed" unless output("tar", "--version")
      platform = RbConfig::CONFIG["arch"]
      sum = SUMS[platform] or raise Error, "there is no C compiler for #{platform} to download yet"
      place = ENV["BOULE_C_COMPILER_URL"] || "https://github.com/boule-dev/c-compiler/releases/download/#{VERSION}"
      url = "#{place}/c-compiler-#{VERSION}-#{platform}.tar.gz"
      archive = fetch(url)
      raise Error, "#{url} is damaged" unless Digest::SHA256.hexdigest(archive) == sum
      parent = File.dirname(directory)
      begin
        FileUtils.mkdir_p(parent)
        # from downloads that were killed
        Dir.glob("#{parent}/new*").each { |x| FileUtils.rm_rf(x) if File.mtime(x) < Time.now - 3600 }
        Dir.mktmpdir("new", parent) do |t|
          File.binwrite(file = File.join(t, "archive.tar.gz"), archive)
          Dir.mkdir(to = File.join(t, "files"))
          system("tar", "-xzf", file, "-C", to) or raise Error, "the C compiler cannot be unpacked in #{parent}"
          File.rename(to, directory)
        end
        nil
      rescue SystemCallError => e
        raise Error, "the C compiler cannot be written to #{directory}: #{e.message}" unless complete? # else another process was faster
      end
    end

    def fetch(url)
      require "net/http"
      require "open-uri"
      $stderr.puts "Downloading #{url}"
      URI.open(url, "rb", &:read)
    rescue StandardError => e # there are many ways in which a network fails
      raise Error, "#{url} cannot be downloaded: #{e.message}"
    end

    def flags
      resources = `#{clang} -print-resource-dir`.chomp
      ["--target=#{TARGET}", "-fno-pic", "-nostdinc", "-isystem", "#{resources}/include", "-isystem", "#{directory}/musl/include", "-I#{OWN}/include"]
    end

    # A program that clang starts to link, for the `configure` of C libraries that gems bring along. Such a script only looks which functions there are,
    # and cannot run what it has linked, as when it compiles for another machine. Returns nil if there is no place for it.
    def linker
      text = "#!/bin/sh\nexec #{link} --program \"$@\"\n"
      require "digest"
      place = File.join(File.dirname(downloaded), "ld-#{Digest::SHA256.hexdigest(text)[0, 16]}")
      return if place.match?(ODD) # as with BOULE_C_COMPILER, when nothing else is there
      unless File.executable?(place)
        require "fileutils"
        FileUtils.mkdir_p(File.dirname(place))
        File.write(made = "#{place}.#{$$}", text)
        File.chmod(0755, made)
        File.rename(made, place)
      end
      place
    rescue SystemCallError
      nil
    end

    def link = "#{RbConfig.ruby} --disable-gems #{File.join(__dir__, "link_extension.rb")}"

    # Boule's part of an extension that is machine code: what it calls instead of a library of CRuby. It is linked into each, and into the programs that
    # have_func and the like try. Makes the file in the current directory, where the makefile will be.
    def compile_api
      file = File.join(Dir.pwd, "boule_api.o")
      sources = %w[boule native native_api].map { |x| "#{OWN}/#{x}.c" }
      command = [*cc.split, "-r", "-nostdlib", "-fPIC", "-O2", "-w", "-DBOULE_NATIVE", *include_options, *sources, "-o", file]
      system(*command) or raise Error, "#{cc} cannot compile Boule's part of an extension"
      file
    end

    def include_options = ["-I#{OWN}/include", "-I#{directory}/ruby", "-I#{directory}/ruby/arch"]

    # The settings of rbconfig.rb that mkmf needs
    def config = common_config.merge(native? ? native_config(compile_api) : il_config)

    # mkmf puts all other options after CRuby's headers, but Boule's have to come first: the macros of CRuby read objects that are not there. So they are in CC.
    def native_config(api)
      require "shellwords"
      api = Shellwords.escape(api)
      own = "-I#{OWN}/include"
      {
        "CC" => "#{cc} #{own}", "CXX" => "#{cxx} #{own}", "CPP" => "#{cc} #{own} -E",
        "host" => RbConfig::CONFIG["arch"], "host_alias" => "",
        "LDSHARED" => "$(CC) -shared #{api}", "LDSHAREDXX" => "$(CXX) -shared #{api}",
        "TRY_LINK" => "$(CC) -o conftest $(INCFLAGS) $(CPPFLAGS) $(CFLAGS) $(src) #{api} $(LIBPATH) $(LDFLAGS) $(ARCH_FLAG) $(LOCAL_LIBS) $(LIBS)",
        "CCDLFLAGS" => "-fPIC",
        "CFLAGS" => "$(CCDLFLAGS) $(cflags)",
        "CXXFLAGS" => "$(CCDLFLAGS) $(cxxflags)",
        "cxxflags" => "$(optflags) $(debugflags) $(warnflags)",
        "LIBS" => "-lm -lpthread -ldl", # as CRuby's own, some extensions rely on them
        "DLDFLAGS" => "-Wl,-Bsymbolic -Wl,-z,defs", # what is missing is found now, and not when a program runs
        "LIBPATHFLAG" => " -L%1$-s",
        "RPATHFLAG" => " -Wl,-rpath,%1$-s"
      }
    end

    # The makefile compiles with clang to bitcode, and link_extension.rb does the rest.
    def il_config
      ld = linker
      {
        "CC" => [clang, *flags, "-flto", *(["-Wno-unused-command-line-argument", "--ld-path=#{ld}"] if ld)].join(" "), # bitcode. With -emit-llvm the file would be x.bc, but mkmf looks for x.o
        "host" => TARGET, "host_alias" => TARGET, # for configure
        "host_cpu" => TARGET[/\w+/], "target_cpu" => TARGET[/\w+/], # as the C files see it
        "CXX" => "false", # C++ needs a library that is not there
        "CPP" => [clang, *flags, "-E"].join(" "),
        "LDSHARED" => link,
        "TRY_LINK" => "#{link} --program -o conftest $(INCFLAGS) $(CPPFLAGS) $(CFLAGS) $(src) $(LIBPATH) $(LDFLAGS) $(LOCAL_LIBS) $(LIBS)"
      }
    end

    def common_config
      {
        "GCC" => "yes",
        "OUTFLAG" => "-o ",
        "COUTFLAG" => "-o ",
        "CSRCFLAG" => "",
        "CPPOUTFILE" => "-o conftest.i",
        "CFLAGS" => "$(cflags)",
        "cflags" => "$(optflags) $(debugflags) $(warnflags)",
        "optflags" => "-O2",
        "debugflags" => "",
        "warnflags" => "-w",
        "CPPFLAGS" => "$(DEFS) $(cppflags)",
        "DEFS" => "",
        "INCFLAGS" => "",
        "LIBS" => "",
        "DLDLIBS" => "",
        "LDFLAGS" => "",
        "DLDFLAGS" => "",
        "ARCH_FLAG" => "",
        "LIBRUBY" => "",
        "LIBRUBY_A" => "",
        "LIBRUBYARG" => "",
        "LIBRUBYARG_SHARED" => "",
        "LIBRUBYARG_STATIC" => "",
        "LIBEXT" => "a",
        "OBJEXT" => "o",
        "DLEXT" => "so.dll",
        "EXEEXT" => "",
        "AR" => "ar",
        "RM" => "rm -f",
        "RMALL" => "rm -fr",
        "RMDIRS" => "rmdir --ignore-fail-on-non-empty -p",
        "MAKEDIRS" => "mkdir -p",
        "INSTALL" => "install -c",
        "CP" => "cp",
        "NULLCMD" => ":",
        "ECHO1" => "@:",
        "prefix" => File.dirname(RbConfig::CONFIG["bindir"]),
        "exec_prefix" => "$(prefix)",
        "rubyhdrdir" => "#{directory}/ruby",
        "rubyarchhdrdir" => "#{directory}/ruby/arch",
        "archdir" => RbConfig::CONFIG["rubylibdir"],
        "rubyarchdir" => RbConfig::CONFIG["rubylibdir"],
        "sitedir" => RbConfig::CONFIG["sitelibdir"],
        "sitearchdir" => RbConfig::CONFIG["sitelibdir"],
        "vendorarchdir" => RbConfig::CONFIG["vendorlibdir"],
        "configure_args" => "",
        "topdir" => RbConfig::CONFIG["rubylibdir"],
        "RUBY_SO_NAME" => "ruby"
      }
    end
  end
end
