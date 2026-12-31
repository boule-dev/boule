# How Ruby was built. There is no C compiler or directory of Ruby's here, so only what tells programs where they run.
module RbConfig
  major, minor, teeny = RUBY_VERSION.split(".")
  cpu, os = RUBY_PLATFORM.split("-", 2)
  windows = !!File::ALT_SEPARATOR
  os = "mingw32" if windows
  # the first way does not load the interop with .NET, which takes a while
  program = (File.readlink("/proc/self/exe") if File.symlink?("/proc/self/exe")) || DotNet::System::Environment.process_path || "boule"
  if File.basename(program, ".exe") == "dotnet" # started with `dotnet boule.dll`: the program next to that, which has to find .NET, too
    ENV["DOTNET_ROOT"] ||= File.dirname(program)
    program = File.join(DotNet::System::AppContext.base_directory, windows ? "boule.exe" : "boule")
  end
  program = program.tr(File::ALT_SEPARATOR, "/") if windows
  CONFIG = {
    "MAJOR" => major,
    "MINOR" => minor,
    "TEENY" => teeny,
    "PATCHLEVEL" => RUBY_PATCHLEVEL.to_s,
    "RUBY_PROGRAM_VERSION" => RUBY_VERSION,
    "ruby_version" => "#{major}.#{minor}.0",
    "RUBY_API_VERSION" => "#{major}.#{minor}",
    "RUBY_BASE_NAME" => "ruby",
    "RUBY_INSTALL_NAME" => File.basename(program, ".exe"),
    "RUBYW_INSTALL_NAME" => "",
    "ruby_install_name" => File.basename(program, ".exe"),
    "bindir" => File.dirname(program),
    "rubylibdir" => File.expand_path(__dir__),
    "rubyarchdir" => File.join(File.expand_path(__dir__), RUBY_PLATFORM),
    # where CRuby has directories with files of other programs, which there are none of here
    "rubylibprefix" => File.join(File.dirname(__dir__), "rubygems"),
    "libdir" => File.join(File.dirname(__dir__), "rubygems"),
    "sitelibdir" => File.join(File.dirname(__dir__), "rubygems", "site_ruby"),
    "vendordir" => File.join(File.dirname(__dir__), "rubygems", "vendor_ruby"),
    "vendorlibdir" => File.join(File.dirname(__dir__), "rubygems", "vendor_ruby"),
    "mandir" => File.join(File.dirname(__dir__), "rubygems", "man"),
    "ridir" => File.join(File.dirname(__dir__), "rubygems", "ri"),
    "sysconfdir" => windows ? ENV["ProgramData"].to_s.tr("\\", "/") : "/etc",
    "arch" => RUBY_PLATFORM,
    "platform" => RUBY_PLATFORM,
    "host_cpu" => cpu,
    "target_cpu" => cpu,
    "host_os" => os,
    "host_vendor" => "pc",
    "target_os" => os,
    "build_os" => os,
    "EXEEXT" => windows ? ".exe" : "",
    "OBJEXT" => windows ? "obj" : "o",
    "DLEXT" => "so.dll", # C extensions that were compiled for Boule. Some gems look for their own by this name
    "DLEXT2" => windows ? "dll" : os.start_with?("darwin") ? "dylib" : "so",
    "SOEXT" => windows ? "dll" : os.start_with?("darwin") ? "dylib" : "so",
    "PATH_SEPARATOR" => File::PATH_SEPARATOR,
    "SHELL" => windows ? ENV["COMSPEC"].to_s : "/bin/sh",
    "ENABLE_SHARED" => "no",
    "UNICODE_VERSION" => "17.0.0",
    "UNICODE_EMOJI_VERSION" => "17.0"
  }
  MAKEFILE_CONFIG = CONFIG.dup
  TOPDIR = nil

  # Boule's program, which takes the same options as CRuby's
  def self.ruby = File.join(CONFIG["bindir"], CONFIG["ruby_install_name"] + CONFIG["EXEEXT"])
  def self.config = CONFIG
  # Changes the String itself. A name that has no value stays, and $(name:x=y) replaces x at the end of each word.
  def self.expand(value, config = CONFIG)
    expanded = value.gsub(/\$\$|\$\(([^()]+)\)|\$\{([^{}]+)\}/) do |all|
      next "$" unless name = $1 || $2
      name, from, to = name.match(/\A([^:]+)(?::(.*?)=(.*))?\z/)&.captures
      next all unless found = name && config[name]
      config[name] = false # it can refer to itself
      config[name] = expand(found, config)
      from ? found.gsub(/#{Regexp.quote(from)}(?=\s|\z)/) { to } : found
    end
    value.replace(expanded) unless expanded == value
    value
  end
  def self.fire_update!(...) = nil
end
