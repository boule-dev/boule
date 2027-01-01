# What turns the C files of a gem into a DLL that Boule can load: clang, which has to be installed, and a directory with Rilica, the C library musl
# and the headers of CRuby. The directory is downloaded the first time that a gem needs it. eng/build-c-compiler.sh makes it.
# That gives IL. Gems with C++ or libraries of the system cannot become IL. The compiler of the system makes them machine code, with the same headers.
module Boule
  module CCompiler
    # Extensions use two assemblies of Rilica, those that this Boule was built with. So a new version may only change them in ways that extensions made with
    # an older one can live with: "Rilica's two assemblies" in docs/architecture.md.
    VERSION = "1"
    CLANG = 22 # the newest version whose bitcode the LLVM of Rilica can read
    GLIBC = "2.38" # the oldest that libLLVM and the libraries next to it work with
    STDCXX = "3.4.32" # the version of libstdc++ that they need: GLIBCXX_3.4.32, of GCC 13.2. It is that of the system, which .NET needs as well
    STDCXX_SYMBOL = "_ZSt21ios_base_library_initv" # which is new in it
    ODD = /[^[:word:]\/.+@%,:~-]/ # what a path in a makefile cannot have
    SUMS = { # of the archives, by the platform
      "x86_64-linux" => "32a84e27e5abd33d816804c2d6f9d2dd890edb1aa8e0925a018e8fc478b2efa9",
      "aarch64-linux" => "edd3b0d7a17b4023122be0fe561613012438b45da8aad22e4ec8ab2b473cfe3d",
      "arm64-darwin" => "c9dbff145f9147fabad2932a6510506e01a75e1df0be65ae386d5cee159481cf",
      "x64-mingw-ucrt" => "89a7ce33d091080780c1fd2d27e8e44a0b82c6abb524a2a725dac037716cb54e",
      "x86_64-linux-musl" => "332d55ed6e100e8d6463ddfcda77c6a9c93713eaabddd8961f47cc4a9d06aefa",
      "aarch64-linux-musl" => "834cdc60d4aa6cf3b98ca39a1a6511fdd492357cb1caf5f01ac139cdaf033bd5"
    }

    class Error < StandardError; end

    # The part of CRuby's API and the headers that belong to this version of Boule
    OWN = File.join(File.dirname(RbConfig::CONFIG["rubylibdir"]), "capi")
    # Rilica and the C files behind the API are for this machine, whatever the C program runs on: C sees 64-bit Linux with musl everywhere
    TARGET = "aarch64-unknown-linux-musl"

    LOCK = Mutex.new # Bundler installs several gems at once

    module_function

    # The archive for Windows has one: nobody has it there already, and that of MSYS2 is too new and takes 1 GB. Alpine Linux has several versions, and
    # from 3.25 on the one called clang is too new.
    def clang = ENV["BOULE_CLANG"] || (windows? ? "#{directory}/clang/bin/clang.exe" : musl? && find("clang-#{CLANG}") ? "clang-#{CLANG}" : "clang")

    # Version 3.23 has no such package, but its clang is older
    def alpine_clang = File.exist?("/etc/alpine-release") && Gem::Version.new(File.read("/etc/alpine-release")[/\A[\d.]+/]) < Gem::Version.new("3.24") ? "clang" : "clang#{CLANG}"

    def given = ENV["BOULE_C_COMPILER"].then { |x| x unless x.to_s.empty? }

    def directory
      given || downloaded
    end

    def downloaded
      data = ENV["XDG_DATA_HOME"].to_s
      data = File.join(Dir.home, ".local", "share") if data.empty?
      File.join(data, "boule", "c-compiler", "#{VERSION}-#{platform}")
    end

    # What extensions become: "il" and, if that fails, "native", which is machine code. BOULE_C_EXTENSIONS allows only one of them.
    def kinds
      only = ENV["BOULE_C_EXTENSIONS"].to_s
      only.empty? ? %w[il native] : [only]
    end

    def native? = kinds.first == "native"

    # Without the version of macOS
    def platform = RbConfig::CONFIG["arch"].sub(/(-darwin)\d+\z/, "\\1")

    HOST_OS = RbConfig::CONFIG["host_os"].dup # mkmf.rb changes it

    def macos? = HOST_OS.start_with?("darwin")

    def linux? = HOST_OS.start_with?("linux")

    def windows? = HOST_OS.start_with?("mingw")

    # Alpine Linux, which has no glibc
    def musl? = HOST_OS.end_with?("musl")

    # On Windows, makefiles need a shell and the programs of Unix. MSYS2 has them, as for CRuby. This finds it without changing PATH for good.
    # Its programs have to be the first: there may be a make of MinGW, a sh of Git or a gcc of something else in PATH, and those do not work together.
    def use_msys2(kind)
      return unless windows?
      place = msys2&.tr("/", "\\") or return
      tools, ucrt = "#{place}\\usr\\bin", "#{place}\\ucrt64\\bin"
      first = kind == "native" ? [ucrt, tools] : [tools] # MSYS2 may also have a gcc that makes programs for itself
      rest = ENV["PATH"].split(";") - first
      rest << ucrt unless first.include?(ucrt) || rest.include?(ucrt)
      ENV["PATH"] = [*first, *rest].join(";")
    end

    # Where its installer puts it, alone or with RubyInstaller
    def msys2
      drive = ENV["SystemDrive"] || "C:"
      [*ENV["MSYS2_PATH"]&.tr("\\", "/"), "#{drive}/msys64", *Dir.glob("#{drive}/Ruby*/msys64")].find { |x| File.exist?("#{x}/usr/bin/pacman.exe") }
    end

    # Why it cannot compile, or nil. Downloads what is missing.
    def problem(kind = kinds.first)
      use_msys2(kind)
      case kind
      when "il" then il_problem
      when "native" then native_problem
      when "library" then system_problem
      else "BOULE_C_EXTENSIONS is #{kind}, and has to be il or native"
      end
    rescue Error => e
      e.message
    end

    # Nobody should install programs only to be told this afterwards
    def unsupported
      "there is no C compiler for #{platform} to download yet" unless complete? || given || SUMS[platform]
    end

    def native_problem
      unsupported || missing_programs(cc, make, *("sh" if windows?), *archiver) || odd_path(directory, OWN, RbConfig.ruby) || LOCK.synchronize { download unless complete? }
    end

    # For a C library that knows nothing about Ruby, on any system
    def system_problem
      missing_programs(cc, make)
    end

    # Says all at once, and how to get them
    def missing_programs(*commands)
      missing = commands.reject { |x| installed?(x) }
      return if missing.empty?
      names = missing.size == 1 ? missing[0] : "#{missing[0..-2].join(", ")} and #{missing[-1]}"
      "#{names} #{missing.size == 1 ? "is" : "are"} not installed#{how_to_install(*missing)}"
    end

    def installed?(command)
      program, *more = command == clang ? [command] : command.split # as they are used below
      # On a Mac without the command line tools, these files only ask in a window whether to install them
      return false if macos? && !program.include?("/") && !output("xcode-select", "-p") && find(program)&.start_with?("/usr/bin/") && program != "tar"
      !output(program, *more, "--version").nil?
    end

    def find(program)
      program += ".exe" if windows?
      ENV["PATH"].to_s.split(File::PATH_SEPARATOR).map { |x| File.join(x, program) }.find { |x| File.executable?(x) }
    end

    # The packages by the program that installs them, of the first that is there
    PACKAGES = {
      "apt-get" => ["sudo apt-get install", { "cc" => "gcc libc6-dev", "c++" => "g++", "xz" => "xz-utils", "tclsh" => "tcl", "libclang" => "libclang-dev" }],
      "dnf" => ["sudo dnf install", { "cc" => "gcc", "c++" => "gcc-c++", "tclsh" => "tcl", "pkg-config" => "pkgconf-pkg-config", "libclang" => "clang-libs" }],
      "zypper" => ["sudo zypper install", { "cc" => "gcc", "c++" => "gcc-c++", "tclsh" => "tcl", "libclang" => "clang-devel" }],
      "pacman" => ["sudo pacman -S", { "cc" => "gcc", "c++" => "gcc", "tclsh" => "tcl", "pkg-config" => "pkgconf", "libclang" => "clang" }],
      "apk" => ["apk add", { "cc" => "gcc musl-dev", "c++" => "g++", "tclsh" => "tcl", "pkg-config" => "pkgconf" }]
    }

    # In brackets, for the end of a message. Nothing if it is not known, as for a name that the user has given
    def how_to_install(*programs)
      return unless (programs - %w[clang libclang make sh cc c++ tar xz patch tclsh pkg-config]).empty?
      return from_msys2(programs) if windows?
      command =
        if macos?
          brew = programs & %w[xz pkg-config]
          brew.empty? ? "xcode-select --install" : "brew install #{brew.join(" ")}"
        else
          _, (install, names) = PACKAGES.find { |x, _| find(x) }
          names = { "clang" => alpine_clang, "libclang" => "#{alpine_clang}-dev", **names } if install == "apk add"
          "#{install} #{programs.map { |x| names[x] || x }.join(" ")}" if install
        end
      " (`#{command}` installs #{programs.size == 1 ? "it" : "them"})" if command
    end

    MSYS2_PACKAGES = { "sh" => "bash", "tclsh" => "tcl", "pkg-config" => "mingw-w64-ucrt-x86_64-pkgconf", "cc" => "mingw-w64-ucrt-x86_64-gcc", "c++" => "mingw-w64-ucrt-x86_64-gcc" } # MSYS2's own pkgconf does not understand C:/ in lists

    # Together with make come those that hardly anybody has on Windows: nokogiri needs patch, and sqlite3 tclsh and pkg-config
    def from_msys2(programs)
      programs |= %w[patch tclsh pkg-config] if programs.include?("make")
      # Through a login shell, as what pacman starts needs /usr/bin in PATH
      command = "#{(msys2 || "C:/msys64").tr("/", "\\")}\\usr\\bin\\bash -lc \"pacman -S --needed #{programs.map { |x| MSYS2_PACKAGES[x] || x }.join(" ")}\""
      return " (`#{command}` installs what is needed)" if msys2
      " (they come from MSYS2: `winget install MSYS2.MSYS2`, then `#{command}`)"
    end

    # Of those that a gem names, separated by spaces. Each may have a version, such as openssl>=3
    def missing_packages(names)
      place = msys2 if windows?
      missing = names.to_s.split.map { |x| "mingw-w64-ucrt-x86_64-#{x[/\A[\w.+-]+?(?=[<>=]|\z)/]}" }.reject { |x| Dir.glob("#{x}-[0-9]*", base: "#{place}/var/lib/pacman/local").any? } if place
      return if missing.nil? || missing.empty?
      "#{missing.join(" and ")} of MSYS2 (`#{place.tr("/", "\\")}\\usr\\bin\\bash -lc \"pacman -S --needed #{missing.join(" ")}\"` installs #{missing.size == 1 ? "it" : "them"})"
    end

    # To unpack the download. Windows has one, too, and it need not be that of MSYS2
    def tar = windows? ? "#{ENV["SystemRoot"].tr("\\", "/")}/System32/tar.exe" : "tar"

    def archiver = complete? || given ? [] : [tar]

    def cc = ENV["CC"].then { |x| x.to_s.strip.empty? ? "cc" : x }

    def cxx = ENV["CXX"].then { |x| x.to_s.strip.empty? ? "c++" : x }

    def make = ENV["MAKE"] || ENV["make"] || "make" # as in RubyGems

    def il_problem
      problem = unsupported and return problem
      downloaded_clang = windows? && !ENV["BOULE_CLANG"]
      problem = missing_programs(*(clang unless downloaded_clang), make, *("sh" if windows?), *archiver) and return problem
      unless downloaded_clang
        version = output(clang, "--version")[/version (\d+)/, 1]
        return "#{clang} --version does not say which version it is" unless version
        return "clang #{version} is too new, the newest that works is #{CLANG}. BOULE_CLANG can name another one#{", such as /usr/bin/clang" if macos? && ![clang, find(clang)].include?("/usr/bin/clang")}#{how_to_install("clang") if musl?}" if version.to_i > CLANG
      end
      old_system || odd_path(clang, directory, OWN, RbConfig.ruby) || LOCK.synchronize { download unless complete? }
    end

    # What libLLVM needs. For macOS it is made for the oldest version that .NET works with, and that for Alpine Linux works on older ones than .NET
    def old_system
      return if macos? || windows? || musl?
      glibc = output("getconf", "GNU_LIBC_VERSION")&.[](/[\d.]+/)
      return "it needs macOS, Windows, or Linux with glibc #{GLIBC} or newer#{", and this is #{glibc}" if glibc}" unless glibc && Gem::Version.new(glibc) >= Gem::Version.new(GLIBC)
      "it needs the libstdc++ of GCC 13.2 or newer, with GLIBCXX_#{STDCXX}, and the one of this system is older" unless new_stdcxx?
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

    def output(*command, **options)
      text = IO.popen(command, err: File::NULL, **options, &:read)
      text if $?.success?
    rescue SystemCallError
      nil
    end

    def download
      raise Error, "BOULE_C_COMPILER is no C compiler for Boule: #{given}" if given
      require "digest"
      require "fileutils"
      require "tmpdir"
      sum = SUMS[platform] or raise Error, unsupported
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
          File.binwrite(File.join(t, "archive.tar.gz"), archive)
          Dir.mkdir(to = File.join(t, "files"))
          # Without the whole path, which may have letters that the tar of Windows does not know
          system(tar, "-xzf", "archive.tar.gz", "-C", "files", chdir: t) or raise Error, "the C compiler cannot be unpacked in #{parent}"
          move(to, directory)
        end
        nil
      rescue SystemCallError => e
        raise Error, "the C compiler cannot be written to #{directory}: #{e.message}" unless complete? # else another process was faster
      end
    end

    # On Windows, a program that looks for viruses may still read the new files, and then a directory cannot get another name
    def move(from, to)
      tries ||= 0
      File.rename(from, to)
    rescue Errno::EACCES
      raise if !windows? || complete? || (tries += 1) > 40
      sleep 0.25
      retry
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
      resources = `#{clang} -print-resource-dir`.chomp.tr("\\", "/") # a shell must not take the \ of Windows for its own
      ["--target=#{TARGET}", "-DBOULE_IL", "-fno-pic", "-nostdinc", "-isystem", "#{resources}/include", "-isystem", "#{directory}/musl/include", "-I#{OWN}/include"]
    end

    # A program that clang starts to link, for the `configure` of C libraries that gems bring along. Such a script only looks which functions there are,
    # and cannot run what it has linked, as when it compiles for another machine. Returns nil if there is no place for it.
    # clang on Windows can only start a .cmd, and the shell of MSYS2 only a script for itself. A .cmd is read in the code page of the console, so what it
    # starts is in BOULE_LINK, which mkmf.rb sets: the path may have any letters.
    def linker(command = windows?)
      text = command ? "@%BOULE_LINK% --program %*\r\n" : "#!/bin/sh\nexec #{link} --program \"$@\"\n"
      require "digest"
      place = File.join(File.dirname(downloaded), "ld-#{Digest::SHA256.hexdigest(text)[0, 16]}#{".cmd" if command}")
      return if place.match?(ODD) # as with BOULE_C_COMPILER, when nothing else is there
      unless File.file?(place)
        require "fileutils"
        FileUtils.mkdir_p(File.dirname(place))
        File.binwrite(made = "#{place}.#{$$}", text)
        File.chmod(0755, made)
        File.rename(made, place)
      end
      place
    rescue SystemCallError
      nil
    end

    def link = "#{RbConfig.ruby} --disable-gems #{File.join(__dir__, "link_extension.rb")}"

    # What NativeExtension.cs looks for in an extension, besides Init_x
    NATIVE_EXPORTS = %w[boule_functions boule_start boule_let_wait boule_enter_method boule_enter_block boule_enter_any boule_enter_data boule_entered boule_wait_for]

    singleton_class.attr_reader :api, :missing # the files of compile_api

    # Boule's part of an extension that is machine code: what it calls instead of a library of CRuby. It is linked into each, and into the programs that
    # have_func and the like try. Makes the file in the current directory, where the makefile will be.
    def compile_api
      file = File.join(Dir.pwd, "boule_api.object") # not .o: numo-narray compiles its files after a `make clean`, which deletes all of those
      sources = %w[boule native native_api].map { |x| "#{OWN}/#{x}.c" }
      command = [*cc.split, "-r", "-nostdlib", *("-Wl,-keep_private_externs" if macos?), *("-Wl,--allow-multiple-definition" if windows?), "-fPIC", "-O2", "-w", "-DBOULE_NATIVE", *include_options, *sources, "-o", file]
      system(*command) or raise Error, "#{cc} cannot compile Boule's part of an extension"
      @missing = compile_missing
      @api = file
    end

    # Functions of CRuby that Boule lacks raise an error. Only the extension gets them, so that have_func does not find them, and only those that nothing else
    # has: a gem may come with Oniguruma, for example. So this is an archive, and each function is a file of its own in it.
    def compile_missing
      archive = File.join(Dir.pwd, "boule_missing.a")
      first, *functions = File.read("#{OWN}/missing.c").split(/^(?=MISSING\()/)
      require "etc"
      require "tmpdir"
      Dir.mktmpdir do |t|
        files = functions.each_with_index.map { |function, i| "#{i}.c".tap { |x| File.write(File.join(t, x), first + function) } }
        groups = files.each_slice((files.size / Etc.nprocessors.to_f).ceil)
        started = groups.map { |some| Process.spawn(*cc.split, "-fPIC", "-O2", "-w", "-c", *some, chdir: t) }
        fine = started.map { |pid| Process.wait2(pid)[1].success? }.all?
        File.delete(archive) if File.exist?(archive)
        fine &&= system("ar", "rcs", "missing.a", *files.map { |x| x.sub(/c\z/, "o") }, chdir: t)
        fine or raise Error, "#{cc} cannot compile Boule's part of an extension"
        File.binwrite(archive, File.binread(File.join(t, "missing.a")))
      end
      archive
    end

    # Those of missing.c that the extensions in a directory have got. Each has its name in the message of its error
    def missing_functions(directory)
      Dir.glob("**/*.so.dll", base: directory).flat_map { |x| File.binread(File.join(directory, x)).scan(/Boule's C API has no (\w+)\0/n).flatten }.uniq.sort
    end

    # Some gems, such as grpc, tell the linker to export only their Init_x. Boule needs a few more. Makes a file in the current directory, as compile_api does
    def with_exports(options)
      options += NATIVE_EXPORTS.map { |x| " -Wl,-exported_symbol,_#{x}" }.join if options.match?(/-exported_symbols?(?:_list)?\b/)
      options.gsub(/(-Wl,-{0,2}version-script[=,])("[^"]*"|[^\s,]+)/) do |all|
        option, file = $1, $2.delete('"')
        next all unless File.file?(file)
        script = File.read(file)
        names = NATIVE_EXPORTS.map { |x| " #{x};" }.join
        script.sub!(/\bglobal\s*:/) { "#{$&}#{names}" } || script.sub!("{") { "{ global:#{names}" }
        made = File.join(Dir.pwd, "boule_exports.map")
        File.write(made, script)
        "#{option}\"#{made}\""
      end
    end

    def include_options = ["-I#{OWN}/include", "-I#{directory}/ruby", "-I#{native_headers}"]

    # Where the config.h of this system is. In the archives for Linux it is the same as for IL. That for Windows is RubyInstaller's
    def native_headers = windows? ? "#{OWN}/windows" : File.directory?("#{directory}/ruby/native") ? "#{directory}/ruby/native" : "#{directory}/ruby/arch"

    # The settings of rbconfig.rb that mkmf needs
    def config = common_config.merge(native? ? native_config(compile_api, missing) : il_config)

    # mkmf puts all other options after CRuby's headers, but Boule's have to come first: the macros of CRuby read objects that are not there. So they are in CC.
    def native_config(api, missing)
      require "shellwords"
      api, missing = [api, missing].map { |x| Shellwords.escape(x) }
      own = "-I#{OWN}/include"
      {
        "CC" => "#{cc} #{own}", "CXX" => "#{cxx} #{own}", "CPP" => "#{cc} #{own} -E",
        "host" => RbConfig::CONFIG["arch"], "host_alias" => "",
        # Some systems leave out libraries that nothing before them needs. hiredis-client names those of OpenSSL before its own archive
        "LDSHARED" => "$(CC) -shared -Wl,--no-as-needed #{api}", "LDSHAREDXX" => "$(CXX) -shared -Wl,--no-as-needed #{api}",
        "TRY_LINK" => "$(CC) -o conftest $(INCFLAGS) $(CPPFLAGS) $(CFLAGS) $(src) -x none #{api} $(LIBPATH) $(LDFLAGS) $(ARCH_FLAG) $(LOCAL_LIBS) $(LIBS)",
        # What mkmf has if this is not set, and then the functions that nothing before has
        "LINK_SO" => "$(LDSHARED) -o $@ $(OBJS) $(LIBPATH) $(DLDFLAGS) $(LOCAL_LIBS) $(LIBS) #{missing}",
        "CCDLFLAGS" => "-fPIC",
        "CFLAGS" => "$(CCDLFLAGS) $(cflags)",
        "CXXFLAGS" => "$(CCDLFLAGS) $(cxxflags)",
        "cxxflags" => "$(optflags) $(debugflags) $(warnflags)",
        "LIBS" => "-lm -lpthread -ldl", # as CRuby's own, some extensions rely on them
        # An extension may call functions of another one, which are only found when both are loaded: see NativeExtension.cs. Its own come first
        "DLDFLAGS" => "-Wl,-Bsymbolic -Wl,-z,lazy",
        "LIBPATHFLAG" => " -L%1$-s",
        "RPATHFLAG" => " -Wl,-rpath,%1$-s",
        "STRIP" => "strip -S -x", # grpc starts it itself
        "rubyarchhdrdir" => native_headers
      }.merge(macos? ? macos_config(api) : windows? ? windows_config(api) : {})
    end

    # As in RubyInstaller. Its linker takes the first of several functions with a name, so Boule's part has to come after the files of the extension
    def windows_config(api)
      # These are linked statically, so that the extension does not need MSYS2 because of them
      own = "#{api} -Wl,--allow-multiple-definition -Wl,-Bstatic -lpthread -Wl,-Bdynamic -static-libgcc"
      {
        "LDSHARED" => "$(CC) -shared", "LDSHAREDXX" => "$(CXX) -shared",
        "TRY_LINK" => "$(CC) -o conftest$(EXEEXT) $(INCFLAGS) $(CPPFLAGS) $(CFLAGS) $(src) -x none $(LIBPATH) $(LDFLAGS) $(ARCH_FLAG) $(LOCAL_LIBS) $(LIBS)",
        "CCDLFLAGS" => "",
        "CPPFLAGS" => "-D_WIN32_WINNT=0x0600 -D__MINGW_USE_VC2005_COMPAT $(DEFS) $(cppflags)",
        "LIBS" => "#{own} -lshell32 -lws2_32 -liphlpapi -limagehlp -lshlwapi -lbcrypt",
        "DLDFLAGS" => "-Wl,--enable-auto-image-base,--enable-auto-import",
        "EXPORT_PREFIX" => " ", "EXTDLDFLAGS" => "$(DEFFILE)", # so that others see only Init_x
        "RPATHFLAG" => ""
      }
    end

    # A library calls its own functions
    def macos_config(api)
      {
        "LDSHARED" => "$(CC) -dynamic -bundle #{api}", "LDSHAREDXX" => "$(CXX) -dynamic -bundle #{api}",
        "CCDLFLAGS" => "-fno-common",
        "LIBS" => "-lpthread",
        "DLDFLAGS" => "-Wl,-undefined,dynamic_lookup", # as CRuby
        "STRIP" => "strip -A -n",
        "RMDIRS" => "rmdir -p" # it has no option for directories that are not empty, and the makefile does not mind the error
      }
    end

    # On macOS and Windows, the archive has an `ar` that takes bitcode
    def tools = "#{directory}/tools"

    # The makefile compiles with clang to bitcode, and link_extension.rb does the rest.
    def il_config
      ld = linker
      {
        "CC" => [clang, *flags, "-flto", *(["-Wno-unused-command-line-argument", "--ld-path=#{ld}"] if ld)].join(" "), # bitcode. With -emit-llvm the file would be x.bc, but mkmf looks for x.o
        "host" => TARGET, "host_alias" => TARGET, # for configure
        "host_cpu" => TARGET[/\w+/], "target_cpu" => TARGET[/\w+/], # as the C files see it
        "host_os" => "linux", "target_os" => "linux", # for gems that have files or options for each system
        **(File.directory?(tools) ? { "AR" => "#{tools}/ar", "RANLIB" => "#{tools}/ar s" } : {}),
        "CXX" => "false", # C++ needs a library that is not there
        "CPP" => [clang, *flags, "-E"].join(" "),
        "LDSHARED" => link,
        "TRY_LINK" => "#{link} --program -o conftest$(EXEEXT) $(INCFLAGS) $(CPPFLAGS) $(CFLAGS) $(src) $(LIBPATH) $(LDFLAGS) $(LOCAL_LIBS) $(LIBS)"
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
        "EXEEXT" => windows? ? ".exe" : "",
        "PATH_SEPARATOR" => ":", # of VPATH in the makefile, also on Windows, where make is that of MSYS2
        "AR" => "ar",
        "RANLIB" => "ranlib",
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
