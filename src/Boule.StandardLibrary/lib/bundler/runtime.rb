# Finds the gems of Gemfile.lock where Bundler has installed them, and puts them into $LOAD_PATH.
class Bundler::Runtime
  attr_reader :root, :gemfile, :lockfile, :locked

  def initialize(gemfile, lockfile)
    @gemfile = gemfile
    @lockfile = lockfile
    @root = File.dirname(gemfile)
    unless File.file?(lockfile)
      raise Bundler::GemfileLockNotFound, "Could not find #{File.basename(lockfile)}. Run `boule bundle install` first."
    end
    @locked = Bundler::LockfileParser.new(File.read(lockfile, mode: "r:UTF-8"))
    @by_name = @locked.specs.group_by(&:name)
    @unusable = {} # the gems for which Boule's own library is taken, and that one
    @not_installed = {}
    @uncompiled = {}
    @too_late = {}
  end

  def dsl = @dsl ||= Bundler::Dsl.evaluate(gemfile)
  def dependencies = built_in? ? built.first : dsl.dependencies

  # The groups of `bundle config set without` and the like, and optional ones, are not installed.
  def requested_groups
    return dependencies.flat_map(&:groups).uniq if built_in?
    settings = Bundler.settings
    all = dependencies.flat_map(&:groups).uniq
    only = settings.groups(:only)
    return all & only unless only.empty?
    all - settings.groups(:without) - (dsl.optional_groups - settings.groups(:with))
  end

  def current_dependencies = dependencies.select(&:should_include?)

  # The gems of some groups and those that they need, these first. Raises an error if any is not installed. Gives warnings to the block, or
  # without one, prints them.
  def specs_for(groups, &warn)
    return Gem.loaded_specs.values if built_in?
    warn ||= ->(text) { Kernel.warn "warning: #{text}" }
    check_ruby
    groups = groups.empty? ? requested_groups : groups.map(&:to_sym)
    order = {}
    missing = []
    visit = ->(name, wanted) do
      next if order.key?(name) || name == "bundler"
      order[name] = nil # against cycles
      spec = find(name, wanted, missing) or next
      spec.first.each { |x| visit.(x.name, x) }
      order.delete(name)
      order[name] = spec.last
    end
    current_dependencies.each do |x|
      next unless x.groups.intersect?(groups)
      check(x)
      visit.(x.name, x)
    end
    raise Bundler::GemNotFound, not_found(missing) unless missing.empty?
    tell_replaced(@unusable, "Boule cannot use", &warn)
    tell_replaced(@too_late, "come too late, after the libraries have been loaded", &warn)
    tell_replaced(@uncompiled, "are not compiled for Boule", " `boule bundle install` compiles them, or if they are installed already, `boule bundle pristine`.", &warn)
    tell_replaced(@not_installed, "are not installed", " Run `boule bundle install`.", &warn)
    order.compact.values
  end

  def setup(*groups)
    if built_in?
      Gem.add_to_load_path(*(built.last - $LOAD_PATH))
      ENV["BUNDLE_GEMFILE"] = gemfile
      return self
    end
    specs = specs_for(groups)
    bundle = Gem.__bundle || {}
    specs.each do |spec|
      active = Gem.loaded_specs[spec.name]
      if active && active.version != spec.version
        raise Gem::LoadError, "You have already activated #{active.name} #{active.version}, but your Gemfile requires #{spec.name} #{spec.version}."
      end
      bundle[spec.name] = spec
    end
    Gem.__bundle = bundle
    paths = specs.reverse.flat_map do |spec|
      Gem.loaded_specs[spec.name] ||= spec
      Primitive.gem_in_use(spec.name, spec.full_gem_path) unless spec.default_gem?
      spec.full_require_paths
    end
    Gem.add_to_load_path(*(paths - $LOAD_PATH))
    Gem.loaded_specs["bundler"] ||= Gem::Specification.__bundler || Gem::Specification.new("bundler", Bundler::VERSION).__own!
    ENV["BUNDLE_GEMFILE"] = gemfile
    ENV["BUNDLE_LOCKFILE"] ||= lockfile if lockfile != Bundler.__lockfile_for(gemfile)
    self
  end

  def require(*groups)
    groups = groups.empty? ? [:default] : groups.map(&:to_sym)
    current_dependencies.select { |x| x.groups.intersect?(groups) }.each do |dependency|
      name = dependency.name
      (dependency.autorequire || [name]).each do |file|
        file = name if file == true
        begin
          Kernel.require(file)
        rescue LoadError => e
          raise Bundler::GemRequireError.new(e, "There was an error while trying to load the gem '#{file}'.") if dependency.autorequire || e.path != file
          next unless file.include?("-")
          begin # the gem net-http is net/http
            file = file.tr("-", "/")
            Kernel.require(file)
          rescue LoadError => second
            raise Bundler::GemRequireError.new(second, "There was an error while trying to load the gem '#{name}'.") if second.path != file
          end
        rescue StandardError => e
          raise Bundler::GemRequireError.new(e, "There was an error while trying to load the gem '#{file}'.")
        end
      end
    end
  end

  def specs = Gem.__bundle&.values || specs_for([])
  alias gems specs
  alias requested_specs specs
  def locked_gems = locked

  private

  # Whether the gems of this Gemfile are next to the program, which was built from a Ruby project
  def built_in? = gemfile == Bundler.__program_gemfile

  # The gems that the Gemfile named when the program was built, and the directories for $LOAD_PATH if the program is a gem itself (`gemspec`).
  # Bundler::Packing.list has written it.
  def built
    @built ||= begin
      lines = File.readlines(File.join(root, "vendor/boule/gems/bundle"), chomp: true, mode: "r:UTF-8").map { |x| x.split("\t") }
      gems = lines.select { |x| x[0] == "gem" }.map do |_, name, requirement, groups, how, *files|
        options = { "group" => groups.split(",").map(&:to_sym) }
        options["require"] = files.map { |x| x == "true" ? true : x } if how == "require"
        Bundler::Dependency.new(name, requirement.split(","), options)
      end
      [gems, lines.select { |x| x[0] == "path" }.map { |x| File.join(root, x[1]) }]
    end
  end

  # Boule is an engine of its own, but what is for CRuby (`engine: "ruby"`) is for Boule, too.
  def check_ruby
    versions, engine, engine_versions = dsl.ruby_version
    return unless versions
    fits = ->(wanted, version) { wanted.all? { |x| Gem::Requirement.create(x).satisfied_by?(Gem::Version.create(version)) } }
    if engine && engine != "ruby" && engine != RUBY_ENGINE
      raise Bundler::RubyVersionMismatch, "Your Ruby engine is #{RUBY_ENGINE}, but your Gemfile specified #{engine}"
    elsif !fits.(versions, RUBY_VERSION)
      raise Bundler::RubyVersionMismatch, "Your Ruby version is #{RUBY_VERSION}, but your Gemfile specified #{versions.join(", ")}"
    elsif engine == RUBY_ENGINE && !fits.(engine_versions, RUBY_ENGINE_VERSION)
      raise Bundler::RubyVersionMismatch, "Your #{engine} version is #{RUBY_ENGINE_VERSION}, but your Gemfile specified #{engine} #{engine_versions.join(", ")}"
    end
  end

  # Bundler would now change Gemfile.lock.
  def check(dependency)
    known = @by_name[dependency.name]
    return if dependency.name == "bundler"
    fitting = known&.select { |x| dependency.requirement.none? || dependency.requirement.satisfied_by?(x.version) }
    return if fitting&.any? { |x| from?(x.source, dependency.source_options) }
    what = !known ? "does not have" : fitting.empty? ? "has #{known.first}, which does not fit" : "has another source for"
    raise Bundler::GemNotFound, "#{File.basename(gemfile)} has changed: #{File.basename(lockfile)} #{what} #{dependency}.\nRun `boule bundle install`."
  end

  # Whether a gem of Gemfile.lock comes from the `path:` or `git:` that the Gemfile names. If it names none, the gem may still be one of several
  # in the directory of another.
  def from?(source, options)
    if options["path"]
      source.path? && File.expand_path(source.remote, root) == options["path"]
    else
      !options["git"] || source.git?
    end
  end

  # What it needs, and its specification. Nil if it is missing, or not for this platform.
  def find(name, wanted, missing)
    candidates = @by_name[name]
    unless candidates
      # Bundler leaves out what comes with Ruby only if it is there
      spec = Gem::Specification.__own(name)
      return [[], spec] if spec
      missing << wanted
      return
    end
    own = Gem::Specification.__own(name)
    return own_instead_of(candidates.first, own, @unusable) if Boule.__own_instead?(name, candidates.first.version)
    return own_instead_of(candidates.first, own, @too_late) if !Gem.loaded_specs[name] && Gem::Specification.__own_loaded?(name)
    fitting = candidates.select { |x| x.platform.nil? || Gem::Platform.match_gem?(x.platform, name) }
    return if fitting.empty? # for other platforms
    # a variant for this platform has C extensions, so the general one goes first
    fitting = fitting.sort_by { |x| [x.platform ? 1 : 0, x.full_name] }
    fitting.each do |locked|
      spec = installed(locked)
      return [locked.dependencies, spec] if spec && !Boule.__uncompiled?(name, spec.full_require_paths)
      # Bundler never compiles a gem from `path:`
      return own_instead_of(locked, own, Primitive.loads_extensions && !locked.source.path? ? @uncompiled : @unusable) if spec || uncompiled?(locked)
    end
    # a default gem, which only CRuby's own library has
    return own_instead_of(fitting.first, own, @not_installed) if own && own.version == fitting.first.version
    return find(name, wanted, missing) if !Bundler.settings.path && Gem.__ask_ruby
    return own_instead_of(fitting.first, own, @not_installed) if own
    missing << fitting.first
    nil
  end

  def own_instead_of(locked, own, replaced)
    replaced[locked] = own unless locked.version == own.version
    [locked.dependencies, own]
  end

  # Warns once, and not again when somebody asks for the gems of other groups.
  def tell_replaced(replaced, what, advice = nil)
    @told ||= {}
    new = replaced.reject { |locked, _| @told[locked.name] }
    return if new.empty?
    new.each_key { |locked| @told[locked.name] = true }
    list = new.map { |locked, own| "#{locked.name} #{locked.version} (Boule uses its own #{own.version})" }
    yield "#{File.basename(lockfile)} has versions that #{what}: #{list.join(", ")}.#{advice}"
  end

  def installed(locked)
    if locked.source.path?
      in_directory(File.expand_path(locked.source.remote, root), locked)
    elsif locked.source.git?
      base = File.basename(locked.source.remote.sub(%r{[/\\]\z}, ""), ".git")
      directories.each do |x|
        directory = File.join(x, "bundler", "gems", "#{base}-#{locked.source.options["revision"].to_s[0, 12]}")
        return in_directory(directory, locked) if File.directory?(directory)
      end
      nil
    else
      same = Gem::Specification.installed(directories, locked.name).select { |x| x.version == locked.version && !x.default_gem? && x.installed? }
      # If Gemfile.lock has only the platform ruby, a variant with a program for this platform may have been installed
      same.find { |x| x.platform == (locked.platform || Gem::Platform::RUBY) } ||
        (same.find { |x| Gem::Platform.match_spec?(x) && !for_cruby?(x) } unless locked.platform)
    end
  end

  # As Gem.boule_for_cruby? of the original RubyGems
  def for_cruby?(spec) = spec.required_ruby_version.requirements.any? { |operator, _| operator.start_with?("<", "~>") }

  # Whether it is installed as a gem, but Gem::Specification leaves it out because its C files are not compiled
  def uncompiled?(locked)
    Boule::OWN_GEMS.dig(locked.name, 1) == :compiled && directories.any? { |x| File.file?(File.join(x, "specifications", "#{locked.full_name}.gemspec")) }
  end

  # A gem with its source, from `path:` or `git:`
  def in_directory(directory, locked)
    return unless File.directory?(directory)
    glob = locked.source.options["glob"] || "{,*,*/*}.gemspec"
    file = Dir.glob(glob, base: directory).sort_by { |x| [x.count("/"), x] }.find { |x| File.basename(x, ".gemspec") == locked.name }
    file ||= Dir.glob(glob, base: directory).find { |x| Bundler.load_gemspec(File.join(directory, x))&.name == locked.name }
    if file
      Bundler.load_gemspec(File.join(directory, file))
    else # `path:` with a version needs no .gemspec
      Gem::Specification.new(locked.name, locked.version).tap { |x| x.full_gem_path = directory }
    end
  end

  def directories = Bundler.settings.path ? [Bundler.__bundle_path] : Gem.path

  def not_found(missing)
    names = missing.map { |x| x.respond_to?(:full_name) ? x.full_name : x.to_s }.uniq
    list = names.size > 2 ? "#{names[0..-2].join(", ")}, and #{names.last}" : names.join(" and ")
    "Could not find #{list} in locally installed gems.\nBoule looked in #{directories.join(", ")}.\n" \
      "Run `boule bundle install` to install missing gems, or set GEM_HOME to where they are."
  end
end
