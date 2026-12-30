require "bundler"

# For the build of a Ruby project (.rbproj): the gems that go into the DLL, and their files.
module Bundler::Packing
  # Nobody needs these to run a gem, unless they are in its require_paths.
  LEFT_OUT = %w[test tests spec specs features benchmark benchmarks ext doc docs coverage pkg tmp node_modules].freeze

  # Only the usual names: license.key may be a secret.
  LICENSE = /\A(?:mit-)?(?:licen[sc]e|copying|notice)s?
    (?:[-_.](?:mit|apache|[al]?gpl|bsd|mpl|epl|isc|ruby|zlib|artistic|unlicense|cc0|lesser|lib)(?:[-_.]?v?\d[\d.]*)?(?:[-_]clause)?)?
    (?:\.(?:txt|md|markdown|rdoc|rst))?\z/ix

  # An Array for each gem: name, version, full name, directory, directories for $LOAD_PATH, whether it has a C extension that Boule does not have in C#,
  # its .gemspec, its files, and where its own .gemspec is.
  # Those that Boule has itself are not among them. The second Array has warnings, the third the files that the Gemfile reads, and at the end is the text for `list`.
  def self.gems(gemfile, without)
    warnings = []
    before = ENV["BUNDLE_GEMFILE"]
    ENV["BUNDLE_GEMFILE"] = gemfile
    Bundler.reset!
    runtime = Bundler::Runtime.new(gemfile, Bundler.__lockfile_for(gemfile))
    groups = runtime.requested_groups - without.map(&:to_sym)
    specs = runtime.specs_for(groups) { |text| warnings << text }.reject(&:default_gem?)
    # C extensions are not packed, but instead of these the DLL can use Boule's own library
    compiled, specs = specs.partition { |spec| Boule::OWN_GEMS.dig(spec.name, 1) == :compiled }
    unless compiled.empty?
      list = compiled.map { |spec| "#{spec.name} #{spec.version} (Boule uses its own #{Boule::OWN_GEMS[spec.name][0]})" }
      warnings << "#{File.basename(runtime.lockfile)} has versions with C extensions, which are not packed: #{list.join(", ")}."
    end
    gems = specs.map do |spec|
      directory = File.realpath(spec.full_gem_path)
      # what the extension of debug does is in boule/debug_gem.rb
      lacks_extension = !spec.extensions.empty? && !Boule::OWN_GEMS.dig(spec.name, 1) && !Boule::EXTENSION_NOT_NEEDED.include?(spec.name)
      [spec.name, spec.version.to_s, spec.full_name, directory, spec.require_paths, lacks_extension, description(spec), files(spec, directory), spec.loaded_from.to_s]
    end
    [gems, warnings, runtime.dsl.files, list(runtime.current_dependencies.select { |x| x.groups.intersect?(groups) })]
  ensure
    ENV["BUNDLE_GEMFILE"] = before
    Bundler.reset!
  end

  # What Bundler.require of a program needs from its Gemfile, which may read files or ask for things that only exist where it was built.
  # Bundler::Runtime reads this.
  def self.list(dependencies)
    dependencies.map do |x|
      ["gem", x.name, x.requirement.as_list.join(","), x.groups.join(","), x.autorequire ? "require" : "name", *x.autorequire].join("\t") + "\n"
    end.join
  end

  def self.files(spec, directory)
    left_out = LEFT_OUT - spec.require_paths.map { |x| x[%r{\A[^/]+}] }
    all = spec.base_dir ? below(directory) : declared(spec, directory)
    all.reject { |x| x.start_with?(".") || left_out.include?(x[%r{\A[^/]+(?=/)}]) || x.match?(%r{\A[^/]+\.gem\z}) }
  end

  # Whoever works on a gem from `path:` or `git:` may have files in its directory that nobody else should get, such as passwords. So only those
  # that would be in the released gem count, or if the .gemspec names none, those with code. Licenses always count.
  def self.declared(spec, directory)
    names = spec.files.map { |x| File.expand_path(x, directory) }.select { |x| x.start_with?("#{directory}/") && File.file?(x) }
    names = [*spec.require_paths, spec.bindir].flat_map { |x| below(directory, x) } if names.empty?
    licenses = Dir.children(directory).grep(LICENSE).select { |x| File.file?(File.join(directory, x)) }
    (names.map { |x| x.delete_prefix("#{directory}/") } + licenses).uniq.sort
  end

  # The names of all files in a part of a directory
  def self.below(directory, part = ".")
    top = File.expand_path(part, directory)
    names = Dir.glob("**/*", File::FNM_DOTMATCH, base: top).map { |x| File.join(top, x) }.select { |x| File.file?(x) }
    names.map { |x| x.delete_prefix("#{directory}/") }.sort
  end

  # The gem's own .gemspec may need git, or read files that are not in the DLL.
  def self.description(spec)
    lines = %w[summary description authors email homepage licenses metadata bindir executables].filter_map do |x|
      value = spec.public_send(x)
      "  s.#{x} = #{value.inspect}" unless value.nil? || value.respond_to?(:empty?) && value.empty?
    end
    needs = spec.runtime_dependencies.map { |x| "  s.add_dependency #{x.name.inspect}, #{x.requirement.as_list.inspect}" }
    <<~TEXT
      # -*- encoding: utf-8 -*-
      # stub: #{spec.name} #{spec.version} #{spec.platform} #{spec.require_paths.join("\0")}

      Gem::Specification.new do |s|
        s.name = #{spec.name.inspect}
        s.version = #{spec.version.to_s.inspect}
        s.platform = #{spec.platform.to_s.inspect}
        s.require_paths = #{spec.require_paths.inspect}
      #{[*lines, *needs].join("\n")}
      end
    TEXT
  end
end
