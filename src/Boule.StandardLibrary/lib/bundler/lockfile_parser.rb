# Reads Gemfile.lock.
class Bundler::LockfileParser
  # type is "GEM", "GIT", "PATH" or "PLUGIN SOURCE"
  Source = Struct.new(:type, :options) do
    def remote = options["remote"]
    def path? = type == "PATH"
    def git? = type == "GIT"
  end

  # platform is nil for a gem that works everywhere
  Locked = Struct.new(:name, :version, :platform, :dependencies, :source) do
    def full_name = [name, version, platform].compact.join("-")
    def to_s = "#{name} (#{[version, platform].compact.join("-")})"
  end

  attr_reader :sources, :specs, :dependencies, :platforms, :bundler_version, :ruby_version

  def initialize(text)
    if text.match?(/^(<<<<<<<|=======|>>>>>>>|\|\|\|\|\|\|\|)/)
      raise Bundler::LockfileError, "Your lockfile contains merge conflicts.\nRun `git checkout HEAD -- Gemfile.lock` first to get a clean lock."
    end
    @sources = []
    @specs = []
    @dependencies = {}
    @platforms = []
    section = nil
    text.each_line(chomp: true) do |line|
      next if line.empty?
      if line.start_with?(/\S/)
        section = line
        @sources << Source.new(line, {}) if ["GEM", "GIT", "PATH", "PLUGIN SOURCE"].include?(line)
        next
      end
      case section
      when "GEM", "GIT", "PATH", "PLUGIN SOURCE" then read_source(line)
      when "PLATFORMS" then @platforms << Gem::Platform.new(line.strip)
      when "DEPENDENCIES" then read_dependency(line)
      when "RUBY VERSION" then @ruby_version = line.strip
      when "BUNDLED WITH" then @bundler_version = Gem::Version.create(line.strip)
      end
    end
  end

  private

  def read_source(line)
    case line
    when /\A  (\w+): (.*)\z/
      name, value = $1, $2
      options = @sources.last.options
      value = value == "true" if value == "true" || value == "false"
      options[name] = options.key?(name) ? [*options[name], value] : value
    when /\A {4}(\S+) \((.*)\)\z/
      name, version = $1, $2
      version, platform = version.split("-", 2)
      @specs << Locked.new(name, Gem::Version.create(version), platform && Gem::Platform.new(platform), [], @sources.last)
    when /\A {6}(\S+?)!?(?: \((.*)\))?\z/
      @specs.last.dependencies << Gem::Dependency.new($1, *$2&.split(", "))
    end
  end

  def read_dependency(line)
    return unless line =~ /\A  ([^\s!]+)(?: \((.*)\))?!?\z/ # with ! it comes from git or a path
    @dependencies[$1] = Gem::Dependency.new($1, *$2&.split(", "))
  end
end
