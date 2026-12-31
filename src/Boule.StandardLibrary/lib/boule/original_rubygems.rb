# Puts CRuby's RubyGems and Bundler, which can install gems, in the place of the small ones that programs have. The commands gem and bundle
# start with this.
require "rbconfig"
require "boule/own_gems"

unless $LOAD_PATH.include?(lib = File.join(RbConfig::CONFIG["rubylibprefix"], "lib"))
  # The program, or RUBYOPT, may have loaded the small ones. Both have some files of RubyGems in common. What these define stays, since there may be
  # versions and the like already, and so does the module itself.
  directory = RbConfig::CONFIG["rubylibdir"]
  replaced = []
  if Object.autoload?(:Gem)
    Object.__send__(:remove_const, :Gem)
  elsif defined?(Gem)
    # Methods of the small one stay until CRuby's have replaced them, since other threads may be in them
    own = "#{directory}/boule/gems.rb"
    of_small = lambda do |name|
      method = Gem.method(name)
      method = method.super_method until method.nil? || method.owner == Gem.singleton_class # behind those of Boule::Swap
      method&.source_location&.first == own
    end
    replaced = Gem.singleton_class.then { |x| x.instance_methods(false) + x.private_instance_methods(false) }.select(&of_small)
    # Ruby does not warn of a new method if the old one has another name, too
    replaced.each { |name| Gem.singleton_class.__send__(:alias_method, name, name) }
    Kernel.__send__(:alias_method, :gem, :gem)
    Boule::Swap.hold_gem(replaced) if defined?(Boule::Swap)
  end
  shared = %r{\A#{Regexp.escape(directory)}/rubygems/(?:dependency|deprecate|errors|platform|requirement|version)\.rb\z}
  $LOADED_FEATURES.grep(shared).each { |file| $LOADED_FEATURES[$LOADED_FEATURES.index(file)] = file.sub(directory) { lib } }
  small = %r{\A(?:rubygems\.rb|#{Regexp.escape(directory)}/(?:boule/gems|bundler|rubygems)(?:\.rb|/))}
  $LOADED_FEATURES.grep(small).each { |file| $LOADED_FEATURES.delete(file) } # one by one, since other threads may add some
  CROSS_COMPILING = nil unless defined?(CROSS_COMPILING) # as in CRuby's rbconfig.rb
  Primitive.hide_libraries([], [], nil) # what the program had to do without, under Bundler
  $LOAD_PATH.unshift(lib)
  unless replaced.empty?
    Gem.constants(false).each { |name| Gem.__send__(:remove_const, name) if Gem.autoload?(name, false) }
    require "rubygems/deprecate"
    require "rubygems/basic_specification"
    %i[VERSION WIN_PATTERNS ENGINE Specification].each { |name| Gem.__send__(:remove_const, name) if Gem.const_defined?(name, false) }
    Boule::Swap.hold_specifications if defined?(Boule::Swap)
  end
  Object.__send__(:remove_const, :Bundler) if Object.const_defined?(:Bundler) && !defined?(Boule::Swap)
  require "rubygems"
  unless replaced.empty?
    Gem.clear_paths # the search for rubygems/defaults/operating_system may have found them before Boule's defaults were there
    # What begins with __ is still called by objects of the small Gem::Specification, which the program may have
    replaced.each { |name| Gem.singleton_class.__send__(:remove_method, name) if of_small.(name) && (!name.start_with?("__") || name == :__force_activate) }
    Gem.define_singleton_method(:__gem) { |name, requirements| Kernel.__send__(:gem, name, *requirements) } # for method(:gem)
  end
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
