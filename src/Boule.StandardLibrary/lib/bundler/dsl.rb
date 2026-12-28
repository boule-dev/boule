# Runs a Gemfile, to know which gems are in which group and what Bundler.require loads.
class Bundler::Dependency < Gem::Dependency
  attr_reader :autorequire, :groups, :platforms, :source_options

  def initialize(name, version, options = {})
    super(name, *version)
    @autorequire = [*options["require"]] if options.key?("require") && options["require"] != nil
    @autorequire = [] if options.key?("require") && !options["require"]
    @groups = options["group"] || [:default]
    @platforms = options["platforms"] || []
    @included = options.fetch("should_include", true)
    @env = options["env"]
    @development = options["development"]
    @source_options = options.slice("path", "git")
  end

  def gemspec_dev_dep? = !!@development

  # Whether it is for this machine
  def should_include? = !!@included && current_env? && current_platform?

  def current_env?
    case @env
    when nil then true
    when Hash then @env.all? { |k, v| ENV[k.to_s] && (v.is_a?(String) ? ENV[k.to_s] == v : ENV[k.to_s] =~ v) }
    else !!ENV[@env.to_s]
    end
  end

  def current_platform? = platforms.empty? || platforms.any? { |x| Bundler.current_ruby.send(:"#{x}?") }
end

# What `platforms:` means here. Boule is not :mri, which gems need that use the inside of CRuby, such as debuggers.
class Bundler::CurrentRuby
  KINDS = { ruby: true, mri: false, rbx: false, jruby: false, truffleruby: false, maglev: false, windows: nil, mswin: nil, mswin64: nil, mingw: nil, x64_mingw: nil }.freeze
  VERSIONS = [*18..27, *30..34, *40..41].map { |v| v.digits.reverse.join(".") } + %w[1 2 3 4]
  private_constant :KINDS, :VERSIONS

  KINDS.each { |kind, answer| define_method(:"#{kind}?") { answer.nil? ? Gem.win_platform? : answer } }
  VERSIONS.each do |version|
    digits = version.delete(".")
    define_method(:"on_#{digits}?") { RUBY_VERSION.start_with?("#{version}.") }
    KINDS.each_key { |kind| define_method(:"#{kind}_#{digits}?") { send(:"#{kind}?") && send(:"on_#{digits}?") } }
  end
end

class Bundler::Dsl
  # files: those that were read, for the build of a Ruby project
  attr_reader :dependencies, :optional_groups, :ruby_version, :files

  def self.evaluate(gemfile, lockfile = nil, unlock = nil) = new.tap { |x| x.eval_gemfile(gemfile) }

  def initialize
    @dependencies = []
    @optional_groups = []
    @files = []
    @groups = []
    @conditions = []
    @platforms = []
    @git_sources = {}
    @source = {}
    @env = nil
    @gemfile = nil
    git_source(:github) { |x| "https://github.com/#{x.include?("/") ? x : "#{x}/#{x}"}.git" }
    git_source(:gist) { |x| "https://gist.github.com/#{x}.git" }
    git_source(:bitbucket) { |x| "https://bitbucket.org/#{x.include?("/") ? x : "#{x}/#{x}"}.git" }
    git_source(:gitlab) { |x| "https://gitlab.com/#{x.include?("/") ? x : "#{x}/#{x}"}.git" }
  end

  def eval_gemfile(gemfile, contents = nil)
    before = @gemfile
    @gemfile = File.expand_path(gemfile, before && File.dirname(before))
    @files << @gemfile
    contents ||= File.read(@gemfile, mode: "r:UTF-8")
    BasicObject.instance_method(:instance_eval).bind_call(self, contents, @gemfile, 1) # a direct call could not be compiled in advance
  rescue Bundler::BundlerError, SystemExit, SignalException
    raise
  rescue ScriptError, StandardError => e
    raise Bundler::GemfileError, "There was an error parsing `#{File.basename(@gemfile)}`: #{e.message}. Bundler cannot continue.\n#{e.backtrace&.first}"
  ensure
    @gemfile = before
  end

  def gem(name, *args)
    raise Bundler::GemfileError, %(You need to specify gem names as Strings. Use 'gem "#{name}"' instead) if name.is_a?(Symbol)
    options = args.last.is_a?(Hash) ? args.pop.transform_keys(&:to_s) : {}
    git = @git_sources.keys.find { |x| options.key?(x) }
    if git
      found = @git_sources[git].call(options[git])
      options["git"] = found.is_a?(Hash) ? found["git"] || found[:git] : found
    end
    options["path"] = File.expand_path(options["path"].to_s, File.dirname(@gemfile)) if options["path"]
    groups = [*@groups, *options["group"], *options["groups"]].map(&:to_sym)
    condition = [*@conditions, *options["install_if"]].all? { |x| x.respond_to?(:call) ? x.call : x }
    add_dependency(name, args, options.merge(
      **@source.reject { |k, _| options.key?(k) },
      "group" => groups.empty? ? [:default] : groups,
      "platforms" => [*@platforms, *options["platform"], *options["platforms"]].map(&:to_sym),
      "should_include" => condition,
      "env" => options["env"] || @env
    ))
  end

  def gemspec(options = {})
    directory = File.expand_path(options[:path] || ".", File.dirname(@gemfile))
    specs = Dir[File.join(directory, "{,*}.gemspec")].filter_map { |x| Bundler.load_gemspec(x) }
    specs.select! { |x| x.name == options[:name].to_s } if options[:name]
    raise Bundler::InvalidOption, "There are no gemspecs at #{directory}" if specs.empty?
    if specs.uniq { |x| [x.name, x.version] }.size > 1
      raise Bundler::InvalidOption, "There are multiple gemspecs at #{directory}. Please use the :name option to specify which one should be used"
    end
    spec = specs.first
    add_dependency(spec.name, [], "path" => directory)
    spec.development_dependencies.each do |x|
      add_dependency(x.name, x.requirement.as_list, "group" => [options[:development_group] || :development], "development" => true)
    end
  end

  def source(name, options = {}) = block_given? ? within({}) { yield } : nil
  def git_source(name, &block)
    @git_sources[name.to_s] = block
  end
  def path(path, options = {}, &) = within("path" => File.expand_path(path.to_s, File.dirname(@gemfile)), &)
  def git(uri, options = {}, &) = within("git" => uri, &)
  def github(repository, options = {}, &) = within("git" => @git_sources["github"].call(repository), &)

  def group(*names, optional: false)
    names = names.map(&:to_sym)
    @groups.concat(names)
    @optional_groups |= names if optional
    yield
  ensure
    @groups.pop(names.size)
  end

  def platforms(*names)
    @platforms.concat(names)
    yield
  ensure
    @platforms.pop(names.size)
  end
  alias platform platforms

  def install_if(*conditions)
    @conditions.concat(conditions)
    yield
  ensure
    @conditions.pop(conditions.size)
  end

  def env(name)
    before, @env = @env, name
    yield
  ensure
    @env = before
  end

  # The Ruby that the program needs. The patch level does not count.
  def ruby(*versions, file: nil, engine: nil, engine_version: nil, patchlevel: nil)
    raise Bundler::GemfileError, "Please define :engine_version" if engine && !engine_version
    raise Bundler::GemfileError, "Please define :engine" if engine_version && !engine
    versions = versions.flatten
    if file
      raise Bundler::GemfileError, "Do not pass version argument when using :file option" unless versions.empty?
      versions = [version_in(file)]
    end
    @ruby_version = [versions.map { |x| x.to_s.tr("-", ".") }, engine&.to_s, [*engine_version].map(&:to_s)]
  end

  # Only `bundle install` needs these
  def plugin(*, **) = nil
  def lockfile(*) = nil

  def method_missing(name, *) = raise(Bundler::GemfileError, "Undefined local variable or method `#{name}' for Gemfile")
  def respond_to_missing?(name, all = false) = false

  private

  # The version in a file such as .ruby-version (3.4.1 or ruby-3.4.1), .tool-versions (ruby 3.4.1) or mise.toml (ruby = "3.4.1")
  def version_in(file)
    text = File.read(@files.push(File.expand_path(file, File.dirname(@gemfile))).last)
    text[/^ruby[\s-]*(?:=\s*)?["']?([^\s#"']+)/, 1] || text.strip
  rescue Errno::ENOENT
    raise Bundler::GemfileError, "Could not find version file #{file}"
  end

  def within(source)
    before, @source = @source, source
    yield
  ensure
    @source = before
  end

  def add_dependency(name, version, options)
    dependency = Bundler::Dependency.new(name, version, options)
    if (known = @dependencies.find { |x| x.name == name })
      # what the Gemfile says itself is more important than the gemspec
      return if dependency.gemspec_dev_dep?
      if !known.gemspec_dev_dep? && known.requirement != dependency.requirement
        raise Bundler::GemfileError, "You cannot specify the same gem twice with different version requirements.\n" \
          "You specified: #{name} (#{known.requirement}) and #{name} (#{dependency.requirement})"
      end
      @dependencies.delete(known) if known.gemspec_dev_dep?
    end
    @dependencies << dependency
  end
end
