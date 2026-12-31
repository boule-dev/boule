# CRuby's Bundler, for the command bundle
require "boule/original_rubygems"
require "bundler"

module Bundler::SharedHelpers
  prepend(Module.new do
    private

    # Programs that `bundle exec` starts get the small Bundler that they have without it, too. It starts faster.
    def set_rubyopt
      options = ENV["RUBYOPT"].to_s
      Bundler::SharedHelpers.set_env("RUBYOPT", "-rbundler/setup #{options}".strip) unless options.include?("-rbundler/setup")
    end

    def set_rubylib = nil
  end)
end

class Bundler::RubygemsIntegration
  prepend(Module.new do
    # For programs that `bundle exec` runs in the same process, and for bundler/inline
    def replace_entrypoints(specs)
      require "bundled_gems"
      Gem::BUNDLED_GEMS.define_singleton_method(:replace_require) { |bundle| Boule.__only_bundle(bundle.map(&:name)) }
      super
    end

    def mark_loaded(spec)
      Primitive.gem_in_use(spec.name, spec.full_gem_path)
      super
    end
  end)
end

# Bundler installs and starts the version that wrote Gemfile.lock. Those before 2.7 do not have all that is changed below, so Boule's own does their work.
class Bundler::SelfManager
  prepend(Module.new do
    private

    def needs_switching?(version) = super && version >= Gem::Version.new("2.7")
  end)
end

# As for the classes of RubyGems, in defaults/boule.rb
Bundler::StubSpecification.prepend(Module.new do
  def missing_extensions? = stub.base_dir == Primitive.bundled_gems ? false : super
end)

# `bundle exec` looks into the bundle's directory bin and then into PATH, where CRuby has the programs of the gems that it comes with. Those of Boule are not there,
# but maybe the ones of a CRuby, which cannot use this bundle.
Bundler.singleton_class.prepend(Module.new do
  def which(executable)
    program = File.join(RbConfig::CONFIG["rubylibprefix"], "bin", executable)
    return super if !defined?(Bundler::CLI::Exec) || %w[gem bundle bundler].include?(executable) || executable.include?("/") || !File.file?(program)
    in_bundle = find_executable(File.join(Bundler.bundle_path, "bin", executable)) and return in_bundle
    # It runs in this process, like others that begin with the name of Ruby
    Bundler::CLI::Exec.prepend(Module.new do
      private define_method(:directly_loadable?) { |file| file == program || super(file) }
    end)
    program
  end
end)

# The tasks of bundler/gem_tasks start `gem`, which may be CRuby's or not in PATH at all. The class cannot be loaded here: with Rake it gets Rake's methods.
Bundler.singleton_class.prepend(Module.new do
  def const_added(name)
    super
    return if name != :GemHelper || autoload?(name)
    const_get(name).prepend(Module.new do
      private def gem_command = ENV["GEM_COMMAND"] ? super : [Gem.ruby, "-S", "gem"]
    end)
  end
end)

# Of a gem that has a variant with a C extension for CRuby and a general one, Boule needs the general one. Gemfile.lock gets both, so that CRuby can go
# on using it. Bundler does the same for TruffleRuby, but by a list of names.
module Bundler::GeneralVariant
  # Whether a variant for this platform is for CRuby. Gemfile.lock does not say which versions of Ruby it fits, so its source is asked.
  def self.for_cruby?(spec)
    return false if spec.platform == Gem::Platform::RUBY || !Gem::Platform.match_spec?(spec)
    if spec.is_a?(Bundler::LazySpecification) && spec.required_ruby_version.none?
      same = variants(spec)
      spec = same.find { |x| x.platform == spec.platform }
      return same.any? { |x| x.platform == Gem::Platform::RUBY } unless spec # only the general one is installed
    end
    Gem.boule_for_cruby?(spec)
  end

  def self.variants(spec) = spec.source ? spec.source.specs.search([spec.name, spec.version]) : []

  def self.general?(spec) = spec.platform == Gem::Platform::RUBY

  Bundler::Resolver::Package.prepend(Module.new do
    def platform_specs(specs)
      found = super
      general = specs.select { |x| Bundler::GeneralVariant.general?(x) }
      general.any? && found.flatten.any? { |x| Bundler::GeneralVariant.for_cruby?(x) } ? found << general.last(1) : found
    end
  end)

  Bundler::Materialization.prepend(Module.new do
    def specs
      return @specs if @specs
      return super if platform || !@candidates || dep.force_ruby_platform
      wrong = @candidates.find { |x| Bundler::GeneralVariant.for_cruby?(x) } or return super
      if @candidates.any? { |x| Bundler::GeneralVariant.general?(x) }
        @specs = Bundler::MatchPlatform.select_best_local_platform_match(@candidates, force_ruby: true)
      elsif !Bundler.frozen_bundle? && Bundler::GeneralVariant.variants(wrong).any? { |x| Bundler::GeneralVariant.general?(x) }
        @specs = [] # then Bundler resolves again, and adds it to Gemfile.lock
      else
        super
      end
    end
  end)

  # If Gemfile.lock has only the platform ruby, Bundler chooses among all variants here
  Bundler::LazySpecification.prepend(Module.new do
    private

    def materialize(query, **)
      super(query, **) do |specs|
        fitting = specs.reject { |x| Bundler::GeneralVariant.for_cruby?(x) }
        yield fitting.any? { |x| Bundler::GeneralVariant.general?(x) } ? fitting : specs
      end
    end
  end)

  Bundler::Definition.prepend(Module.new do
    private

    # The general variant of the same version, not of a newer one
    def reresolve_without(specs)
      Array(specs).each do |x|
        resolution_base.base_requirements[x.name] = Gem::Requirement.new(x.version) if x.version && Bundler::GeneralVariant.for_cruby?(x)
      end
      super
    end
  end)
end
