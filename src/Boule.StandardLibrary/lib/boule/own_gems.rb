require "boule/gem_versions"

module Boule
  # Which of the libraries that Boule has itself win over an installed gem of that name. Those with `true` always do: they are partly
  # written in C in CRuby, and in C# here, which does not fit other versions. With `:older`, they win over versions that are not newer: the C#
  # fits newer ones, too, but older gems have more in C or need an older Ruby. With `:compiled`, they win over those, and over newer ones whose
  # own C files are not compiled for Boule.
  WINNERS = {
    "bigdecimal" => :older, "date" => :compiled, "digest" => :older, "error_highlight" => true, "etc" => :older, "fcntl" => true,
    "ffi" => true, "fiddle" => :older,
    "io-console" => :older, "io-nonblock" => true, "io-wait" => :older, "json" => :compiled, "openssl" => :compiled,
    "pathname" => :older, "prism" => :compiled, "psych" => :older, "set" => :older, "stringio" => :compiled, "strscan" => :older,
    "zlib" => :older
  }.freeze
  private_constant :WINNERS

  # In Rubies other than CRuby, this gem has no C extension, but compiles a C library to machine code, which it calls through the ffi gem
  C_LIBRARY_GEM = "prism"

  # The version of each library that Boule has itself, from eng/gems/gems.json, and whether it wins
  OWN_GEMS = GEM_VERSIONS.to_h { |name, version| [name, [version, WINNERS.fetch(name, false)]] }.freeze

  # Boule has something in the place of the C extensions of these gems, bootsnap/bootsnap.so.rb and debug/debug.so.rb. Their Ruby files are used
  EXTENSION_NOT_NEEDED = %w[bootsnap debug].freeze

  # What `require` gives a warning about under Bundler if the Gemfile does not name it: it is a bundled gem from Ruby 4.1 on
  SOON_BUNDLED_GEMS = %w[tsort].freeze
  private_constant :SOON_BUNDLED_GEMS

  # For a program under Bundler, with the names of its gems. As in CRuby, those of Boule's libraries that are bundled gems there can only be
  # required if they are among them. For any other file that is missing or that CRuby has a warning about, CRuby's own code says what to add.
  def self.__only_bundle(names)
    specs = names.to_h { |name| [name, true] }
    Primitive.hide_libraries(BUNDLED_GEMS - names, SOON_BUNDLED_GEMS - names, ->(feature) { __warn_of_missing(feature, specs) })
  end

  def self.__warn_of_missing(feature, specs)
    require "bundled_gems" unless defined?(Gem::BUNDLED_GEMS)
    # This method and the block that calls it are in the place of the `require` that CRuby's Bundler defines: `warning?` skips as many methods to find a gem that it can blame.
    message = Gem::BUNDLED_GEMS.warning?(feature, specs: specs) or return
    # what it says if there is no Bundler
    message = message.sub(/ Install (\S+) from RubyGems\.\z/, "\nYou can add \\1 to your Gemfile or gemspec to fix this error.")
    message += "\nThen build the program again." if Gem.respond_to?(:__in_program?) && Gem.__in_program?
    frames = caller_locations(2)
    requires = frames.index { |x| x.base_label != "require" } || 0
    # RubyGems has a `require` around this one, which makes `warning?` blame the wrong gem. Its `warn` counts methods differently, so the line is found here
    message = message.sub(/^Also please contact .*/, "").chomp if requires > 1
    Kernel.warn("#{frames[requires].path}:#{frames[requires].lineno}: warning: #{message}")
  end

  # Whether Boule's own library is used even if this version of the gem is installed
  def self.__own_instead?(name, version)
    own, wins = OWN_GEMS[name]
    wins == :older || wins == :compiled ? Gem::Version.create(version) <= Gem::Version.new(own) : wins == true
  end

  # Whether Boule's own library is used because the gem in these directories for $LOAD_PATH has no C extension for Boule, or this program
  # cannot load it. All of a gem's extensions are compiled, or none.
  def self.__uncompiled?(name, directories)
    return false unless OWN_GEMS.dig(name, 1) == :compiled
    compiled = name == C_LIBRARY_GEM ? "../build/lib#{name}.#{RbConfig::CONFIG["SOEXT"]}" : "**/*.so.dll"
    !(Primitive.loads_extensions && directories.any? { |x| !Dir.glob(compiled, base: x).empty? })
  end
end
