# What a gem says about itself, in its file .gemspec. This has no part of RubyGems that builds or installs gems.
class Gem::Specification
  # The libraries that Boule has itself. Those with `true` are partly written in C in CRuby, and in C# here, so that the gem of that
  # name would not work.
  OWN = {
    "bigdecimal" => ["4.0.1", true], "cgi" => ["0.5.1", false], "date" => ["3.5.1", true], "delegate" => ["0.6.1", false],
    "digest" => ["3.2.1", true], "english" => ["0.8.1", false], "erb" => ["6.0.7", false], "etc" => ["1.4.6", true],
    "fcntl" => ["1.3.0", true], "ffi" => ["1.17.4", true], "fiddle" => ["1.1.8", true], "fileutils" => ["1.8.0", false],
    "find" => ["0.2.0", false], "forwardable" => ["1.4.0", false], "io-nonblock" => ["0.3.2", true], "io-wait" => ["0.4.0", true],
    "ipaddr" => ["1.2.8", false], "json" => ["2.18.3", true], "logger" => ["1.7.0", false], "net-http" => ["0.9.1", false],
    "net-protocol" => ["0.2.2", false], "open-uri" => ["0.5.0", false], "open3" => ["0.2.1", false], "openssl" => ["4.0.2", true],
    "optparse" => ["0.8.1", false], "ostruct" => ["0.6.3", false], "pathname" => ["0.4.0", true], "pp" => ["0.6.3", false], "prettyprint" => ["0.2.0", false],
    "pstore" => ["0.2.1", false], "psych" => ["5.3.1", true], "resolv" => ["0.7.2", false], "ruby2_keywords" => ["0.0.5", false],
    "securerandom" => ["0.4.1", false], "set" => ["1.1.2", true], "shellwords" => ["0.2.2", false], "singleton" => ["0.3.0", false],
    "stringio" => ["3.2.0", true], "strscan" => ["3.1.6", true], "tempfile" => ["0.3.1", false], "time" => ["0.4.2", false],
    "timeout" => ["0.6.0", false], "tmpdir" => ["0.3.1", false], "tsort" => ["0.2.0", false], "uri" => ["1.1.1", false],
    "weakref" => ["0.1.4", false], "yaml" => ["0.4.0", false], "zlib" => ["3.2.3", true]
  }.freeze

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

  # The directories for $LOAD_PATH. Those of compiled C extensions are missing, because Boule cannot load any.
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
    names = file.end_with?(".rb", ".so") ? [file] : ["#{file}.rb", "#{file}.so"]
    full_require_paths.any? { |d| names.any? { |n| File.file?(File.join(d, n)) } }
  end

  def default_gem? = !!@own
  def stubbed? = @partial
  def to_spec = self
  def ignored? = false
  def missing_extensions? = false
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
    wrong = runtime_dependencies.select { |x| (s = Gem.loaded_specs[x.name]) && !x.matches_spec?(s) }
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

  # Runs the file of a gem of which only the first lines are known. What they say stays.
  private def complete
    return unless @partial
    @partial = false
    full = self.class.load(loaded_from) or return
    (LISTS + OTHERS).each { |x| instance_variable_set(:"@#{x}", full.instance_variable_get(:"@#{x}")) }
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
      code = File.read(file, mode: "r:UTF-8:-")
      spec = TOPLEVEL_BINDING.dup.eval(code, file)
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
    def stubs_for(name) = Gem.__bundle ? [*Gem.__bundle[name]] : by_name(name)
    def each(&) = block_given? ? stubs.each(&) : to_enum(:each)
    def all_names = stubs.map(&:full_name)
    def latest_specs(prerelease = false) = stubs.reject { |s| s.prerelease? && !prerelease }.uniq(&:name)
    def latest_spec_for(name) = stubs_for(name).first

    def reset = @stubs = @names = nil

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

    # Kernel#gem, also for what a gem needs. True if there was something to do.
    def __activate(dependency, later: false)
      name = dependency.name
      if (active = Gem.loaded_specs[name])
        return false if dependency.requirement.none? || dependency.requirement.satisfied_by?(active.version) || active.default_gem? && Gem.__bundle
        return dependency.to_spec.activate unless Gem.__bundle # raises an error
        raise Gem::LoadError.new("can't activate #{name} (#{dependency.requirement}), already activated #{active.full_name}. Make sure all dependencies are added to Gemfile.").tap { |e|
          e.name = name
          e.requirement = dependency.requirement
        }
      end
      if Gem.__bundle && !Gem.__bundle.key?(name)
        raise Gem::LoadError.new("#{name} is not part of the bundle. Add it to your Gemfile.").tap { |e|
          e.name = name
          e.requirement = dependency.requirement
        }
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
          found[spec.full_name] ||= spec
        end
      end
      sorted(found.values + own(name, found))
    end

    # The library of Boule with this name, or nil
    def __own(name)
      version, = OWN[name]
      new(name, version).__own! if version
    end

    # Whether the gem of this name cannot be used, because Boule has the library in C#
    def __only_own?(name) = OWN.dig(name, 1) || false

    private

    def by_name(name)
      return @stubs.select { |s| s.name == name } if @stubs
      (@names ||= {})[name] ||= installed(Gem.path, name)
    end

    def own(name, found)
      names = name ? [name] & OWN.keys : OWN.keys
      names.each { |n| found.delete_if { |_, s| s.name == n } if __only_own?(n) }
      names.map { |n| __own(n) }.reject { |s| found.key?(s.full_name) }
    end

    # by name, the newest version first, and those that work everywhere before those for this platform, which have C extensions
    def sorted(specs) = specs.sort { |a, b| a.name == b.name ? [b.version, a.sort_obj[2]] <=> [a.version, b.sort_obj[2]] : a.name <=> b.name }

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
