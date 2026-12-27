module Boule
  # The libraries that Boule has itself. Those with `true` are partly written in C in CRuby, and in C# here, so that the gem of that
  # name would not work.
  OWN_GEMS = {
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
end
