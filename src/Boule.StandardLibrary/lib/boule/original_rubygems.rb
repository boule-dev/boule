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
  if Gem.win_platform?
    # A gem's programs are .bat files on Windows. Those of RubyGems look for Ruby in PATH, where Boule does not have to be
    stubs = Module.new do
      def windows_stub_script(*) = %(@ECHO OFF\n@"#{Gem.ruby.tr('"', "").tr("/", "\\")}" "%~dpn0" %*\n)
    end
    Gem.pre_install { |installer| installer.extend(stubs) }
  end
end
