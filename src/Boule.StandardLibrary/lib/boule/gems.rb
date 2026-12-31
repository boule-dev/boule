# RubyGems, as far as programs use it while they run: versions, installed gems, `gem` and `Gem.loaded_specs`. The commands `boule gem` and
# `boule bundle` use CRuby's RubyGems instead (see original_rubygems.rb). This finds the gems that they install, and those of an installed CRuby.
module Gem
  VERSION = "4.0.20" # of the RubyGems that this Ruby comes with
  WIN_PATTERNS = [/bccwin/, /cygwin/, /djgpp/, /mingw/, /mswin/, /wince/].freeze

  library = File.dirname(__dir__)
  autoload :Deprecate, "#{library}/rubygems/deprecate.rb"
  autoload :Version, "#{library}/rubygems/version.rb"
  autoload :Requirement, "#{library}/rubygems/requirement.rb"
  autoload :Platform, "#{library}/rubygems/platform.rb"
  autoload :Dependency, "#{library}/rubygems/dependency.rb"
  autoload :Specification, "#{library}/rubygems/specification.rb"
  %i[LoadError MissingSpecError MissingSpecVersionError ConflictError ErrorReason PlatformMismatch SourceFetchProblem].each do |name|
    autoload name, "#{library}/rubygems/errors.rb"
  end

  Exception = Class.new(RuntimeError)
  ENGINE = RUBY_ENGINE # mkmf changes it
  private_constant :ENGINE
  @loaded_specs = {}
  @lock = Mutex.new
  @asked = false

  class << self
    # The gems in use, by name.
    attr_reader :loaded_specs

    # The gems that `gem` and `require` may use, or nil for all that are installed. Set by Bundler.
    attr_reader :__bundle

    def ruby_version = @ruby_version ||= Gem::Version.new(RUBY_VERSION.dup)
    def rubygems_version = @rubygems_version ||= Gem::Version.new(VERSION)
    def ruby_api_version = RbConfig::CONFIG["ruby_version"]
    alias extension_api_version ruby_api_version
    def ruby_engine = ENGINE
    def ruby = RbConfig.ruby
    def target_rbconfig = RbConfig::CONFIG
    def win_platform? = !!File::ALT_SEPARATOR
    def java_platform? = false
    def solaris_platform? = false
    def freebsd_platform? = RUBY_PLATFORM.include?("freebsd")
    def platforms = @platforms ||= [Gem::Platform::RUBY, Gem::Platform.local]
    attr_writer :platforms
    def suffixes = @suffixes ||= ["", ".rb", *RbConfig::CONFIG.values_at("DLEXT", "DLEXT2").map { |x| ".#{x}" }].freeze
    def suffix_pattern = "{#{suffixes.join(",")}}"
    def source_date_epoch_string = ENV["SOURCE_DATE_EPOCH"] || "315619200"
    def source_date_epoch = Time.at(source_date_epoch_string.to_i).utc.freeze
    def sources = ["https://rubygems.org/"]
    def host = "https://rubygems.org"
    def binary_mode = "rb"
    def bindir(directory = dir) = File.join(directory, "bin")
    def read_binary(path) = File.binread(path)
    def user_home = Dir.home

    # Where gems are installed, the most important directory first.
    def path = @path ||= find_paths
    def dir = @dir || (path; @dir)
    alias default_dir dir
    def default_path = path.dup

    def paths = self

    # Takes GEM_HOME and GEM_PATH from a Hash.
    def paths=(env)
      clear_paths
      @path = find_paths(ENV.to_h.merge(env.compact))
    end

    def use_paths(home, *paths)
      clear_paths
      @dir = home
      @path = [home, *paths].flatten.compact.uniq
    end

    def clear_paths
      @path = @dir = nil
      Gem::Specification.reset
    end
    alias refresh clear_paths

    def user_dir = __user_dir(ENGINE)

    # Where the gems are that come with Boule but count as installed ones, or nil in a program without them
    def __bundled_dir = (dir = Primitive.bundled_gems) && File.directory?(dir) ? dir : nil

    # Whether a directory with gems is one that belongs to CRuby and that nobody has asked for
    def __for_cruby?(directory) = !!@for_cruby&.include?(directory)

    # Where the gems are that the user has installed for a Ruby
    def __user_dir(engine)
      old = File.join(Dir.home, ".gem")
      base = File.directory?(old) ? old : File.join(ENV["XDG_DATA_HOME"] || File.join(Dir.home, ".local", "share"), "gem")
      __version_directory(File.join(base, engine))
    end

    # Gems for another version of Ruby are fine as long as there are none for this one, since C extensions do not work anyway.
    def __version_directory(base)
      wanted = File.join(base, ruby_api_version)
      return wanted if File.directory?(wanted)
      others = Dir.children(base).grep(/\A\d+\.\d+\.\d+\z/) rescue []
      others.empty? ? wanted : File.join(base, others.max_by { |v| v.split(".").map(&:to_i) })
    end

    # Asks CRuby's `gem` where gems are. That takes a moment, so it is for when one is missing. True if there are new places.
    def __ask_ruby
      return false if @asked || ENV["GEM_HOME"] || ENV["GEM_PATH"] || Primitive.ignores_installed_gems
      @asked = true
      ruby = __program("ruby") or return false
      found = IO.respond_to?(:popen) ? IO.popen({ "RUBYOPT" => nil }, [ruby, "-e", "puts Gem.path"], &:read) : `ruby -e "puts Gem.path" 2>#{File::NULL}`
      more = found.lines(chomp: true).select { |x| File.directory?(x) } - path
      return false if more.empty?
      @for_cruby = [*@for_cruby, *more]
      @path = path + more
      Gem::Specification.reset
      true
    rescue SystemCallError
      false
    end

    # The gems of the Gemfile, by name
    def __bundle=(bundle)
      require "boule/own_gems"
      @__bundle = bundle
      bundle ? Boule.__only_bundle(bundle.keys) : Primitive.hide_libraries([], [], nil)
    end

    # For Binding#irb: puts a gem into $LOAD_PATH that the Gemfile does not name, with those that it needs, as CRuby's Gem::BUNDLED_GEMS.force_activate does
    def __force_activate(name)
      if __in_program?
        raise ::LoadError, "binding.irb needs the gem irb, which is not in this program. Add `gem \"irb\"` to its Gemfile and build it again", cause: nil
      end
      bundle = __bundle or return
      found = bundle.dup
      wanted = [Gem::Dependency.new(name)]
      while (dependency = wanted.shift)
        if (spec = found[dependency.name])
          next if dependency.requirement.satisfied_by?(spec.version) || spec.default_gem?
        else
          spec = Gem::Specification.__installed(dependency)
        end
        return warn("Failed to activate #{name}, please install it with 'gem install #{name}'") if !spec || found[spec.name]
        found[spec.name] = spec
        wanted.concat(spec.runtime_dependencies)
      end
      self.__bundle = found
      Gem::Specification.__activate(Gem::Dependency.new(name))
    end

    # Whether this is a program that was built from a Ruby project with a Gemfile
    def __in_program? = !!(place = Primitive.program_directory) && File.file?("#{place}/vendor/boule/gems/bundle")

    # Finds the best installed gem for a file, for a `require` that found nothing. True if there is one, and its files are now in $LOAD_PATH.
    def try_activate(file)
      return __use_original(file) if file.start_with?("bundler/", "rubygems/") && __original?(file)
      return false if __bundle
      return @lock.synchronize { try_activate(file) } unless @lock.owned?
      wanted = Gem::Specification.__unresolved(file)
      if wanted.empty?
        spec = Gem::Specification.find_by_path(file) or return false
        # Another thread may have been faster. If the file is in another version than the one in use, it stays missing
        if (active = loaded_specs[spec.name])
          return active.contains_requirable_file?(file)
        end
        wanted = [spec]
      end
      wanted.each(&:activate)
      true
    end

    # Whether this is a file of CRuby's RubyGems or Bundler that the small ones do not have
    def __original?(file) = File.file?(File.join(RbConfig::CONFIG["rubylibprefix"], "lib", file.end_with?(".rb") ? file : "#{file}.rb"))

    # A class or module of CRuby's Gem or Bundler that the small one does not have, such as Bundler::GemHelper. Most have a file of their own.
    def __original_for(space, name)
      file = "#{space == "Gem" ? "rubygems" : "bundler"}/#{name.to_s.gsub(/(?<=[A-Z])(?=[A-Z][a-z])|(?<=[a-z\d])(?=[A-Z])/, "_").downcase}"
      return false unless __original?(file)
      __use_original(file)
      Object.const_get(space).const_get(name)
    end

    def const_missing(name) = __original_for("Gem", name) || super

    def __use_original(file)
      @lock.synchronize { require "boule/original_in_program" }
      # As RubyGems does in its `require`, which this one was not yet: the newest Bundler that is installed
      spec = Gem.find_unresolved_default_spec(file) and Kernel.__send__(:gem, spec.name, Gem::Requirement.default_prerelease)
      require "boule/original_bundler" if file.start_with?("bundler/")
      true
    end

    # The same for a .NET program that embeds Ruby: only with the gems that come with Boule, also for what they need, whatever is installed
    def __try_activate_bundled(file)
      return false if __bundle || !(place = __bundled_dir)
      return @lock.synchronize { __try_activate_bundled(file) } unless @lock.owned?
      Gem::Specification.__only(place) { try_activate(file) }
    end

    # For a file that is nowhere: what to say about the gem in use whose C extension it may be. Not each_value, because other threads may add gems meanwhile
    def __extension_for(file)
      name = "#{file.tr("-/", "__")}_"
      spec = loaded_specs.values.find { |s| name.start_with?("#{s.name.tr("-", "_")}_") && (!s.extensions.empty? || s.platform != Gem::Platform::RUBY) } or return
      again = "; `boule #{ENV["BUNDLE_GEMFILE"] ? "bundle" : "gem"} pristine #{spec.name}` compiles it, or says why it cannot" unless spec.extensions.empty?
      "#{spec.full_name} is installed without its C extension#{again}"
    end

    # The gems in DLLs that were built from Ruby projects are in use from the start.
    def __add_packed
      Primitive.packed_gems.group_by(&:first).each do |place, gems|
        path.unshift(place) unless path.include?(place)
        names = gems.map(&:last)
        Gem::Specification.installed([place]).each do |spec|
          loaded_specs[spec.name] ||= spec if !spec.default_gem? && names.include?(spec.full_name)
        end
      end
      Gem::Specification.reset
    end

    # Kernel#gem
    def __gem(name, requirements)
      raise ArgumentError, "Gem name argument (nil) must be a String" if name.nil?
      dependency = Gem::Dependency === name ? name : Gem::Dependency.new(name, *requirements)
      return Gem::Specification.__activate(dependency) if @lock.owned? # from a .gemspec
      @lock.synchronize do
        # Another thread may just have put CRuby's RubyGems here
        return Gem::Specification.__activate(dependency) if Gem::Specification.respond_to?(:__activate)
      end
      Kernel.__send__(:gem, name, *requirements)
    end

    def load_path_insert_index = $LOAD_PATH.index { |x| File.expand_path(x.to_s) == RbConfig::CONFIG["rubylibdir"] }

    def add_to_load_path(*paths)
      if (index = load_path_insert_index)
        $LOAD_PATH.insert(index, *paths)
      else
        $LOAD_PATH.unshift(*paths)
      end
    end

    # The files with such a name in $LOAD_PATH and in all gems, for programs that look for plugins.
    def find_files(glob, check_load_path = true)
      files = check_load_path ? $LOAD_PATH.flat_map { |d| Dir["#{glob}#{suffix_pattern}", base: d].map { |f| File.expand_path(f, d) }.select { |f| File.file?(f) } } : []
      (files + Gem::Specification.flat_map { |s| s.matches_for_glob("#{glob}#{suffix_pattern}") }).uniq
    end

    def find_latest_files(glob, check_load_path = true)
      files = check_load_path ? $LOAD_PATH.flat_map { |d| Dir["#{glob}#{suffix_pattern}", base: d].map { |f| File.expand_path(f, d) }.select { |f| File.file?(f) } } : []
      (files + Gem::Specification.latest_specs(true).flat_map { |s| s.matches_for_glob("#{glob}#{suffix_pattern}") }).uniq
    end

    # The path of a program of a gem, whose gem is activated. The scripts in the directory bin of an installation call these.
    def bin_path(name, program = nil, *requirements)
      requirements = [">= 0"] if requirements.empty?
      spec = loaded_specs[name] || Gem::Dependency.new(name, *requirements).to_spec
      program ||= spec.executable
      unless spec.executables.include?(program)
        raise Gem::Exception, "can't find executable #{program} for gem #{name}"
      end
      spec.activate
      spec.bin_file(program)
    end
    alias activate_bin_path bin_path

    def activate_and_load_bin_path(name, program = nil, *requirements) = Kernel.load(bin_path(name, program, *requirements))

    def use_gemdeps(path = nil) = nil
    def load_yaml = require("yaml")
    def install(*) = raise(NotImplementedError, "A program cannot install gems. Use `boule gem install`")

    # A program in PATH
    def __program(name)
      names = win_platform? ? ["#{name}.exe", "#{name}.bat", "#{name}.cmd"] : [name]
      ENV["PATH"].to_s.split(File::PATH_SEPARATOR).each do |directory|
        names.each do |n|
          file = File.join(directory, n)
          return file if File.file?(file) && File.executable?(file)
        end
      end
      nil
    end

    private

    def find_paths(env = ENV)
      home, path = env["GEM_HOME"].to_s, env["GEM_PATH"].to_s
      @dir = home.empty? ? user_dir : File.expand_path(home)
      return [*__bundled_dir] if env.equal?(ENV) && Primitive.ignores_installed_gems # unless the program asks for a place with Gem.paths=
      found = path.split(File::PATH_SEPARATOR).map { |x| File.expand_path(x) }
      # GEM_PATH replaces the places that everybody uses, unless it ends with a colon
      if path.empty? || path.end_with?(File::PATH_SEPARATOR)
        cruby = [__user_dir("ruby"), *system_dir]
        @for_cruby = cruby - found - [@dir]
        found.push(user_dir, *__bundled_dir, *cruby)
      end
      (found << @dir).uniq
    end

    # Where the CRuby that is in PATH installs gems, if it is an ordinary installation
    def system_dir
      ruby = __program("ruby") or return
      gems = File.join(File.dirname(File.realpath(ruby), 2), "lib", "ruby", "gems")
      __version_directory(gems) if File.directory?(gems)
    end
  end
end

Gem.__add_packed unless Primitive.packed_gems.empty?
if Gem.__in_program?
  # This is only called for a file that is missing. The Gemfile may have to name its gem, also if the program does not use Bundler
  Primitive.hide_libraries([], [], lambda do |feature|
    require "boule/own_gems"
    Boule.__warn_of_missing(feature, Gem.loaded_specs)
  end)
end
