module Boule
  # The libraries that Boule has itself, and whether they win over an installed gem of that name. Those with `true` always do: they are partly
  # written in C in CRuby, and in C# here, which does not fit other versions. With `:older`, they win over versions that are not newer: the C#
  # fits newer ones, too, but older gems have more in C or need an older Ruby. With `:compiled`, they win over those, and over newer ones whose
  # own C files are not compiled for Boule.
  OWN_GEMS = {
    "bigdecimal" => ["4.0.1", :older], "cgi" => ["0.5.1", false], "date" => ["3.5.1", true], "delegate" => ["0.6.1", false],
    "digest" => ["3.2.1", :older], "english" => ["0.8.1", false], "erb" => ["6.0.7", false], "etc" => ["1.4.6", :older],
    "fcntl" => ["1.3.0", true], "ffi" => ["1.17.4", true], "fiddle" => ["1.1.8", :older], "fileutils" => ["1.8.0", false],
    "find" => ["0.2.0", false], "forwardable" => ["1.4.0", false], "io-console" => ["0.8.2", :older], "io-nonblock" => ["0.3.2", true], "io-wait" => ["0.4.0", :older],
    "ipaddr" => ["1.2.8", false], "json" => ["2.18.3", :compiled], "logger" => ["1.7.0", false], "net-http" => ["0.9.1", false],
    "net-protocol" => ["0.2.2", false], "open-uri" => ["0.5.0", false], "open3" => ["0.2.1", false], "openssl" => ["4.0.2", true],
    "optparse" => ["0.8.1", false], "ostruct" => ["0.6.3", false], "pathname" => ["0.4.0", :older], "pp" => ["0.6.3", false], "prettyprint" => ["0.2.0", false],
    "prism" => ["1.8.2", true], "pstore" => ["0.2.1", false], "psych" => ["5.3.1", :older], "resolv" => ["0.7.2", false], "ruby2_keywords" => ["0.0.5", false],
    "securerandom" => ["0.4.1", false], "set" => ["1.1.2", :older], "shellwords" => ["0.2.2", false], "singleton" => ["0.3.0", false],
    "stringio" => ["3.2.0", true], "strscan" => ["3.1.6", true], "tempfile" => ["0.3.1", false], "time" => ["0.4.2", false],
    "timeout" => ["0.6.0", false], "tmpdir" => ["0.3.1", false], "tsort" => ["0.2.0", false], "uri" => ["1.1.1", false],
    "weakref" => ["0.1.4", false], "yaml" => ["0.4.0", false], "zlib" => ["3.2.3", :older]
  }.freeze

  # Whether Boule's own library is used even if this version of the gem is installed
  def self.__own_instead?(name, version)
    own, wins = OWN_GEMS[name]
    wins == :older || wins == :compiled ? Gem::Version.create(version) <= Gem::Version.new(own) : wins == true
  end

  # Whether Boule's own library is used because the gem in these directories for $LOAD_PATH has no C extension for Boule, or this program
  # cannot load it. All of a gem's extensions are compiled, or none.
  def self.__uncompiled?(name, directories)
    OWN_GEMS.dig(name, 1) == :compiled && !(Primitive.loads_extensions && directories.any? { |x| !Dir.glob("**/*.so.dll", base: x).empty? })
  end
end
