# What a gem says about itself, in its file .gemspec. This has no part of RubyGems that builds or installs gems.
require "boule/own_gems"

class Gem::Specification
  OWN = Boule::OWN_GEMS

  LISTS = %i[authors licenses files executables extensions extra_rdoc_files rdoc_options test_files requirements cert_chain].freeze
  OTHERS = %i[
    summary description homepage email date post_install_message signing_key rubygems_version installed_by_version specification_version
    metadata bindir required_ruby_version required_rubygems_version dependencies autorequire
  ].freeze
  private_constant :LISTS, :OTHERS

  # These are known without running the file, from its first lines.
  attr_accessor :name, :loaded_from, :base_dir
  attr_reader :version, :platform, :require_paths
  attr_writer :full_gem_path

  def initialize(name = nil, version = nil)
    @require_paths = ["lib"]
    @platform = Gem::Platform::RUBY
    @loaded_from = nil
    LISTS.each { |x| instance_variable_set(:"@#{x}", []) }
    OTHERS.each { |x| instance_variable_set(:"@#{x}", nil) }
    @dependencies = []
    @metadata = {}
    @bindir = "bin"
    @specification_version = 4
    @name = name
    self.version = version if version
    @partial = false
    yield self if block_given?
  end

  LISTS.each do |list|
    variable = :"@#{list}"
    define_method(list) { complete; instance_variable_get(variable) }
    define_method(:"#{list}=") { |value| instance_variable_set(variable, Array(value).compact) }
  end
  OTHERS.each do |other|
    variable = :"@#{other}"
    define_method(other) { complete; instance_variable_get(variable) }
    attr_writer other
  end

  def version=(version)
    @version = Gem::Version.create(version)
    @required_rubygems_version = Gem::Requirement.new("> 1.3.1") if @version&.prerelease? && !@required_rubygems_version
  end

  def platform=(platform)
    @original_platform = platform
    @platform = Gem::Platform.new(platform)
  end

  def original_platform = @original_platform || @platform
  def require_path = @require_paths.first
  def require_path=(path)
    self.require_paths = Array(path)
  end
  def require_paths=(paths)
    @require_paths = Array(paths)
  end
  def author = authors.first
  def author=(name)
    self.authors = [name]
  end
  def license = licenses.first
  def license=(name)
    self.licenses = [name]
  end
  def executable = executables.first
  def executable=(name)
    self.executables = [name]
  end
  def required_ruby_version = (complete; @required_ruby_version || Gem::Requirement.default)
  def required_ruby_version=(requirement)
    @required_ruby_version = Gem::Requirement.create(requirement)
  end
  def required_rubygems_version = (complete; @required_rubygems_version || Gem::Requirement.default)
  def required_rubygems_version=(requirement)
    @required_rubygems_version = Gem::Requirement.create(requirement)
  end
  def date = (complete; @date.is_a?(String) ? Time.utc(*@date.scan(/\d+/).first(3)) : @date || Gem.source_date_epoch)
  attr_accessor :original_name, :has_rdoc, :rubyforge_project, :default_executable

  def add_dependency(gem, *requirements)
    @dependencies << Gem::Dependency.new(gem.to_s, *requirements)
  end
  alias add_runtime_dependency add_dependency

  def add_development_dependency(gem, *requirements)
    @dependencies << Gem::Dependency.new(gem.to_s, *requirements, :development)
  end

  def runtime_dependencies = dependencies.select(&:runtime?)
  def development_dependencies = dependencies.select { |x| x.type == :development }

  def full_name = platform.nil? || platform == Gem::Platform::RUBY ? "#{name}-#{version}" : "#{name}-#{version}-#{platform}"
  def file_name = "#{full_name}.gem"
  def spec_name = "#{full_name}.gemspec"
  def name_tuple = [name, version, platform]

  def full_gem_path
    @full_gem_path ||= @base_dir ? File.join(@base_dir, "gems", full_name) : File.dirname(File.expand_path(loaded_from.to_s))
  end
  alias gem_dir full_gem_path
  def gems_dir = File.dirname(full_gem_path)
  def spec_file = loaded_from || File.join(@base_dir.to_s, "specifications", spec_name)
  def spec_dir = File.dirname(spec_file)
  def bin_dir = File.join(full_gem_path, bindir)
  def bin_file(name) = File.join(bin_dir, name)
  def datadir = File.join(full_gem_path, "data", name)
  def cache_file = File.join(@base_dir.to_s, "cache", file_name)
  def doc_dir(kind = nil) = File.join(*[@base_dir.to_s, "doc", full_name, kind].compact)
  def ri_dir = doc_dir("ri")

  # The directories for $LOAD_PATH. Compiled C extensions are in them, because RubyGems copies them there.
  def full_require_paths = @own ? [] : require_paths.map { |x| File.join(full_gem_path, x) }
  alias load_paths full_require_paths

  def lib_dirs_glob
    dirs = require_paths.size > 1 ? "{#{require_paths.join(",")}}" : require_paths.first
    "#{full_gem_path}/#{dirs}"
  end
  def matches_for_glob(glob) = @own ? [] : Dir[File.join(lib_dirs_glob, glob)]
  def lib_files = files.select { |f| require_paths.any? { |x| f.start_with?(x) } }

  # Whether `require file` finds something in this gem
  def contains_requirable_file?(file)
    names = file.end_with?(".rb", ".so.dll") ? [file] : file.end_with?(".so") ? [file, "#{file}.dll"] : ["#{file}.rb", "#{file}.so.dll", "#{file}.so"]
    full_require_paths.any? { |d| names.any? { |n| File.file?(File.join(d, n)) } }
  end

  def default_gem? = !!@own
  def stubbed? = @partial
  def to_spec = self
  def ignored? = false
  def missing_extensions? = false
  def __lacks_extension? = !Boule::EXTENSION_NOT_NEEDED.include?(name) && !extensions.empty? && Dir.glob(full_require_paths.map { |x| File.join(x, "**/*.so.dll") }).empty?
  def installed? = File.directory?(full_gem_path)
  def prerelease? = version.prerelease?
  def activated? = Gem.loaded_specs[name].equal?(self)
  alias activated activated?

  # The library of this name is one of Boule's. It is always in $LOAD_PATH.
  def __own! = tap { @own = true }

  def satisfies_requirement?(dependency) = name == dependency.name && dependency.requirement.satisfied_by?(version)

  # What it needs but cannot have, because another version is in use: a Hash from Gem::Specification to an Array of Gem::Dependency
  def conflicts
    return {} if @own
    wrong = runtime_dependencies.select { |x| (s = Gem.loaded_specs[x.name]) && !x.matches_spec?(s) && !(s.default_gem? && OWN.dig(x.name, 1)) }
    wrong.group_by { |x| Gem.loaded_specs[x.name] }
  end
  def has_conflicts? = !conflicts.empty?

  # Puts the gem and those that it needs into $LOAD_PATH. False if it is there already. If there are several versions of one that it needs, a
  # `require` of one of its files, or `gem`, decides later.
  def activate
    if (other = Gem.loaded_specs[name])
      return false if other.version == version
      raise Gem::LoadError.new("can't activate #{full_name}, already activated #{other.full_name}#{". Make sure all dependencies are added to Gemfile." if Gem.__bundle}").tap { |e|
        e.name = name
        e.requirement = Gem::Requirement.new("= #{version}")
      }
    end
    raise Gem::ConflictError.new(self, conflicts) if !Gem.__bundle && has_conflicts?
    Gem.loaded_specs[name] = self # already here, for gems that need each other
    begin
      runtime_dependencies.each { |x| Gem::Specification.__activate(x, later: true) } unless @own
    ensure
      Gem.loaded_specs.delete(name)
    end
    Gem.loaded_specs[name] = self
    Gem::Specification.unresolved_deps.delete(name)
    Primitive.gem_in_use(name, full_gem_path) unless @own
    Gem.add_to_load_path(*full_require_paths)
    true
  end

  def eql?(other) = self.class === other && name == other.name && version == other.version && platform == other.platform
  def hash = [name, version, platform].hash
  def <=>(other) = self.class === other ? sort_obj <=> other.sort_obj : nil
  include Comparable
  def ==(other) = eql?(other)
  def sort_obj = [name, version, platform == Gem::Platform::RUBY ? -1 : 1]

  def to_s = "#<Gem::Specification name=#{name} version=#{version}>"
  def inspect = "Gem::Specification.new do |s|\n  s.name = #{name.inspect}\n  s.version = #{version.to_s.inspect}\nend"
  def validate(*) = true

  # Runs the file of a gem of which only the first lines are known. What they say stays. Threads share these objects: @partial changes last, so that none
  # sees values that are not there yet. Two threads may both run the file. The values are the same, but a change that the program makes to them between the
  # two is lost. No Mutex, since a signal handler cannot take one.
  private def complete
    return unless __partial?
    full = self.class.load(loaded_from)
    return unless __partial?
    (LISTS + OTHERS).each { |x| instance_variable_set(:"@#{x}", full.instance_variable_get(:"@#{x}")) } if full
    Primitive.full_barrier
    @partial = false
  end

  # The barrier is for processors such as arm64, which may otherwise read the variables that the caller wants before @partial.
  private def __partial?
    partial = @partial
    Primitive.read_barrier
    partial
  end

  # For .gemspec files that use something else of RubyGems, such as an attribute that a newer version has
  private def method_missing(name, *args) = name.end_with?("=") && args.size == 1 ? args.first : super
  private def respond_to_missing?(name, all = false) = false

  def __partial(file, extensions)
    @loaded_from = file
    @base_dir = File.dirname(file, 2)
    @extensions = extensions
    @partial = true
    self
  end

  class << self
    include Enumerable

    # Reads a .gemspec. Nil, and a warning, if that is not possible.
    def load(file)
      return unless file && File.file?(file)
      # those that come with Boule are compiled
      spec = file.start_with?(Primitive.bundled_gems + "/", RbConfig::CONFIG["rubylibprefix"] + "/") ? Primitive.value_of_file(file) : TOPLEVEL_BINDING.dup.eval(File.read(file, mode: "r:UTF-8:-"), file)
      if Gem::Specification === spec
        spec.loaded_from = File.expand_path(file)
        spec
      else
        warn "[#{file}] isn't a Gem::Specification (#{spec.class} instead)."
      end
    rescue SignalException, SystemExit
      raise
    rescue SyntaxError, Exception => e
      warn "Invalid gemspec in [#{file}]: #{e.message}"
    end

    def dirs = Gem.path.map { |d| File.join(d, "specifications") }
    def dirs=(dirs)
      Gem.use_paths(*dirs)
    end

    # All installed gems, the newest version of each first. Under Bundler only those of the bundle.
    def stubs = Gem.__bundle&.values || (@stubs ||= installed(Gem.path))
    alias all stubs
    alias _all stubs
    def stubs_for(name) = Gem.__bundle ? [*Gem.__bundle[name] || (__bundler if name == "bundler")] : by_name(name)
    def each(&) = block_given? ? stubs.each(&) : to_enum(:each)
    def all_names = stubs.map(&:full_name)
    def latest_specs(prerelease = false) = stubs.reject { |s| s.prerelease? && !prerelease }.uniq(&:name)
    def latest_spec_for(name) = stubs_for(name).first

    def reset = @stubs = @names = nil

    # Runs the block as if only the gems in this directory were installed.
    def __only(place)
      before = @stubs, @names
      @stubs = (@only ||= {})[place] ||= installed([place])
      yield
    ensure
      @stubs, @names = before
    end

    # What the gems in use need, where there are several versions to choose from.
    def unresolved_deps = @unresolved_deps ||= {}

    # For a `require` that found nothing: the gems with this file among unresolved_deps, and if there are none, the first one among those that
    # they need in turn, with all on the way there.
    def __unresolved(file)
      some = unresolved_deps.values.flat_map { |x| __candidates(x) }.reject(&:has_conflicts?)
      if (spec = some.find { |s| s.contains_requirable_file?(file) })
        return [spec]
      end
      seen = {}
      ways = some.map { |s| [s] }
      while (way = ways.shift)
        next if seen[way.last.full_name]
        seen[way.last.full_name] = true
        return way.reverse if way.last.contains_requirable_file?(file)
        way.last.runtime_dependencies.each { |x| __candidates(x).each { |s| ways << [*way, s] unless s.has_conflicts? || Gem.loaded_specs[s.name] } }
      end
      []
    end

    # The best one among those that are installed, whatever the Gemfile says, or nil
    def __installed(dependency) = by_name(dependency.name).find { |s| dependency.requirement.satisfied_by?(s.version) }

    def __candidates(dependency) = find_all_by_name(dependency.name, dependency.requirement)

    def find_all_by_name(name, *requirements)
      requirement = Gem::Requirement.create(*requirements)
      stubs_for(name).select { |s| requirement.satisfied_by?(s.version) || requirement.none? }
    end
    def find_all_by_full_name(name) = stubs.select { |s| s.full_name == name }

    def find_by_name(name, *requirements)
      requirements = [Gem::Requirement.default] if requirements.empty?
      Gem::Dependency.new(name, *requirements).to_spec
    end
    def find_by_full_name(name) = find_all_by_full_name(name).first
    def find_by_path(file) = stubs.find { |s| s.contains_requirable_file?(file) }
    alias find_inactive_by_path find_by_path

    # Kernel#gem, also (with `later`) for what a gem needs. True if there was something to do. Libraries that Boule has in C# are taken whatever
    # version a gem asks for, as under Bundler, if there is no other one that works.
    def __activate(dependency, later: false)
      name = dependency.name
      __own(name).activate if !Gem.loaded_specs[name] && !Gem.__bundle && __own_loaded?(name)
      if (active = Gem.loaded_specs[name])
        return false if dependency.requirement.none? || dependency.requirement.satisfied_by?(active.version) || active.default_gem? && Gem.__bundle
        if later && active.default_gem? && OWN.dig(name, 1)
          own_instead_of(dependency)
          return false
        end
        return dependency.to_spec.activate unless Gem.__bundle # raises an error
        raise Gem::LoadError.new("can't activate #{name} (#{dependency.requirement}), already activated #{active.full_name}. Make sure all dependencies are added to Gemfile.").tap { |e|
          e.name = name
          e.requirement = dependency.requirement
        }
      end
      if Gem.__bundle && !Gem.__bundle.key?(name) && name != "bundler"
        raise Gem::LoadError.new("#{name} is not part of the bundle. Add it to your Gemfile.").tap { |e|
          e.name = name
          e.requirement = dependency.requirement
        }
      end
      if later && !Gem.__bundle && OWN.dig(name, 1) && __candidates(dependency).empty?
        own_instead_of(dependency)
        return __own(name).activate
      end
      # of a library that Boule has, too, `require` finds that one, so there is nothing to wait for
      if later && !Gem.__bundle && !OWN.key?(name) && __candidates(dependency).size > 1
        unresolved_deps[name] = unresolved_deps[name]&.merge(dependency) || dependency
        return false
      end
      dependency.to_spec.activate
    end

    # The gems in directories such as those of Gem.path. Reads only the first lines of each .gemspec.
    def installed(directories, name = nil)
      found = {}
      directories.each do |directory|
        specifications = File.join(directory, "specifications")
        files = Dir.glob(name ? "#{name}-[0-9]*.gemspec" : "*.gemspec", base: specifications)
        files.each do |file|
          spec = read_stub(File.join(specifications, file)) or next
          next if name && spec.name != name
          # A gem that CRuby comes with, or has installed, may also be in GEM_HOME with its C extension compiled for Boule
          first = found[spec.full_name]
          found[spec.full_name] = spec if !first || first.__lacks_extension? && !spec.__lacks_extension?
        end
      end
      own = own(name, found) # takes gems out of found, so it comes first
      sorted(found.values + own)
    end

    # The library of Boule with this name, or nil
    def __own(name)
      version, = OWN[name]
      new(name, version).__own! if version
    end

    # CRuby's Bundler, which `boule bundle` runs. Programs such as `rails new` look for it here to start it in a process of its own. For a `require` it has
    # no files, because programs have a small Bundler in $LOAD_PATH. Nil in a program that comes without the commands.
    def __bundler
      return @bundler if defined?(@bundler)
      place = RbConfig::CONFIG["rubylibprefix"]
      file = Dir[File.join(place, "specifications/default/bundler-[0-9]*.gemspec")].first
      @bundler = file && read_stub(file)&.tap { |spec| spec.base_dir = place }&.__own!
    end

    # Whether the program has already loaded Boule's own library, or a part of it such as json/version, where a newer gem would be possible. The files of two versions do not fit together.
    def __own_loaded?(name)
      return false unless %i[older compiled].include?(OWN.dig(name, 1))
      own = "#{File.dirname(__dir__)}/#{name}"
      $LOADED_FEATURES.any? { |x| x.start_with?(own) && x.start_with?("#{own}.rb", "#{own}.so", "#{own}/") }
    end

    private

    def own_instead_of(dependency)
      return if (@told ||= {})[dependency.name]
      @told[dependency.name] = true
      warn "warning: a gem needs #{dependency.name} (#{dependency.requirement}), but Boule uses its own #{dependency.name} #{OWN[dependency.name][0]}"
    end

    def by_name(name)
      return @stubs.select { |s| s.name == name } if @stubs
      (@names ||= {})[name] ||= installed(Gem.path, name)
    end

    def own(name, found)
      names = name ? [name] & OWN.keys : OWN.keys
      names.each { |n| found.delete_if { |_, s| s.name == n && (Boule.__own_instead?(n, s.version) || Boule.__uncompiled?(n, s.full_require_paths)) } if OWN.dig(n, 1) }
      specs = names.map { |n| __own(n) }.reject { |s| found.key?(s.full_name) }
      if [nil, "bundler"].include?(name) && __bundler
        found.delete_if { |_, s| s.name == "bundler" } # another version would run with the small one
        specs << __bundler
      end
      specs
    end

    # by name, the newest version first, and those that work everywhere before those for this platform, which have C extensions. But a gem that comes with Boule
    # goes before those of CRuby, also newer ones, which may need gems with extensions for CRuby: irb would load an rdoc that ends it. And before those
    # whose own extension could not be compiled.
    def sorted(specs)
      own = specs.filter_map { |s| s.name if s.base_dir == Primitive.bundled_gems }.to_h { |name| [name, true] }
      last = ->(s) { own[s.name] && (Gem.__for_cruby?(s.base_dir) || s.base_dir != Primitive.bundled_gems && s.__lacks_extension?) ? 1 : 0 }
      specs.sort { |a, b| a.name == b.name ? [last.(a), b.version, a.sort_obj[2]] <=> [last.(b), a.version, b.sort_obj[2]] : a.name <=> b.name }
    end

    def read_stub(file)
      lines = File.open(file, "r:UTF-8") { |f| Array.new(3) { f.gets } }
      lines.shift if lines[0]&.start_with?("# -*-")
      if lines[0]&.start_with?("# stub: ")
        name, version, platform, paths = lines[0].delete_prefix("# stub: ").chomp.split(" ", 4)
        spec = new(name, version)
        spec.platform = platform
        spec.require_paths = paths.split("\0")
        spec.__partial(file, lines[1].to_s.start_with?("# stub: ") ? lines[1].delete_prefix("# stub: ").chomp.split("\0") : [])
      elsif (spec = load(file))
        spec.base_dir = File.dirname(file, 2)
      end
      spec if spec && Gem::Platform.match_spec?(spec)
    end
  end
end
