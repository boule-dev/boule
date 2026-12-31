# Bundler, as far as programs use it while they run. It reads Gemfile and Gemfile.lock and finds the gems that `boule bundle install`
# or CRuby's has installed. It installs and changes nothing.
require "rubygems" unless defined?(Gem) # with --disable-gems

module Bundler
  autoload :Dsl, "#{__dir__}/bundler/dsl.rb"
  autoload :Dependency, "#{__dir__}/bundler/dsl.rb"
  autoload :CurrentRuby, "#{__dir__}/bundler/dsl.rb"
  autoload :LockfileParser, "#{__dir__}/bundler/lockfile_parser.rb"
  autoload :Runtime, "#{__dir__}/bundler/runtime.rb"
  autoload :Settings, "#{__dir__}/bundler/settings.rb"

  class BundlerError < StandardError
    def status_code = 1
  end
  { GemfileError: 4, GemNotFound: 7, GemfileNotFound: 10, GitError: 11, PathError: 13, GemspecError: 14, InvalidOption: 15,
    RubyVersionMismatch: 18, LockfileError: 20, GemfileLockNotFound: 22 }.each do |name, code|
    const_set(name, Class.new(BundlerError) { define_method(:status_code) { code } })
  end
  GemfileEvalError = Class.new(GemfileError)

  class GemRequireError < BundlerError
    attr_reader :orig_exception

    def initialize(error, message)
      super("#{message}\nGem Load Error is: #{error.message}\nBacktrace for gem load error is:\n#{error.backtrace&.join("\n")}\nBundler Error Backtrace:\n")
      @orig_exception = error
    end

    def status_code = 24
  end

  ORIGINAL_ENV = ENV.to_h.freeze

  class << self
    # Puts the gems of all groups into $LOAD_PATH, or only of those given. After all groups there is nothing to add: those that are left out,
    # with BUNDLE_WITHOUT for example, stay so.
    def setup(*groups)
      return @setup if @setup
      load.setup(*groups)
      @setup = load if groups.empty?
      load
    end

    # Requires the gems of some groups, by default those outside of any.
    def require(*groups) = setup(*groups).require(*groups)

    def load = @load ||= Runtime.new(__gemfile!, __lockfile)
    alias definition load
    def locked_gems = @load&.locked || (@locked_gems ||= File.file?(__lockfile) ? LockfileParser.new(File.read(__lockfile)) : nil)

    def settings = @settings ||= Settings.new((file = __gemfile) && File.dirname(file))
    def current_ruby = @current_ruby ||= CurrentRuby.new
    def rubygems = Gem
    def frozen_bundle? = true
    def ruby_scope = "#{Gem.ruby_engine}/#{Gem.ruby_api_version}"
    def user_home = Pathname.new(Dir.home)
    def local_platform = Gem::Platform.local

    def default_gemfile = Pathname.new(__gemfile!)
    def default_lockfile = Pathname.new(__lockfile)
    def root = default_gemfile.dirname
    def app_config_path = Pathname.new(ENV["BUNDLE_APP_CONFIG"] || ".bundle").expand_path(root)

    # Where the gems of the project are
    def bundle_path = Pathname.new(__bundle_path)
    def install_path = bundle_path.join("bundler", "gems")
    def specs_path = bundle_path.join("specifications")
    def use_system_gems? = !settings.path

    # Reads a .gemspec in its own directory, because it may use `git ls-files` or Dir[]. Nil if there is none.
    def load_gemspec(file, validate = false)
      file = File.expand_path(file.to_s)
      (@gemspecs ||= {}).fetch(file) do
        @gemspecs[file] = Dir.chdir(File.dirname(file)) { Gem::Specification.load(file) } if File.file?(file)
      end
    end

    # The environment before Bundler changed it
    def original_env = ORIGINAL_ENV.dup
    def unbundled_env
      env = original_env
      env.delete_if { |k, _| k.start_with?("BUNDLE_") || k == "BUNDLER_VERSION" || k == "BUNDLER_SETUP" }
      if (options = env["RUBYOPT"])
        options = options.split(" ").reject { |x| x.match?(%r{\A-r.*bundler/setup\z}) }.join(" ")
        options.empty? ? env.delete("RUBYOPT") : env["RUBYOPT"] = options
      end
      env
    end
    def with_original_env(&) = with_env(original_env, &)
    def with_unbundled_env(&) = with_env(unbundled_env, &)
    def original_system(*) = with_original_env { Kernel.system(*) }
    def unbundled_system(*) = with_unbundled_env { Kernel.system(*) }

    def reset!
      @setup = @load = @locked_gems = @settings = @bundle_path = @gemspecs = nil
      Gem.__bundle = nil
    end

    # The Gemfile of this directory or of one around it, or nil
    def __gemfile
      return __program_gemfile if __program_gemfile
      given = ENV["BUNDLE_GEMFILE"].to_s
      return File.expand_path(given) unless given.empty?
      directory = Dir.pwd
      loop do
        %w[gems.rb Gemfile].each { |x| return File.join(directory, x) if File.file?(File.join(directory, x)) }
        above = File.dirname(directory)
        return if above == directory
        directory = above
      end
    end

    # That of a program built from a Ruby project. The build has found its gems, and they are in use from the start. Without `bundle` it was
    # built without gems (PackGems), and a Gemfile there is only a data file.
    def __program_gemfile
      return @program_gemfile if defined?(@program_gemfile)
      directory = Primitive.program_directory
      @program_gemfile = directory && File.file?("#{directory}/vendor/boule/gems/bundle") ? "#{directory}/Gemfile" : nil
    end

    # These are what the program itself gets as a Pathname, whose class takes a moment to load.
    def __gemfile! = __gemfile || raise(GemfileNotFound, "Could not locate Gemfile")
    def __lockfile = ENV["BUNDLE_LOCKFILE"].to_s.then { |given| given.empty? || __program_gemfile ? __lockfile_for(__gemfile!) : File.expand_path(given) }
    def __bundle_path
      @bundle_path ||=
        if (path = settings.path)
          path = File.expand_path(path, File.dirname(__gemfile!))
          Gem.__version_directory(File.join(path, [Gem.ruby_engine, "ruby"].find { |x| File.directory?(File.join(path, x)) } || Gem.ruby_engine))
        else
          Gem.dir
        end
    end

    def __lockfile_for(gemfile) = File.basename(gemfile) == "gems.rb" ? gemfile.sub(/\.rb\z/, ".locked") : "#{gemfile}.lock"

    def const_missing(name) = Gem.respond_to?(:__original_for) && Gem.__original_for("Bundler", name) || super

    private

    def with_env(env)
      before = ENV.to_h
      ENV.replace(env)
      yield
    ensure
      ENV.replace(before)
    end
  end
end

require "bundler/version"
