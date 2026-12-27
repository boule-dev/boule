# What is different when CRuby's RubyGems and Bundler run on Boule. RubyGems loads this file because of RUBY_ENGINE.
require "boule/own_gems"
require "rubygems/ext"

module Gem
  # Gems go to the user's directory, because they do not belong to one copy of Boule. CRuby has another one: a gem that Boule has installed
  # may lack the C extension that CRuby needs.
  def self.default_dir = user_dir
  def self.default_path = [user_dir]
  def self.default_bindir = File.join(default_dir, "bin")
  def self.default_specifications_dir = File.join(RbConfig::CONFIG["rubylibprefix"], "specifications", "default")

  # Boule does not come with RDoc, so most could not make documents.
  def self.platform_defaults = { "install" => "--no-document", "update" => "--no-document" }

  Specification.singleton_class.prepend(Module.new do
    # These files are compiled in advance. There are too many to compile them each time.
    def load(file)
      return super unless file.is_a?(String) && file.start_with?(Gem.default_specifications_dir + "/")
      @boule_defaults ||= {}
      @boule_defaults[file] ||= Primitive.value_of_file(file).tap { |spec| spec.loaded_from = file }
    end
  end)

  # The Ruby files of some gems belong to their C extensions, so Boule's own library is used even when another version is installed.
  [Specification, StubSpecification].each do |type|
    type.prepend(Module.new do
      def full_require_paths
        return [] if Boule.__own_instead?(name, version)
        paths = super
        Boule.__uncompiled?(name, paths) ? [] : paths
      end
      def contains_requirable_file?(file) = !default_gem? && full_require_paths.empty? ? false : super
    end)
  end

  def self.boule_warn(message) = defined?(Bundler.ui) ? Bundler.ui.warn(message) : DefaultUserInteraction.ui.alert_warning(message)

  # Whether this variant of a gem, for one platform, has a C extension that was compiled for CRuby. The index does not say which files a gem has, but such
  # a gem fits only the versions of Ruby that it was compiled for, so it has an upper limit. Those with a program or a C library have none.
  def self.boule_for_cruby?(spec)
    return false if spec.platform == Platform::RUBY || !Platform.match_spec?(spec) || Boule.__own_instead?(spec.name, spec.version)
    spec.required_ruby_version&.requirements&.any? { |operator, _| operator.start_with?("<", "~>") } || false
  end

  class Resolver::InstallerSet
    prepend(Module.new do
      # The general variant of the same version is compiled for Boule, so the one for CRuby is left out. Not if a file or another platform is asked for.
      def find_all(request)
        found = super
        return found unless Gem.platforms.include?(Platform::RUBY) && Gem.platforms.include?(Platform.local)
        general = found.select { |x| x.platform == Platform::RUBY }.map(&:version)
        newest = general.max
        found.reject do |x|
          next if !general.include?(x.version) || x.source.is_a?(Source::SpecificFile)
          # An old kind of server has to be asked about each version, so that is only done for one
          next if x.is_a?(Resolver::IndexSpecification) && x.version != newest
          Gem.boule_for_cruby?(x)
        end
      end
    end)
  end

  class Ext::Builder
    prepend(Module.new do
      # Boule has some of the libraries itself. Boule's C API is not complete, and other gems have Ruby code for Rubies without extensions, so a gem
      # whose C files do not compile is installed all the same. `require` tells if something is missing.
      def build_extensions
        return if @spec.extensions.empty?
        own, wins = Boule::OWN_GEMS[@spec.name]
        if !wins || wins == :compiled && !Boule.__own_instead?(@spec.name, @spec.version)
          require "boule/c_compiler"
          problem = Boule::CCompiler.problem
          if problem && !problem.include?("XDG_DATA_HOME")
            again = "\nAfterwards, `boule #{defined?(Bundler.ui) ? "bundle" : "gem"} pristine #{@spec.name}` compiles it."
          end
          begin
            return super unless problem
          rescue Ext::BuildError => e
            reason = e.message.match?(/\bxz(?:cat)?\b.*not found/) ? "the program xz is not installed (on Debian and Ubuntu, it is in the package xz-utils)" : e.message[/^cannot (?:find -l|link ).*/]
            problem = "its C files cannot be compiled for Boule#{", because #{reason}" if reason}, see #{File.join(@spec.extension_dir, "gem_make.out")}"
            again = "\nAfterwards, `boule #{defined?(Bundler.ui) ? "bundle" : "gem"} pristine #{@spec.name}` compiles it." if reason&.include?("xz")
          end
          Gem.boule_warn("#{@spec.full_name} is installed without its C extension: #{problem}#{again}#{"\nUntil then, Boule goes on with its own #{@spec.name} #{own}." if wins}")
        end
        require "fileutils"
        FileUtils.mkdir_p(@spec.extension_dir)
        FileUtils.touch(@spec.gem_build_complete_path)
      end
    end)
  end

  pre_install do |installer|
    spec = installer.spec
    # Gems for one platform have extensions that are built already
    built = spec.platform != Platform::RUBY && spec.files.any? { |x| x.end_with?(".so", ".bundle", ".dll") }
    own, wins = Boule::OWN_GEMS[spec.name]
    if Boule.__own_instead?(spec.name, spec.version)
      boule_warn("Boule cannot use #{spec.full_name}, and goes on with its own #{spec.name} #{own}.") if spec.version != Version.new(own)
    elsif built && !wins
      # Otherwise Bundler takes the general variant. This one may have other dependencies, so it has to be in Gemfile.lock
      frozen = "\nIf there is a variant that can be compiled, `boule bundle lock --add-platform ruby` adds it to Gemfile.lock." if defined?(Bundler.ui) && Bundler.frozen_bundle?
      boule_warn("#{spec.full_name} has a C extension that was compiled for CRuby, which Boule cannot use. It is installed without it.#{frozen}")
    end
    Installer.prepend(OwnLaunchers)
    true
  end

  # RubyGems knows the files that it wrote into the directory bin by "ruby" in their first line. The program of Boule has another name.
  module OwnLaunchers
    def check_executable_overwrite(filename)
      lines = File.foreach(File.join(@bin_dir, formatted_program_filename(filename))).first(40)
      return if lines[0].start_with?("#!") && lines[2]&.include?("This file was generated by RubyGems") && lines.any? { |x| x.include?("bin_path('#{spec.name}', ") }
      super
    rescue Errno::ENOENT
      super
    end
  end
  private_constant :OwnLaunchers
end
