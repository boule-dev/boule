# What is different when CRuby's RubyGems and Bundler run on Boule. RubyGems loads this file because of RUBY_ENGINE.
require "boule/own_gems"
require "rubygems/ext"

module Gem
  # Gems go to the user's directory, because they do not belong to one copy of Boule. CRuby has another one: a gem that Boule has installed
  # may lack the C extension that CRuby needs.
  def self.default_dir = user_dir
  def self.default_path = [user_dir, Primitive.bundled_gems] # the second one has the gems that come with Boule, such as csv and irb
  def self.default_bindir = File.join(default_dir, "bin")
  def self.default_specifications_dir = File.join(RbConfig::CONFIG["rubylibprefix"], "specifications", "default")

  # Its RubyGems and Bundler belong to a version of Boule: a newer one from rubygems.org lacks what they need here, and would mix with these files.
  self.disable_system_update_message = "Boule comes with its own RubyGems. To get a newer one, update Boule itself."

  # Making documents takes many times as long as installing, and few people read them there.
  def self.platform_defaults = { "install" => "--no-document", "update" => "--no-document" }

  # CRuby loads the plugin of its RDoc with every command. That takes a while, so here RDoc only comes when there is something to do. The plugin of
  # another version that is installed has been loaded before, and does it itself.
  def self.boule_rdoc_plugin? = $LOADED_FEATURES.any? { |file| file.match?(%r{/rdoc-[^/]+/lib/rubygems_plugin\.rb\z}) }
  done_installing do |installer, specs|
    next if boule_rdoc_plugin? || Array(installer.document).empty?
    require "rdoc/rubygems_hook"
    ::RDoc::RubyGemsHook.generate(installer, specs)
  end
  pre_uninstall do |uninstaller|
    next if boule_rdoc_plugin? || !File.directory?(uninstaller.spec.doc_dir)
    require "rdoc/rubygems_hook"
    ::RDoc::RubyGemsHook.remove(uninstaller)
  end

  Specification.singleton_class.prepend(Module.new do
    # These files are compiled in advance. There are too many to compile them each time.
    def load(file)
      return super unless file.is_a?(String) && file.start_with?(Gem.default_specifications_dir + "/", Primitive.bundled_gems + "/")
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
      # Those that come with Boule have theirs in lib. There is no extension_dir with a gem.build_complete, for which RubyGems looks
      def missing_extensions? = base_dir == Primitive.bundled_gems ? false : super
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

  # `gem pristine` would download the gems that come with Boule, and write over what Boule has changed in them. They change only with Boule.
  module KeepBouleGems
    def execute
      return super if options[:install_dir]
      own, others = Specification.specification_record.partition { |x| x.default_gem? || x.base_dir == Primitive.bundled_gems }
      if options[:all]
        return say("There are no gems to restore: those that come with Boule stay as they are") if others.empty?
      elsif (args = options[:args]) && !(skipped = own.select { |x| args.include?(x.name) && others.none? { |y| y.name == x.name } }).empty?
        skipped.each { |x| say("Skipped #{x.full_name}, it comes with Boule") }
        options[:args] = args - skipped.map(&:name)
        return if options[:args].empty?
      end
      Specification.boule_only_once(SpecificationRecord.new([]).tap { |x| x.all = others })
      super
    end
  end
  private_constant :KeepBouleGems

  Specification.singleton_class.prepend(Module.new do
    # The next one who asks gets this record: compiling an extension may need rake, which comes with Boule
    def boule_only_once(record) = @boule_record = record
    def specification_record
      return super unless @boule_record
      @boule_record.tap { @boule_record = nil }
    end
  end)

  module Commands
    # The command is loaded when it is used
    def self.const_added(name)
      super
      PristineCommand.prepend(KeepBouleGems) if name == :PristineCommand
    end
  end

  class Ext::Builder
    BOULE_LOCKS = Hash.new { |all, directory| all[directory] = Mutex.new }
    BOULE_LOCK = Mutex.new
    private_constant :BOULE_LOCKS, :BOULE_LOCK

    prepend(Module.new do
      # Boule has some of the libraries itself. Boule's C API is not complete, and other gems have Ruby code for Rubies without extensions, so a gem
      # whose C files do not compile is installed all the same. `require` tells if something is missing.
      def build_extensions
        return if @spec.extensions.empty?
        boule_alone { boule_build { super() } }
      end

      private

      # Gems from one git repository share its files, and Bundler installs several at once
      def boule_alone(&)
        git = defined?(Bundler::Source::Git) && Bundler::Source::Git === @spec.source
        directory = git ? @spec.source.path.to_s : @gem_dir
        BOULE_LOCK.synchronize { BOULE_LOCKS[directory] }.synchronize(&)
      end

      def boule_build(&)
        own, wins = Boule::OWN_GEMS[@spec.name]
        wins = true if Boule::EXTENSION_NOT_NEEDED.include?(@spec.name)
        if !wins || wins == :compiled && !Boule.__own_instead?(@spec.name, @spec.version)
          require "boule/c_compiler"
          first, second = @spec.name == Boule::C_LIBRARY_GEM ? "library" : Boule::CCompiler.kinds
          problem = Boule::CCompiler.problem(first)
          temporary = problem && !problem.include?("XDG_DATA_HOME")
          unless problem
            before = boule_files
            missing = second && Boule::CCompiler.problem(second)
            begin
              boule_compile(first, second && (missing ? "none" : second), &)
              if missing && (library = File.binread(File.join(@spec.extension_dir, "gem_make.out"))[/^the library (\S+) of the system is left out/, 1])
                say "#{@spec.full_name} is compiled to IL without the library #{library}, because it cannot be compiled to machine code: #{missing}"
              end
              return
            rescue Ext::BuildError => e
              problem, temporary = boule_reason(e)
              if second && !temporary
                if missing
                  problem, temporary = "#{problem}. It cannot be compiled to machine code either: #{missing}", true
                else
                  say "#{@spec.full_name} cannot be compiled to IL, so it is compiled to machine code"
                  log = File.join(@spec.extension_dir, "gem_make.out")
                  il = File.binread(log)
                  # An object file of the first time would be taken for one that is made already
                  FileUtils.rm_rf(boule_files - before)
                  begin
                    return boule_compile(second, &)
                  rescue Ext::BuildError => e
                    problem, temporary = boule_reason(e)
                    both = "Compiled to IL:\n\n".b + il + "\nCompiled to machine code:\n\n".b + File.binread(log)
                    if (library = il[/^cannot link the library (\S+) of the system to IL/, 1])
                      # It may do without
                      FileUtils.rm_rf(boule_files - before)
                      begin
                        boule_compile(first, &)
                        return say("#{@spec.full_name} is compiled to IL without the library #{library}, because machine code does not work")
                      rescue Ext::BuildError
                        nil # the reason why machine code does not work says more
                      end
                    end
                    File.binwrite(log, both)
                  end
                end
              end
            end
          end
          again = "\nOnce that is solved, `boule #{defined?(Bundler.ui) ? "bundle" : "gem"} pristine #{@spec.name}` compiles it." if temporary
          Gem.boule_warn("#{@spec.full_name} is installed without its C extension: #{problem}#{again}#{"\nUntil then, Boule goes on with its own #{@spec.name} #{own}." if wins}")
        end
        require "fileutils"
        FileUtils.mkdir_p(@spec.extension_dir)
        FileUtils.touch(@spec.gem_build_complete_path)
      end

      # Gems with a .gemspec in the same directory share the second one, too
      def boule_files = [@gem_dir, @spec.extension_dir].flat_map { |x| Dir.glob("**/*", File::FNM_DOTMATCH, base: x).map { |y| File.join(x, y) } }

      # Bundler installs several gems at once, so this is not in ENV
      def boule_compile(kind, other = nil)
        # With another kind to go on with, IL stops at a library that only the other one can use
        Thread.current.thread_variable_set(:boule_c_extensions, { "BOULE_C_EXTENSIONS" => kind, "BOULE_C_SYSTEM_LIBRARIES" => other })
        yield
        log = File.join(@spec.extension_dir, "gem_make.out")
        missing = File.file?(log) ? File.binread(log).scan(/^Boule's C API has no (.+)/).flatten.uniq : []
        Gem.boule_warn("#{@spec.full_name} calls functions that Boule's C API does not have. That is a NotImplementedError: #{missing.join(", ")}") unless missing.empty?
      ensure
        Thread.current.thread_variable_set(:boule_c_extensions, nil)
      end

      # Why the C files do not compile, and whether the user can change that
      def boule_reason(error)
        text = error.message
        packages = nil
        reason =
          if text.match?(/\bxz(?:cat)?\b.*not found/)
            packages = "the program xz is not installed#{Boule::CCompiler.how_to_install("xz")}"
          elsif text.include?("patch(1) or git(1) is required")
            packages = "the program patch is not installed#{Boule::CCompiler.how_to_install("patch")}"
          elsif text.include?("No installed jimsh or tclsh") && text.include?("No working C compiler")
            packages = "its configure script needs the program tclsh or a C compiler for this system#{Boule::CCompiler.how_to_install("tclsh")}"
          elsif text.include?("Please install the `pkg-config` utility")
            packages = "the program pkg-config is not installed#{Boule::CCompiler.how_to_install("pkg-config")}"
          elsif text.match?(/\b[cg]\+\+: (?:(?:command )?not found|No such file)/)
            packages = "there is no compiler for C++#{Boule::CCompiler.how_to_install("c++")}"
          elsif text.include?("Unable to find libclang")
            packages = "the library libclang is not installed#{Boule::CCompiler.how_to_install("libclang")}"
          elsif text.match?(/\bcargo: (?:(?:command )?not found|No such file)/) || text.match?(/^checking for cargo\.\.\. no$/) && !text.match?(/^\s*Compiling /) # rb_sys could not download it
            packages = "cargo is not installed (https://rustup.rs)"
          elsif text =~ /undefined symbol: (rb_\w+|ruby_\w+)|undefined reference to [`'](rb_\w+|ruby_\w+)|"_(rb_\w+|ruby_\w+)", referenced from:/ # of Linux and of macOS
            "Boule's C API has no #{$1 || $2 || $3}"
          else
            text[/^cannot (?:find -l|link ).*/] || text[/cannot find -l\S+/] || text[/library '\S+' not found/] || text[/fatal error: (.*)/, 1]
          end
        # Some gems name what they need of MSYS2. With RubyInstaller it is installed without a question
        if !packages && (names = Boule::CCompiler.missing_packages(@spec.metadata["msys2_mingw_dependencies"]))
          reason = packages = "it needs #{names}"
        end
        ["its #{text.match?(/\bcargo (?:rustc|build)\b|^checking for cargo\b/) ? "Rust" : "C"} files cannot be compiled for Boule#{", because #{reason}" if reason}, see #{File.join(@spec.extension_dir, "gem_make.out")}", !!packages]
      end
    end)

    singleton_class.prepend(Module.new do
      def run(command, results, command_name = nil, dir = Dir.pwd, env = {}, &)
        kind = Thread.current.thread_variable_get(:boule_c_extensions)
        # The makefile has the drive in it, without which it does not find Boule
        command = command.reject { |x| x == "DESTDIR=" } if Gem.win_platform? && command.is_a?(Array)
        # RubyGems deletes the object files when all is installed
        if kind && kind["BOULE_C_EXTENSIONS"] == "native" && command.is_a?(Array) && command.last == "clean" && !(names = Boule::CCompiler.missing_functions(dir)).empty?
          results << "Boule's C API has no #{names.join(", ")}\n" # for boule_compile
        end
        super(command, results, command_name, dir, kind ? env.merge(kind) : env, &)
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

  # The first program that needs the gem would compile it, which takes longer than running it: Rails has more than 1,000 files. This happens beside the
  # installation of the other gems, and what is left at the end is waited for.
  post_install do |installer|
    spec = installer.spec
    next if Boule.__own_instead?(spec.name, spec.version) || spec.base_dir == Primitive.bundled_gems # those are compiled already
    # One with `path:` is a part of the project, and changes
    next if defined?(Bundler::Source::Git) && Bundler::Source::Path === spec.source && !(Bundler::Source::Git === spec.source)
    Primitive.gem_in_use(spec.name, spec.full_gem_path) # the types of some gems are corrected, by their names
    # Rails finds what is in app by itself
    files = [*spec.full_require_paths, File.join(spec.full_gem_path, "app")].flat_map { |directory| Dir.glob("**/*.rb", base: directory).map { File.join(directory, it) } }
    next if Primitive.compile_ahead(files.uniq) == 0
    BOULE_LOCK.synchronize do
      next if @boule_waits
      @boule_waits = true
      at_exit { boule_finish_compiling }
    end
  end
  BOULE_LOCK = Mutex.new
  private_constant :BOULE_LOCK

  def self.boule_finish_compiling
    return unless $!.nil? || $!.is_a?(SystemExit) && $!.success? # as after Ctrl-C
    25.times { Primitive.compile_ahead([]) > 0 ? sleep(0.02) : return }
    left = Primitive.compile_ahead([])
    text = "Compiling #{left} files of the gems for a faster start. After Ctrl-C, programs compile them when they need them."
    defined?(Bundler.ui) ? Bundler.ui.info(text) : DefaultUserInteraction.ui.say(text)
    sleep 0.02 while Primitive.compile_ahead([]) > 0
  rescue Interrupt
    # The gems are installed
  end
  private_class_method :boule_finish_compiling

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
