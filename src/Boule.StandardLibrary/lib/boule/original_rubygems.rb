# Puts CRuby's RubyGems and Bundler, which can install gems, in the place of the small ones that programs have. The commands gem and bundle
# start with this.
require "rbconfig"
require "boule/own_gems"

unless $LOAD_PATH.include?(lib = File.join(RbConfig::CONFIG["rubylibprefix"], "lib"))
  # RUBYOPT may have loaded the small ones
  small = %r{\A(?:rubygems\.rb|#{Regexp.escape(RbConfig::CONFIG["rubylibdir"])}/(?:boule/gems|bundler|rubygems)(?:\.rb|/))}
  $LOADED_FEATURES.reject! { |file| small.match?(file) }
  %i[Gem Bundler].each { |name| Object.__send__(:remove_const, name) if Object.const_defined?(name) }
  CROSS_COMPILING = nil unless defined?(CROSS_COMPILING) # as in CRuby's rbconfig.rb
  Primitive.hide_libraries([], [], nil) # what the program had to do without, under Bundler
  $LOAD_PATH.unshift(lib)
  require "rubygems"
  # Gems' programs start Boule by its path. `dotnet tool update` deletes the directory of the version that it replaces, but beside .store there is
  # always a link to the present one, or on Windows boule.cmd
  program = RbConfig.ruby
  if (tools = program[%r{\A(.*)/\.store/}, 1])
    link = File.join(tools, Gem.win_platform? ? "boule.cmd" : "boule")
    program = link if File.exist?(link)
  end
  launchers = Module.new do
    define_method(:shebang) { |file| super(file).sub(RbConfig.ruby) { program } }
    if Gem.win_platform?
      # A gem's programs are .bat files on Windows. Those of RubyGems look for Ruby in PATH, where Boule does not have to be
      define_method(:windows_stub_script) { |*| %(@ECHO OFF\n@"#{program.tr("/", "\\")}" "%~dpn0" %*\n) }
    end
  end
  Gem.pre_install { |installer| installer.extend(launchers) }
end
