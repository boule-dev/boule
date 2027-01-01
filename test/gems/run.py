#!/usr/bin/env python3
"""Runs `boule gem` and `boule bundle` (CRuby's RubyGems and Bundler) with small gems that are made here. Needs neither a network nor a CRuby.

usage: run.py [c]       c: only the gems with C files

With BOULE_C_COMPILER, the directory that eng/build-c-compiler.sh makes (artifacts/c-compiler/files), gems with C files are compiled, too. That needs clang and make.
"""
import concurrent.futures, functools, http.server, os, pathlib, shlex, shutil, subprocess, sys, tarfile, tempfile, threading
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, ROOT

MAC = sys.platform == "darwin"
MUSL = any(pathlib.Path("/lib").glob("ld-musl-*"))  # Alpine Linux
# How a file of machine code begins, in what `cat` and `dump` write
MACHINE_CODE, DUMPED = (r"\xcf\xfa\xed\xfe", r"\xCF\xFA\xED\xFE") if MAC else ("ELF", r"\x7FELF")

GEMSPEC = """Gem::Specification.new do |s|
  s.name, s.version, s.summary, s.authors = "{name}", "{version}", "A test", ["Boule"]
  s.license, s.homepage, s.required_ruby_version = "MIT", "https://example.com", ">= 3.0"
  s.files = Dir["{{lib,exe,ext}}/**/*"]
  {more}
end
"""
# the files of the directory in which the commands run
FILES = {
    "hello/hello.gemspec": GEMSPEC.format(name="hello", version="1.2.0", more='s.bindir = "exe"; s.executables = ["hello"]; s.add_dependency "json"'),
    "hello/lib/hello.rb": "require 'json'\nmodule Hello\n  def self.to(name) = JSON.generate(hello: name)\nend\n",
    "hello/exe/hello": "#!/usr/bin/env ruby\nrequire 'hello'\nputs Hello.to(ARGV[0]), defined?(Bundler).inspect\n",
    "native/native.gemspec": GEMSPEC.format(name="native", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "original.rb": """
require "hello"
before = [Gem, Gem::Version, Gem::LoadError]
version = Gem::Version.new("1.2.0")
p Gem.loaded_specs.keys - ["json"]
p Gem.respond_to?(:find_unresolved_default_spec)
require "rubygems/package"
require "rubygems/user_interaction"
p Gem.respond_to?(:find_unresolved_default_spec)
p before == [Gem, Gem::Version, Gem::LoadError]
hello = Gem.loaded_specs["hello"]
puts hello.version.to_s.inspect if hello.version == version && hello.activated?
p [hello.name, gem("hello") == false]
Dir.chdir("hello") { p Gem::Package.new("hello-1.2.0.gem").spec.name == "hello" && "packed" }
p defined?(Bundler)
require "bundler/gem_helper"
p [RUBY_ENGINE, Bundler::GemHelper.instance_methods(false).include?(:build_gem)]
""".lstrip(),
    "meanwhile.rb": """
found = Gem::Specification.find_by_name("hello")
use = method(:gem)
def Gem.mine = 1
swap = Thread.new { require "rubygems/package" }
others = Array.new(20) do |i|
  Thread.new do
    sleep i * 0.03
    Gem::Specification.find_by_name("hello").name if i.odd?
    [Gem.loaded_specs.class, Gem::VERSION, require("hello"), Hello.to(1)].values_at(0, 3)
  end
end
p others.map(&:value).uniq, swap.value
p found.activated?, found.activate, use.call("hello"), Gem.mine
""".lstrip(),
    "timeout.rb": """
require "timeout"
begin
  Timeout.timeout(0.05) { require "rubygems/package" }
rescue Timeout::Error
end
require "rubygems/package"
p gem("hello"), Gem::Package.name, Bundler::GemHelper.name
""".lstrip(),
    "helper.rb": """
require "bundler"
p Bundler::GemHelper.respond_to?(:install_tasks), Bundler::Definition.class
p((Bundler::Nothing rescue $!.message), (Gem::Nothing rescue $!.message))
""".lstrip(),
    # as in rake-compiler
    "compiler/rake/baseextensiontask.rb": "module Rake\n  class BaseExtensionTask\n    def initialize(name) = @name = name\n    private def binary(platform = nil) = \"#{@name}.so\"\n  end\nend\n",
    "tasks/tasks.gemspec": GEMSPEC.format(name="tasks", version="0.1.0", more=""),
    "tasks/lib/tasks.rb": "TASKS = 1\n",
    "tasks/Rakefile": "require 'bundler/gem_tasks'\n",
    "tasks/Gemfile": "gemspec\ngem 'rake', '13.3.1'\n",
    "shipped/Gemfile": "gem 'rake', '13.3.1'\ngem 'csv', '3.3.5'\n",
    "rbs/rbs.gemspec": GEMSPEC.format(name="rbs", version="99.0", more='s.extensions = ["ext/extconf.rb"]'),
    "rbs/lib/rbs.rb": "require 'rbs_extension'\n",
    "rbs/ext/extconf.rb": "raise 'must not run'\n",
    "rbs/Gemfile": "gem 'rbs', '3.10.0'\ngem 'typeprof'\n",
    "debug/debug.gemspec": GEMSPEC.format(name="debug", version="99.0", more='s.extensions = ["ext/extconf.rb"]'),
    "debug/lib/debug.rb": "DEBUGGER__ = 99\n",
    "debug/ext/extconf.rb": "raise 'must not run'\n",
    "bootsnap/bootsnap.gemspec": GEMSPEC.format(name="bootsnap", version="99.0", more='s.extensions = ["ext/extconf.rb"]'),
    "bootsnap/lib/bootsnap.rb": "p require('bootsnap/bootsnap')\n",
    "bootsnap/ext/extconf.rb": "raise 'must not run'\n",
    # its command does not ask whether the engine is one that it knows
    "bootsnap/lib/bootsnap/cli.rb": "module Bootsnap; class CLI; def precompile_command(*) = RubyVM; def run(name, *rest) = send(:\"#{name}_command\", *rest); end; end\n",
    "shipped/Rakefile": "task(:default) { require 'csv'; begin; require 'matrix'; rescue LoadError => e; puts \"rake #{Rake::VERSION}, csv #{CSV::VERSION}, #{e.inspect}\"; end }\n",
    "shipped/csv.gemspec": GEMSPEC.format(name="csv", version="99.0", more=""),
    "shipped/lib/csv.rb": "class CSV\n  VERSION = '99.0'\nend\n",
    "native/lib/native.rb": "require 'native/native'\n",
    "native/ext/extconf.rb": "raise 'must not run'\n",
    # a gem for one platform, whose extension is built already, and one that asks for a newer version of a library that Boule has itself
    "built/built.gemspec": GEMSPEC.format(name="built", version="0.1.0", more='s.platform = Gem::Platform.local; s.files << "lib/built/built.so"'),
    "built/lib/built.rb": "begin\n  require 'built/9.9/built'\nrescue LoadError\n  require 'built/other'\nend\n",
    "built/lib/built/built.so": "",
    "newer/newer.gemspec": GEMSPEC.format(name="newer", version="0.1.0", more='s.add_dependency "json", ">= 50"'),
    "newer/lib/newer.rb": "require 'json'\nNEWER = JSON.generate(1)\n",
    # a newer version of a library that Boule has itself, whose C extension is not compiled
    "json/json.gemspec": GEMSPEC.format(name="json", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "json/lib/json.rb": "raise 'must not be loaded'\n",
    "json/ext/extconf.rb": "raise 'must not run'\n",
    # and one that can be compiled
    "compiled_json/json.gemspec": GEMSPEC.format(name="json", version="98.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "compiled_json/lib/json.rb": "module JSON; end\nrequire 'json/ext/parser'\n",
    "compiled_json/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('json/ext/parser')\n",
    "compiled_json/ext/parser.c": "#include <ruby.h>\nvoid Init_parser(void) { rb_define_const(rb_define_module(\"JSON\"), \"VERSION\", rb_str_new_cstr(\"98 in C\")); }\n",
    "compiled_json/app/Gemfile": "gem 'json'\n",
    "compiled_date/date.gemspec": GEMSPEC.format(name="date", version="98.0.0", more='s.extensions = ["ext/date/extconf.rb"]'),
    "compiled_date/lib/date.rb": "require 'date_core'\nclass Date\n  VERSION = '98.0.0'\nend\n",
    "compiled_date/ext/date/extconf.rb": "require 'mkmf'\ncreate_makefile('date_core')\n",
    "compiled_date/ext/date/date_core.c": "#include <ruby.h>\nvoid Init_date_core(void) { rb_define_const(rb_define_class(\"Date\", rb_cObject), \"IN_C\", Qtrue); }\n",
    # as in the gem, there is nothing without the engine "ruby", and no Ruby file
    "compiled_stringio/stringio.gemspec": GEMSPEC.format(name="stringio", version="98.0.0", more='s.extensions = ["ext/stringio/extconf.rb"]'),
    "compiled_stringio/ext/stringio/extconf.rb": "require 'mkmf'\nif RUBY_ENGINE == 'ruby'\n  create_makefile('stringio')\nelse\n  File.write('Makefile', dummy_makefile('.').join)\nend\n",
    "compiled_stringio/ext/stringio/stringio.c":
        "#include <ruby.h>\nvoid Init_stringio(void) { rb_define_const(rb_define_class(\"StringIO\", rb_cObject), \"VERSION\", rb_str_new_cstr(\"98 in C\")); }\n",
    "compiled_stringio/app/Gemfile": "gem 'date'\ngem 'stringio'\n",
    "compiled_openssl/openssl.gemspec": GEMSPEC.format(name="openssl", version="98.0.0", more='s.extensions = ["ext/openssl/extconf.rb"]'),
    "compiled_openssl/lib/openssl.rb": "require 'openssl.so'\n",
    "compiled_openssl/ext/openssl/extconf.rb": "require 'mkmf'\ncreate_makefile('openssl')\n",
    "compiled_openssl/ext/openssl/openssl.c": "#include <ruby.h>\nvoid Init_openssl(void) { rb_define_const(rb_define_module(\"OpenSSL\"), \"VERSION\", rb_str_new_cstr(\"98 in C\")); }\n",
    # what prism does for engines other than CRuby: a C library that it calls through ffi
    "compiled_prism/prism.gemspec": GEMSPEC.format(name="prism", version="98.0.0", more='s.extensions = ["ext/prism/extconf.rb"]'),
    "compiled_prism/lib/prism.rb": "require 'ffi'\nmodule Prism\n  extend FFI::Library\n  ffi_lib File.expand_path(\"../build/libprism.#{RbConfig::CONFIG['SOEXT']}\", __dir__)\n"
        "  attach_function :pm_version, [], :string\n  VERSION = pm_version\nend\n",
    # the types of this gem are never checked, see WrongTypes.cs
    "compiled_prism/lib/prism/node.rb": "#: () -> Integer\ndef node = 'no Integer'\n",
    "compiled_prism/lib/prism/visitor.rb": "class Visitor\n  #: (Integer) -> void\n  def visit_integer(node) = p(node)\nend\n",
    "compiled_prism/ext/prism/extconf.rb": """Dir.mkdir('../../build')
system(ENV['CC'] || 'cc', '-shared', '-fPIC', '-o', "../../build/libprism.#{RbConfig::CONFIG['SOEXT']}", 'prism.c', exception: true)
File.write('Makefile', "all install clean:\\n\\t@:\\n")
""",
    "compiled_prism/ext/prism/prism.c": "const char *pm_version(void) { return \"98 in C\"; }\n",
    # DATA does not need StringIO, so the gem's does not come too late
    "compiled_stringio/app/app.rb": "require 'bundler/setup'\nrequire 'date'\nrequire 'stringio'\n"
        "p Date::VERSION, Date::IN_C, Date.method_defined?(:jd), StringIO::VERSION, StringIO.method_defined?(:gets), DATA.class, DATA.read\n__END__\nend\n",
    "json/path/Gemfile": "gem 'json', path: '..'\n",
    "json/git/Gemfile": "gem 'json', git: '..'\n",
    # libraries whose C part Boule has in C#: it fits newer versions of the gem, but not older ones
    **{f"decimal/{v}/bigdecimal.gemspec": GEMSPEC.format(name="bigdecimal", version=v, more='s.extensions = ["ext/extconf.rb"]') for v in ("1.0.0", "99.0.0")},
    **{f"decimal/{v}/lib/bigdecimal.rb": f"require 'bigdecimal.so'\nFROM_GEM = '{v}'\n" for v in ("1.0.0", "99.0.0")},
    **{f"decimal/{v}/ext/extconf.rb": "raise 'must not run'\n" for v in ("1.0.0", "99.0.0")},
    "decimal/wants.gemspec": GEMSPEC.format(name="wants", version="0.1.0", more='s.add_dependency "bigdecimal", "< 2"'),
    "decimal/lib/wants.rb": "require 'bigdecimal'\n",
    "decimal/app.rb": "require 'bigdecimal'\np defined?(FROM_GEM) && FROM_GEM, BigDecimal::VERSION, BigDecimal('1e-10').round(0, :up)\n",
    "console/io-console.gemspec": GEMSPEC.format(name="io-console", version="0.9.6", more='s.extensions = ["ext/extconf.rb"]'),
    "console/ext/extconf.rb": "raise 'must not run'\n",
    "digest/digest.gemspec": GEMSPEC.format(name="digest", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "digest/lib/digest/version.rb": "module Digest\n  VERSION = '99.0.0'\nend\n",
    "digest/ext/extconf.rb": "raise 'must not run'\n",
    # as digest-crc and digest-blake3, which have files with the names of what digest 3.3 added
    "digest/other/other.gemspec": GEMSPEC.format(name="other", version="0.1.0", more=""),
    "digest/other/lib/digest/crc32.rb": "require 'digest'\nclass Digest::CRC32; def self.digest(_) = 'of the gem'; end\n",
    "digest/other/lib/digest/blake3.rb": "$blake3 = 'of the gem'\n",
    "digest/etc/etc.gemspec": GEMSPEC.format(name="etc", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "digest/etc/ext/extconf.rb": "raise 'must not run'\n",
    # the results are from the test vectors of BLAKE3, and those for a digest of parts are compared with the digest of the whole
    "digest/app.rb": """gem 'digest'
gem 'etc'
require 'digest'
require 'etc'
p Digest::VERSION, Etc::VERSION, Digest::CRC32.hexdigest('abc'), Digest::BLAKE3.new.block_length
input = Array.new(102400) { |i| i % 251 }.pack('C*')
[0, 65, 1024, 1025, 8192, 102400].each { |n| puts Digest::BLAKE3.hexdigest(input[0, n]) }
[1, 63, 64, 1000, 8193, 9000].each do |step|
  digest = Digest::BLAKE3.new
  0.step(input.size - 1, step) do |at|
    digest << input[at, step]
    digest.dup << 'more'
  end
  raise step.to_s if digest.digest != Digest::BLAKE3.digest(input)
end
""",
    "strscan/strscan.gemspec": GEMSPEC.format(name="strscan", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "strscan/ext/extconf.rb": "raise 'must not run'\n",
    # as in the gem
    "strscan/lib/strscan.rb": "case RUBY_ENGINE\nwhen 'ruby'\n  require 'strscan.so'\n  require_relative 'strscan/strscan'\nelse\n  raise NotImplementedError, \"Unknown Ruby: #{RUBY_ENGINE}\"\nend\n",
    "strscan/other/mine/strscan.rb": "require 'mine/strscan/strscan'\n",
    "strscan/other/mine/strscan/strscan.rb": "$mine = 1\n",
    "strscan/lib/strscan/strscan.rb": "class StringScanner\n  def scan_integer(base: 10) = \"the gem's\"\nend\n",
    # with "newer" it prints what strscan 3.2.1 does in CRuby, and without, what 3.1.6 does
    "strscan/app.rb": """gem 'strscan' if ARGV[0] == 'newer'
require 'strscan'
puts StringScanner::Version
p StringScanner.new('0').scan_integer

def try(name)
  puts "#{name}: #{yield.inspect}"
rescue => e
  puts "#{name}: #{e.class}, #{e.message}"
end

def scanner(text, pattern = nil, **) = StringScanner.new(text, **).tap { |s| s.scan(pattern) if pattern }

japanese = "\\u3042b".encode('EUC-JP')
try('integer') { scanner('0x1f', /.*/).integer_at(0, 16) }
try('size') { s = scanner('abc', /(a)(b)/); s.scan('c'); s.size }
try('within') { s = scanner(japanese); s.pos = 1; s.scan(japanese.byteslice(1))&.b }
try('UTF-8') { s = scanner("\\u3042"); s.get_byte; s.scan(/.+/).bytesize }
try('text') { scanner("\\u3042\\u3044".encode('EUC-JP')).exist?("\\xA2\\xA4".dup.force_encoding('EUC-JP')) }
try('copy') { scanner('b', /(?<x>b)/).dup[:x] }
try('again') { s = scanner('abc', /a/); s.send(:initialize, 'xyz'); [s.pos, s.matched] }
try('shorter') { s = scanner(+'abc', /abc/); s.string.replace('x'); s.matched_size }
try('constants') { StringScanner.constants.sort }
""",
    "zlib/zlib.gemspec": GEMSPEC.format(name="zlib", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "zlib/ext/extconf.rb": "raise 'must not run'\n",
    # with "newer" it uses the gem. What it prints for that is what zlib 3.3.3 does, by its own tests
    "zlib/app.rb": """gem 'zlib' if ARGV[0] == 'newer'
require 'zlib'
require 'stringio'
puts Zlib::VERSION

def try(name)
  puts "#{name}: #{yield.inspect}"
rescue => e
  puts "#{name}: #{e.class}, #{e.message}"
end

def reader(text, **options) = Zlib::GzipReader.new(StringIO.new(Zlib.gzip(text)), **options)

try('dump') { Zlib.load(Zlib.dump('abc')) }
try('flush') { z = Zlib::Deflate.new; Zlib.inflate(z.deflate('abc', Zlib::SYNC_FLUSH) + z.flush + z.finish) }
try('dictionary') do
  z = Zlib::Deflate.new
  z.set_dictionary('hello')
  bytes = z.deflate('hello', Zlib::FINISH).each_char
  z = Zlib::Inflate.new
  z.add_dictionary('hello')
  bytes.map { |x| z.inflate(x) }.join
end
header = "\\x1F\\x8B\\x08\\x02\\0\\0\\0\\0\\0\\x03".b
try('header') { Zlib.gunzip(header + [Zlib.crc32(header) & 0xFFFF].pack('v') + Zlib.gzip('abc')[10..]) }
try('wrong header') { Zlib.gunzip(header + 'xx' + Zlib.gzip('abc')[10..]) }
try('buffer') { buffer = +''; reader('abc').read(nil, buffer); buffer }
try('limit') { reader('abc').readlines(0).size } if ARGV[0] == 'newer' # endless otherwise
japanese = "\\x82\\xA0\\x81\\x40@".b
try('characters') { reader(japanese, external_encoding: 'Shift_JIS', internal_encoding: 'UTF-8').each_char.map { |x| x.encode('UTF-8', invalid: :replace).ord } }
try('separator') { reader(japanese, external_encoding: 'Shift_JIS').gets('@').bytesize }
try('busy') { z = Zlib::Deflate.new; z.deflate(Random.new(0).bytes(50_000)) { z.avail_out = 10; break z.finished? } }
try('input') { s = Zlib.deflate('abc'); Zlib::Inflate.new.inflate(s, buffer: s) } if ARGV[0] == 'newer'
# these are right with both
try('params') do
  data = Random.new(0).bytes(20_000)
  z = Zlib::Deflate.new
  out = z.deflate(data)
  z.avail_out = 1
  z.params(1, Zlib::FILTERED) { |part| out << part }
  Zlib.inflate(out << z.finish) == data
end
try('empty') do
  z = Zlib::Deflate.new
  z.set_dictionary('abc')
  bytes = z.deflate('abcabc', Zlib::FINISH)
  z = Zlib::Inflate.new
  begin
    z.inflate(bytes)
  rescue Zlib::NeedDict
    z.set_dictionary('abc')
  end
  parts = []
  z.inflate('') { |x| parts << x }
  parts
end
try('after the end') { z = Zlib::Inflate.new; z.inflate(Zlib.deflate('abc') + 'more', buffer: +''); z.inflate(''); z.finish } # differs
try('rest') { z = Zlib::Inflate.new; s = Zlib.deflate('ab' * 20_000); n = 0; z.inflate(s) { |x| n += x.size; break }; n + z.inflate('').size }
""",
    "console/app.rb": """gem 'io-console'
require 'io/console'
r, w = IO.pipe
p IO::Console::Mode
begin
  r.console_input_events
rescue NotImplementedError => e
  p e.class
end
p IO::Console::VERSION, r.input_pending?, w.write('a'), r.input_pending?, r.tty?(:any), (r.tty?(:x) rescue $!.message)
mode = IO::Console::Mode.allocate
mode.min, mode.time = 300, 0.5
p mode.min, mode.time, mode.echo?, mode.raw(time: 100).time, IO.instance_method(:hide_cursor).arity
""",
    "parser.rb": """require 'psych'
class Again < Psych::Handler
  attr_accessor :parser
  def scalar(*) = @parser.parse('b')
end
handler = Again.new
handler.parser = Psych::Parser.new(handler)
begin
  handler.parser.parse('a')
rescue Psych::Exception => e
  p e.class
end
class TooMuch
  def external_encoding = Encoding::UTF_8
  def read(size) = @done ? nil : (@done = true; "- a\\n#" + "\u3042" * size)
end
p Psych.load(TooMuch.new)
""",
    # how the gem concurrent-ruby asks for the engine, and what it has for CRuby
    "concurrent/lib/concurrent/utility/engine.rb": """module Concurrent
  module Utility
    module EngineDetector
      def on_cruby? = RUBY_ENGINE == 'ruby'
    end
  end
  extend Utility::EngineDetector
end
""",
    "concurrent/lib/concurrent/synchronization.rb": """require 'concurrent/utility/engine'
module Concurrent
  module Extensions
    def allow_c_extensions? = Concurrent.on_cruby?
    def load_native_extensions = raise('must not run')
  end
  extend Extensions
  load_native_extensions
  module Synchronization
    def self.full_memory_barrier = raise('must not run')
    module Volatile
      def self.included(base) = base.extend(ClassMethods)
      module ClassMethods
        def attr_volatile(*) = raise('must not run')
      end
    end
  end
end
""",
    "concurrent/app.rb": """require 'concurrent/synchronization'
class Flags
  include Concurrent::Synchronization::Volatile
  Primitive = nil
  p attr_volatile(:a, :b)
end
flags = Flags.new
flags.a = flags.b = 1
p flags.a, flags.b, flags.instance_variables, Concurrent::Synchronization.full_memory_barrier
p RUBY_ENGINE, Concurrent.on_cruby?, Concurrent.allow_c_extensions?
""",
    # a version that knows Boule
    "concurrent/newer/concurrent/utility/engine.rb": """module Concurrent
  module Utility
    module EngineDetector
      def on_boule? = true
      def on_cruby? = false
    end
  end
  extend Utility::EngineDetector
end
""",
    # files of other programs with the same name
    "concurrent/none/concurrent/utility/engine.rb": "",
    "concurrent/class/concurrent/utility/engine.rb": "class Concurrent; def self.on_cruby? = :own; end\n",
    "concurrent/own/concurrent/utility/engine.rb": "module Concurrent; def self.on_cruby? = :own; end\n",
    # the parts of Rails that ask RubyVM where in the line a template failed
    "rails/lib/action_view/template.rb": """module ActionView
  class Template
    def initialize(source) = @source = source
    def compiled_source = "# \\u3042\\ndef self.render(post)\\n#{@source}\\nend\\n"
    def compile = Object.new.tap { |view| view.instance_eval(compiled_source, "t.erb", 0) }
    def spot(location) = RubyVM::AbstractSyntaxTree.node_id_for_backtrace_location(location)
    def translate_location(location, place) = place.slice(:first_lineno, :first_column, :last_column, :snippet)
  end
end
""",
    "rails/lib/action_dispatch/middleware/exception_wrapper.rb": """require 'delegate'
module ActionDispatch
  class ExceptionWrapper
    class SourceMapLocation < DelegateClass(Thread::Backtrace::Location)
      def initialize(location, template)
        super(location)
        @template = template
      end
      def spot(error) = RubyVM::AbstractSyntaxTree.respond_to?(:of) && super
    end
  end
end
""",
    "rails/app.rb": """require 'action_dispatch/middleware/exception_wrapper'
require 'action_view/template'
def place(source, compiled = nil, &translate)
  template = ActionView::Template.new(source)
  view = template.compile
  template.define_singleton_method(:compiled_source) { compiled } if compiled
  template.define_singleton_method(:translate_location, &translate) if translate
  view.render(nil)
rescue NoMethodError => e
  p ActionDispatch::ExceptionWrapper::SourceMapLocation.new(e.backtrace_locations[0], template).spot(e)
end
place('a = 1; a.to_s; post.title; a')
place('post.title', 'def (')
place('post.title', '1')
place('post.title', 1)
place("'\u3042'; post.title")
place('post.title') { |*| raise NotImplementedError }
p defined?(RubyVM)
location = caller_locations(0).first
[[location, nil], [location, :a], [1, '1']].each { |args| Boule.error_place(*args) rescue p $!.class }
source = Object.new
def source.to_str = "nil.a"
eval(source.to_str) rescue p Boule.error_place($!.backtrace_locations[0], source).values_at(:first_column, :last_column)
""",
    # files of other programs with the same name, and a version of Rails that has nothing of this
    "rails/none/action_view/template.rb": "",
    "rails/none/action_dispatch/middleware/exception_wrapper.rb": "module ActionDispatch; class ExceptionWrapper; end; end\n",
    # what web-console wants from the gem bindex, whose Ruby files have nothing for an engine that they do not know
    "bindex/lib/bindex.rb": "require_relative 'skiptrace'\nBindex = Skiptrace\n",
    "bindex/lib/skiptrace.rb": "require 'skiptrace/binding_locations'\n",
    "bindex/lib/skiptrace/binding_locations.rb": "module Skiptrace; VERSION = '1'; class Location; end; class BindingLocations < BasicObject; end; end\n",
    "bindex/app.rb": """require 'bindex'
class Location; end
of_the_program = 1
def fail_with(x) = raise(ArgumentError, x)
p ArgumentError.new.bindings
begin
  fail_with('a')
rescue => e
  all = e.bindings
  p all.size == e.backtrace.size, all[0].receiver, all[0].local_variables
  all[0].eval('a = 1')
  p all.last.eval('a + 1')
  p all[0].eval('[Location, defined?(VERSION), Module.nesting]')
  all[0].eval('class Added; end; def added = 3')
  p Added, added
end
def console(b = Bindex.current_bindings[1]) = b
p console.receiver
""",
    # another program's file of that name, and a version that knows Boule
    "bindex/none/skiptrace.rb": "",
    "bindex/newer/skiptrace.rb": "module Skiptrace; class BindingLocations; end; end; class Exception; def bindings = :own; end\n",
    # what the gem power_assert asks RubyVM for, and how it gets and shows the values of calls
    "power/lib/power_assert.rb": """seen = nil
TracePoint.new(:c_return) { |tp| seen = tp.callee_id }.enable { __id__ }
raise LoadError, 'TracePoint' unless seen == :__id__
raise LoadError, 'RubyVM' unless defined?(RubyVM::InstructionSequence)
require 'power_assert/context'
module PowerAssert
  class << self
    CLEAR = RubyVM::InstructionSequence.compile('using PowerAssert.const_get(:Empty)')
    Configuration = Struct.new(:lazy_inspection, :parser)
    def configuration = @configuration ||= Configuration.new(false, :ripper)
    def start(code, assertion_method: nil, source_binding: TOPLEVEL_BINDING)
      CLEAR.eval
      yield Context.new(code, assertion_method, source_binding)
    end
  end
end
""",
    "power/lib/power_assert/enable_tracepoint_events.rb": "RubyVM::InstructionSequence.compile_option = { specialized_instruction: false }\n",
    "power/lib/power_assert/context.rb": """require 'power_assert/enable_tracepoint_events'
module PowerAssert
  InspectedValue = Struct.new(:inspect)
  SafeInspectable = Struct.new(:value) { def inspect = value.inspect }
  class Parser
    attr_reader :line
    def initialize(line, path, lineno, binding, method, code)
      RubyVM::InstructionSequence.compile(line)
      @line = "#{File.basename(path)}:#{lineno} #{line.strip} #{method}"
    rescue SyntaxError
      @line = 'no program'
    end
    def method_id_set = Hash.new { |_, name| name != :skipped }
  end
  class Context
    Value = Struct.new(:name, :value, :lineno, :column)
    def initialize(code, method, binding)
      @assertion_proc = code.respond_to?(:to_proc) ? code.to_proc : binding.eval("Proc.new {#{code}}")
    end
    def message = @message ||= [@parser&.line, *@return_values&.map { |x| "#{x.name}=#{x.value.inspect}" }].join(' ')
    def yield
      @fired = true
      invoke_yield(&@assertion_proc)
    end
    private
    def fired? = @fired
    def invoke_yield = raise('must not run')
  end
end
""",
    "power/app.rb": """require 'power_assert'
def assert(code = nil, &block)
  PowerAssert.start(code || block, assertion_method: __method__, source_binding: binding) { |pa| begin; pa.yield; ensure; puts pa.message; end }
end
def other(&block) = PowerAssert.start(block, assertion_method: __method__) { |pa| pa.yield; puts pa.message }
def skipped = 1
def inner(x)
  assert { x.succ == 0 }
  x
end
a = [1, 2]
assert { a.size + skipped == 3 && !a.empty? }
assert { a[0] < 2 || a.last }
assert { nil&.size; a.push(3).size; a }
assert { inner(7) - 1 }
assert { a.map { |x| x * 2 }.sum }
assert {
  a.first.
    succ }
assert { 1.no_method } rescue p $!.class
other { a.size }
self.assert { a.last }
assert { false }
assert { a[0] += 1 }
assert { x = 0; while x < 3 do x = x.succ end; x.pred }
require_relative 'other'
assert { Other.help(a.size).succ }
begin
  assert { a.fetch(9) }
rescue IndexError => e
  puts e.backtrace.grep(/rubylib|invoke_yield/).map { |l| l[/power.*/] }
end
assert '2 + 2 == 5'
fibers = [1, 2].map do |i|
  Fiber.new do
    assert { i + Fiber.yield }
  end
end
fibers.each(&:resume)
fibers.each { |f| f.resume(10) }
p (8.times.map { |i| Thread.new { 100.times.all? { |j| PowerAssert.start(proc { 0 }, assertion_method: :assert) { |pa| pa.yield; pa.message.include?('proc') } } } }.all?(&:value))
p defined?(RubyVM), (PowerAssert::RubyVM rescue $!.class), $".grep(/power_assert.rb/).size
""",
    # a file with an `assert` that yields, whose code the compiler puts in place of the call
    "power/expanded.rb": """require 'power_assert'
def assert(&block) = PowerAssert.start(block, assertion_method: __method__) { |pa| pa.yield; p pa.message }
def assert = yield if false
i = 1
assert { i.succ }
assert { i }
""",
    # an assertion without the gem, while one with it runs
    "power/other.rb": """module Other
  def self.assert = yield
  def self.help(x) = assert { x.succ.pred }
end
""",
    # an older version, which is built in another way, and another file of this name
    "power/old/power_assert.rb": "require 'power_assert/context'\n",
    "power/old/power_assert/context.rb": "module PowerAssert; class Context; def initialize(code, method) = nil; end; end\n",
    "power/own/power_assert.rb": "OWN = defined?(RubyVM).inspect\n",
    "new/Gemfile": "gem 'bigdecimal'\n",
    "old/Gemfile": "gem 'bigdecimal', '< 2'\n",
    # a gem that is compiled. extconf.rb looks for things that are there and for some that are not
    "counter/counter.gemspec": GEMSPEC.format(name="counter", version="0.1.0", more='s.extensions = ["ext/counter/extconf.rb"]'),
    "counter/lib/counter.rb": "require 'counter/counter'\n",
    "counter/ext/counter/extconf.rb": """require 'mkmf'
p [have_header('ruby/encoding.h'), have_header('no.h'), have_func('rb_str_new'), have_func('rb_no'), have_func('strlcpy', 'string.h'),
   have_library('m', 'floor'), have_library('nothing'), have_struct_member('struct tm', 'tm_year', 'time.h'), have_type('no_t'), have_macro('INT_MAX', 'limits.h')]
p [check_sizeof('long'), check_sizeof('void *'), have_const('RUBY_API_VERSION_MAJOR', 'ruby/version.h')]
$defs << '-DSTEP=2'
# a C library that the gem brings along, and what its configure would ask
cc = RbConfig::CONFIG['CC']
build = File.expand_path('built')
Dir.mkdir(build)
{ 'has' => 'strlcpy', 'hasnot' => 'no_such' }.each { |name, f| File.write("#{build}/#{name}.c", "char #{f}(); int main(void) { return #{f}(); }\\n") }
p %w[has hasnot].map { |x| system("cd #{build} && #{cc} #{x}.c -o #{x} -lm 2>#{x}.log") }, File.executable?("#{build}/has"), File.read("#{build}/hasnot.log")
system("cd #{build} && #{cc} -O2 -c #{File.expand_path($srcdir)}/library/square.c -o square.o && ar rc libsquare.a square.o") or raise
# mini_portile2 names the directories of its libraries like this, and pkg-config then leaves them out
ENV['LIBRARY_PATH'] = build
p with_ldflags('-lsquare') { try_link(MAIN_DOES_NOTHING) }
ENV.delete('LIBRARY_PATH')
p have_library('square', 'square'), find_library('square', 'square', build), have_library('square', 'cube')
$objs = %w[counter.o count.o other.o]
# grpc hides all but one function, and starts STRIP. IL has neither
if RbConfig::CONFIG['STRIP']
  File.write('only.map', "own_1.0 {\\n  global:\\n    Init_counter;\\n  local:\\n    *;\\n};\\n")
  $LDFLAGS << (RUBY_PLATFORM.include?('darwin') ? ' -Wl,-exported_symbol,_Init_counter' : " -Wl,--version-script=\\"#{Dir.pwd}/only.map\\"")
end
p RbConfig::CONFIG['host_cpu'], File.basename(File.dirname(Gem.user_dir))
# as stringio does it: other engines should have a library of their own
if RUBY_ENGINE == 'ruby'
  create_makefile('counter/counter')
else
  File.write('Makefile', dummy_makefile('').join)
end
""",
    "counter/ext/counter/count.h": "long count(const char *s, long length, char c);\n",
    "counter/ext/counter/count.c": "#include \"count.h\"\nlong count(const char *s, long length, char c) { long n = 0; while (length--) n += *s++ == c; return n; }\n",
    "counter/ext/counter/library/square.c": "long square(long n) { return n * n; }\n",
    "counter/ext/counter/counter.c": """#include <ruby.h>
#include "count.h"
long square(long);
static VALUE square_of(VALUE self, VALUE n) { return LONG2NUM(square(NUM2LONG(n))); }
static VALUE count_all(VALUE self, VALUE s, VALUE c) {
    StringValue(s);
    if (RSTRING_LEN(c) != 1) rb_raise(rb_eArgError, "%d characters", (int)RSTRING_LEN(c));
    return LONG2NUM(STEP * count(RSTRING_PTR(s), RSTRING_LEN(s), *RSTRING_PTR(c)));
}
void Init_counter(void) {
    rb_define_module_function(rb_define_module("Counter"), "twice", count_all, 2);
    rb_define_module_function(rb_define_module("Counter"), "square", square_of, 1);
}
""",
    # an assembler file without code for this machine, as bcrypt has one in $objs
    "counter/ext/counter/other.S": "#ifdef __i386__\nnop\n#endif\n#ifdef __ELF__\n.section .note.GNU-stack,\"\",%progbits\n#endif\n",
    "broken/broken.gemspec": GEMSPEC.format(name="broken", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "broken/lib/broken.rb": "begin\n  require 'broken/broken'\nrescue LoadError\n  BROKEN = :ruby\nend\n",
    "broken/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('broken/broken')\n",
    "broken/ext/broken.c": "#include <ruby.h>\nvoid rb_not_there(void);\nvoid Init_broken(void) { rb_not_there(); }\n",
    # one that uses a function of CRuby which Boule does not have, and one that calls a function of another extension
    "lacking/lacking.gemspec": GEMSPEC.format(name="lacking", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "lacking/ext/extconf.rb": """require 'mkmf'
require 'fiddle'
Fiddle.dlopen(nil)
have_func('rb_hash_tbl')
have_func('rb_hash_size')
# a library that comes with the gem and has a function with such a name
Dir.mkdir('own')
File.write('own/own.c', 'int onig_compile(int x) { return x + 1; }')
system("#{RbConfig::CONFIG['CC']} -fPIC -c own/own.c -o own/own.object && ar rcs own/libown.a own/own.object") or abort
$LIBPATH << "#{Dir.pwd}/own"
have_library('own', 'onig_compile') or abort
create_makefile('lacking')
""",
    "lacking/ext/lacking.c": """#include <ruby.h>
#if defined(HAVE_RB_HASH_TBL) || !defined(HAVE_RB_HASH_SIZE)
#error have_func
#endif
static VALUE size(VALUE self, VALUE h) { return rb_hash_size(h); }
static VALUE table(VALUE self, VALUE h) { return rb_hash_tbl(h, __FILE__, __LINE__) ? Qtrue : Qfalse; }
int onig_compile(int x);
static VALUE own(VALUE self) { return INT2FIX(onig_compile(4)); }
void Init_lacking(void) {
    rb_define_module_function(rb_define_module("Lacking"), "size", size, 1);
    rb_define_module_function(rb_define_module("Lacking"), "table", table, 1);
    rb_define_module_function(rb_define_module("Lacking"), "own", own, 0);
}
""",
    "vernier/lib/vernier/collector.rb": "class Vernier\n  class Collector\n    class TimeCollector\n    end\n  end\nend\n",
    "giver/giver.gemspec": GEMSPEC.format(name="giver", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "giver/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('giver')\n",
    "giver/ext/giver.c": "#include <ruby.h>\nVALUE giver_call(VALUE x) { return rb_funcall(x, rb_intern(\"call\"), 0); }\nvoid Init_giver(void) { rb_define_module(\"Giver\"); }\n",
    "taker/taker.gemspec": GEMSPEC.format(name="taker", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "taker/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('taker')\n",
    "taker/ext/taker.c": """#include <ruby.h>
VALUE giver_call(VALUE x);
static VALUE take(VALUE self, VALUE x) { return rb_ary_new_from_args(1, giver_call(x)); }
void Init_taker(void) { rb_define_module_function(rb_define_module("Taker"), "take", take, 1); }
""",
    # one that needs xz, as nokogiri does, and one with a library that is compiled for this machine
    "needy/needy.gemspec": GEMSPEC.format(name="NAME", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "needy/ext/extconf.rb": """require 'mkmf'
abort 'tar (child): xz: Cannot exec: not found' if ENV['WHAT'] == 'xz'
abort 'Please install the `pkg-config` utility.' if ENV['WHAT'] == 'pkg'
File.write('plain.c', 'int plain(void) { return 1; }')
system('clang -c plain.c') or raise
system('ar rc libplain.a plain.o') or raise
$LIBPATH << Dir.pwd
$libs = '-lplain'
create_makefile('needy')
""",
    "needy/ext/needy.c": "#include <ruby.h>\nvoid Init_needy(void) {}\n",
    # one with C++. The object file of the C file, which is compiled first, must not be left over from the first attempt
    # Rust, without Rust: rb_sys here does with a C file what the gem, cargo and rustc do
    "rusty/rusty.gemspec": GEMSPEC.format(name="rusty", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "rusty/ext/extconf.rb": "require 'mkmf'\nrequire_relative 'rb_sys/mkmf'\ncreate_rust_makefile('rusty') { |r| r.env = { 'OF_THE_GEM' => 'yes' } }\n",
    "rusty/ext/rusty.c": """#include <ruby.h>
VALUE hidden(VALUE self, VALUE v) { return rb_funcall(v, rb_intern("upcase"), 0); }
void Init_rusty(void) { rb_define_module_function(rb_define_module("Rusty"), "up", hidden, 1); }
""",
    "rusty/ext/rb_sys/mkmf.rb": """module RbSys
  module Mkmf
    Builder = Struct.new(:target, :env)
    def create_rust_makefile(target)
      r = Builder.new(nil, {})
      yield r
      linker = r.env.find { |k, _| k.match?(/\\ACARGO_TARGET_.*_LINKER\\z/) }.last
      p r.env.keys.grep_v(/CARGO_TARGET/), RbConfig::MAKEFILE_CONFIG["CC"].start_with?(linker)
      mac = RUBY_PLATFORM.include?("darwin")
      File.write("exported", mac ? "_Init_rusty\\n" : "{\\n  global:\\n    Init_rusty;\\n\\n  local:\\n    *;\\n};\\n")
      hide = mac ? "-dynamiclib -Wl,-exported_symbols_list -Wl,#{Dir.pwd}/exported" : "-shared -Wl,--version-script=#{Dir.pwd}/exported"
      File.write("Makefile", <<~MAKE)
        rusty.#{RbConfig::CONFIG["DLEXT"]}: #{__dir__}/../rusty.c
        \\t#{RbConfig::MAKEFILE_CONFIG["CC"]} -I#{RbConfig::CONFIG["rubyhdrdir"]} -I#{RbConfig::CONFIG["rubyarchhdrdir"]} -fPIC -w -c $< -o rusty.o
        \\t#{linker} rusty.o #{hide} -o $@
        install: rusty.#{RbConfig::CONFIG["DLEXT"]}
        \\tcp $< $(sitearchdir)
        clean:
        .PHONY: clean install
      MAKE
    end
  end
end
include RbSys::Mkmf
""",
    "cpp/cpp.gemspec": GEMSPEC.format(name="cpp", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "cpp/ext/extconf.rb": """require 'mkmf'
p [have_func('rb_str_new'), have_func('rb_no'), have_library('m', 'floor'), have_library('nothing'), check_sizeof('long'), pkg_config('nothing')]
# rmagick says so for its files, and numo-narray deletes all object files before it compiles
flags = $CPPFLAGS
$CPPFLAGS += ' -x c++'
p try_link("class A {}; int main() { return sizeof(A) - 1; }")
$CPPFLAGS = flags
$cleanfiles << '*.o'
create_makefile('cpp')
""",
    # Extensions that find another OpenSSL than .NET: an old one, which has almost nothing, and one from the future
    **{f"{name}/{name}.gemspec": GEMSPEC.format(name=name, version="0.1.0", more='s.extensions = ["ext/extconf.rb"]') for name in ("oldssl", "newssl")},
    **{f"{name}/ext/extconf.rb": f"""require 'mkmf'
here = File.expand_path('ssl')
Dir.mkdir(here)
File.write('ssl/map', 'OPENSSL_{version} {{ global: *; }};')
system("#{{RbConfig::CONFIG['CC']}} -shared -fPIC -Wl,-soname,libssl.so.3 -Wl,--version-script=ssl/map -o ssl/libssl.so.3 #{{__dir__}}/fake/ssl.c", exception: true)
$LDFLAGS << " -Wl,-rpath,#{{here}}"
$LOCAL_LIBS << " #{{here}}/libssl.so.3"
create_makefile('{name}')
""" for name, version in (("oldssl", "3.0.0"), ("newssl", "99.1.0"))},
    **{f"{name}/ext/fake/ssl.c": "int OPENSSL_init_ssl(unsigned long a, const void *b) { return 42; }\n" for name in ("oldssl", "newssl")},
    **{f"{name}/ext/{name}.c": f"""#include <ruby.h>
int OPENSSL_init_ssl(unsigned long, const void *);
void Init_{name}(void) {{ rb_define_global_const("SSL", INT2FIX(OPENSSL_init_ssl(0, 0))); }}
""" for name in ("oldssl", "newssl")},
    "chooser/chooser.gemspec": GEMSPEC.format(name="chooser", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "chooser/ext/extconf.rb": "require 'mkmf'\n$defs << '-DHAVE_LIBCHOSEN' if have_library('chosen', 'chosen')\nhave_library('nowhere')\npkg_config('packed')\ncreate_makefile('chooser')\n",
    "chooser/ext/chooser.c": """#include <ruby.h>
#ifdef BROKEN
#error broken
#endif
#ifdef HAVE_LIBCHOSEN
int chosen(void);
#else
static int chosen(void) { return 1; }
#endif
void Init_chooser(void) { rb_define_global_const("CHOSEN", INT2FIX(chosen())); }
""",
    "chooser/bin/pkg-config": "#!/bin/sh\n[ \"$PKG_CONFIG_PATH\" = here ]\n",
    "chooser/system/chosen.c": "int chosen(void) { return 2; }\n",
    # a profiler: its timer sends signals, and Boule tells it what it cannot do in their handlers
    "stackprof/stackprof.gemspec": GEMSPEC.format(name="stackprof", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "stackprof/lib/stackprof.rb": "require 'stackprof/stackprof'\ndef StackProf.use_postponed_job! = puts('uses jobs')\n",
    "stackprof/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('stackprof/stackprof')\n",
    "stackprof/ext/stackprof.c": """#include <ruby.h>
#include <ruby/debug.h>
#include <pthread.h>
#include <signal.h>
#include <sys/time.h>
static VALUE label = Qnil;
static pthread_t ruby;
static rb_postponed_job_handle_t handle;
static void job(void *data)
{
    VALUE frame;
    if (rb_profile_frames(0, 1, &frame, NULL)) label = rb_profile_frame_full_label(frame);
}
static void sample(int signal)
{
    if (ruby_native_thread_p()) rb_postponed_job_trigger(handle);
    else pthread_kill(ruby, signal);
}
static VALUE start(VALUE self)
{
    struct sigaction how = { 0 };
    struct itimerval once = { { 0 }, { 0, 20000 } };
    how.sa_handler = sample;
    how.sa_flags = SA_RESTART;
    ruby = pthread_self();
    handle = rb_postponed_job_preregister(0, job, NULL);
    sigaction(SIGALRM, &how, NULL);
    setitimer(ITIMER_REAL, &once, NULL);
    return Qnil;
}
static VALUE seen(VALUE self) { return label; }
void Init_stackprof(void)
{
    VALUE m = rb_define_module("StackProf");
    rb_gc_register_address(&label);
    rb_define_module_function(m, "start", start, 0);
    rb_define_module_function(m, "seen", seen, 0);
}
""",
    # its selectors in C are slower in Boule than the one in Ruby, which is the default there
    "selector/io-event.gemspec": GEMSPEC.format(name="io-event", version="0.1.0", more=""),
    "selector/lib/io/event/selector.rb": """module IO::Event
  module Selector
    class EPoll; end
    class Select
      def initialize = @interrupt = self
      def signal = puts("signal")
      def select = wakeup
      def wakeup = false
    end
    def self.default(env = ENV) = env["IO_EVENT_SELECTOR"] ? const_get(env["IO_EVENT_SELECTOR"]) : EPoll
    def self.nonblock(io) = raise
  end
end
""",
    "selector/lib/io/event/selector/nonblock.rb": "def (IO::Event::Selector).nonblock(io) = yield\n",
    "waiter/waiter.gemspec": GEMSPEC.format(name="waiter", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "waiter/ext/extconf.rb": "require 'mkmf'\ncreate_makefile('waiter')\n",
    "waiter/ext/waiter.c": """#include <ruby.h>
#include <ruby/io.h>
#include <poll.h>
static VALUE readable(VALUE self, VALUE io)
{
    struct pollfd p = { rb_io_descriptor(io), POLLIN, 0 };
    return INT2FIX(poll(&p, 1, 0) == 1 ? p.revents : 0);
}
void Init_waiter(void) { rb_define_module_function(rb_define_module("Waiter"), "readable", readable, 1); }
""",
    # a select of its own files, and a library of the system that is named before the archive that needs it, as in hiredis-client
    "early/early.gemspec": GEMSPEC.format(name="early", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "early/ext/extconf.rb": """require 'mkmf'
unless RUBY_PLATFORM.include?('darwin')
  library = "#{Dir.pwd}/libgiven.so"
  system("cc -shared -fPIC -Wl,-soname,#{library} given/given.c -o #{library} && cc -c -fPIC given/uses.c -o uses.o && ar rcs libuses.a uses.o") or raise
  $LDFLAGS << " -L#{Dir.pwd} -lgiven"
  $libs << " #{Dir.pwd}/libuses.a"
  $defs << '-DGIVEN'
end
create_makefile('early')
""",
    "early/ext/given/given.c": "int given(void) { return 5; }\n",
    "early/ext/given/uses.c": "int given(void);\nint uses(void) { return given() + 1; }\n",
    "early/ext/early.c": """#include <ruby.h>
#include <unistd.h>
#ifdef GIVEN
int uses(void);
#else
static int uses(void) { return 6; }
#endif
static VALUE selected(VALUE self, VALUE text)
{
    int ends[2];
    rb_fdset_t set;
    struct timeval t = { 0, 1000 };
    if (pipe(ends) || (RSTRING_LEN(text) && write(ends[1], RSTRING_PTR(text), RSTRING_LEN(text)) < 0)) rb_sys_fail("pipe");
    rb_fd_init(&set);
    rb_fd_set(ends[0], &set);
    int n = rb_thread_fd_select(ends[0] + 1, &set, NULL, NULL, &t);
    rb_fd_term(&set);
    close(ends[0]);
    close(ends[1]);
    return INT2FIX(n);
}
void Init_early(void)
{
    VALUE m = rb_define_module("Early");
    rb_define_const(m, "USES", INT2FIX(uses()));
    rb_define_module_function(m, "selected", selected, 1);
}
""",
    "shared/cpp/README": "",
    "shared/counter/README": "",
    "shared/second.gemspec": GEMSPEC.format(name="second", version="0.1.0", more='s.extensions = ["second/extconf.rb"]'),
    "shared/second/extconf.rb": "require 'mkmf'\ncreate_makefile('second')\n",
    "shared/second/second.c": "#include <ruby.h>\nvoid Init_second(void) { rb_define_module(\"Second\"); }\n",
    "shared/app/Gemfile": "git '..', glob: '{,*/}*.gemspec' do\n  gem 'cpp'\n  gem 'counter'\n  gem 'second'\nend\n",
    "cpp/ext/a.c": "#include <ruby.h>\nlong length_of(VALUE s) { return RSTRING_LEN(s); }\n",
    "cpp/ext/b.cc": """#include <ruby.h>
#include <stdexcept>
#include <string>
extern "C" long length_of(VALUE);
static VALUE half(VALUE self, VALUE s) {
    try {
        if (length_of(s) % 2) throw std::runtime_error("odd: " + std::string(RSTRING_PTR(s), RSTRING_LEN(s)));
        return LONG2NUM(length_of(s) / 2);
    } catch (const std::exception &e) { self = rb_exc_new_cstr(rb_eArgError, e.what()); }
    rb_exc_raise(self);
}
extern "C" void Init_cpp() { rb_define_module_function(rb_define_module("Cpp"), "half", half, 1); }
""",
    # what clang gives its linker: files of the system with and without a directory
    "needy/linker.rb": """require 'boule/c_compiler'
C = Boule::CCompiler
File.write('main.c', 'int main(void) { return 0; }')
system(C.clang, *C.flags, '-flto', '-c', 'main.c', '-o', 'main.o') or raise
p system(ld = C.linker, '-m', 'aarch64linux', '-o', 'main', '/usr/lib/aarch64-linux-gnu/Scrt1.o', 'crti.o', 'main.o', '-lc')
def C.link = 'another'
p C.linker == ld
""",
    "compiled/Gemfile": "source 'https://rubygems.org'\ngem 'counter'\n",
    "compiled/app.rb": "require 'bundler/setup'\nrequire 'counter'\np Counter.twice('abca', 'a')\n",
    # the download of the compiler, with an archive that has only one file
    "download.rb": """require 'boule/c_compiler'
require 'digest'
C = Boule::CCompiler
platform = C.platform
file = "served/c-compiler-#{C::VERSION}-#{platform}.tar.gz"
C::SUMS.clear
puts C.problem
C::SUMS[platform] = '0' * 64
File.write(file, 'no archive')
puts C.problem, Dir.exist?(C.directory)
File.delete(file)
require "fileutils"
FileUtils.mkdir_p(old = "#{File.dirname(C.directory)}/new-old")
File.utime(0, 0, old)
C::SUMS[platform] = Digest::SHA256.file('served/archive').hexdigest
puts C.problem
File.rename('served/archive', file)
p 3.times.map { Thread.new { C.problem } }.map(&:value)
puts File.read("#{C.directory}/rilica/rilica.dll"), Dir.children(File.dirname(C.directory)).size
""",
    # a server like rubygems.org. Its gem `variant` has a C extension for CRuby on this platform, and `tool` only a program
    "index.rb": """require 'rubygems/package'
require 'fileutils'
require 'digest'
local = Gem::Platform.local
everything = { 'variant' => %w[1.0.0 1.1.0], 'tool' => %w[1.0.0] }
FileUtils.mkdir_p(%w[served/gems served/info served/quick/Marshal.4.8 making/lib])
versions = everything.map do |name, numbers|
  lines = numbers.product(['ruby', local]).map do |version, platform|
    File.write("making/lib/#{name}.rb", "#{name.upcase} = '#{version} #{platform == local ? :local : :general}'\n")
    spec = Gem::Specification.new(name, version) do |s|
      s.summary, s.authors, s.license, s.homepage = 'A test', ['Boule'], 'MIT', 'https://example.com'
      s.platform, s.files = platform, ["lib/#{name}.rb"]
      s.required_ruby_version = name == 'variant' && platform == local ? ['>= 3.0', '< 4.1.dev'] : '>= 3.0'
      if s.required_ruby_version.requirements.size == 2
        s.files << 'lib/variant.so'
        File.write('making/lib/variant.so', '')
      end
    end
    file = Dir.chdir('making') { Gem::Package.build(spec) }
    FileUtils.mv("making/#{file}", 'served/gems')
    File.binwrite("served/quick/Marshal.4.8/#{spec.full_name}.gemspec.rz", Gem.deflate(Marshal.dump(spec)))
    needs = spec.required_ruby_version.requirements.map { |x| x.join(' ') }.join('&')
    "#{spec.full_name.delete_prefix("#{name}-")} |checksum:#{Digest::SHA256.file("served/gems/#{file}").hexdigest},ruby:#{needs}"
  end
  File.write("served/info/#{name}", info = ['---', *lines, ''].join("\n"))
  "#{name} #{lines.map { |x| x[/\\S+/] }.join(',')} #{Digest::MD5.hexdigest(info)}\n"
end
File.write('served/versions', "created_at: 2026-01-01T00:00:00Z\n---\n#{versions.join}")
%w[new_lock old_lock ruby_lock frozen_lock].each do |x|
  FileUtils.mkdir_p(x)
  File.write("#{x}/Gemfile", "source ENV['SERVER']\ngem 'variant'\ngem 'tool'\n")
  File.write("#{x}/app.rb", "require 'bundler/setup'\nrequire 'variant'\nrequire 'tool'\np VARIANT, TOOL\n")
  next if x == 'new_lock' # the others were written by CRuby
  platform, variant, bundler = x == 'ruby_lock' ? ['ruby', '', '2.4.22'] : [local, "-#{local}", '4.0.0']
  File.write("#{x}/Gemfile.lock", "GEM\n  remote: #{ENV['SERVER']}/\n  specs:\n    tool (1.0.0#{variant})\n    variant (1.0.0#{variant})\n\n" \\
    "PLATFORMS\n  #{platform}\n\nDEPENDENCIES\n  tool\n  variant\n\nBUNDLED WITH\n  #{bundler}\n")
end
""",
    "signed/signed.gemspec": GEMSPEC.format(name="signed", version="1.0.0", more='s.cert_chain, s.signing_key = ["../gem-public_cert.pem"], "../gem-private_key.pem"'),
    "signed/lib/signed.rb": "SIGNED = true\n",
    "app/Gemfile": "source 'https://rubygems.org'\ngem 'hello'\n",
    "app/app.rb": "require 'bundler/setup'\nrequire 'hello'\nputs Hello.to('app'), Gem.loaded_specs['hello'].full_gem_path.sub(Dir.pwd, '')\n",
    "path/Gemfile": "gem 'hello', path: '../hello'\ngem 'json'\n",
    "path/probe.rb": "#!/usr/bin/env ruby\nbegin; require 'logger'; rescue LoadError => e; puts e.message; end\nrequire 'boule/c_compiler'\n"
        "p [true, false].include?(Boule::CCompiler.new_stdcxx?)\n",
    "path/app.rb": "require 'bundler/setup'\nBundler.require\nputs Hello.to('path'), Bundler::ORIGINAL_ENV['HOME'] == ENV['HOME']\n",
    # one directory with two gems, whose RBS types are wrong
    "wrong/wrong.gemspec": GEMSPEC.format(name="wrong", version="1.0", more=""),
    "wrong/lib/wrong.rb": "module Wrong\n  #: () -> Integer\n  def self.a = 'a'\nend\n",
    "wrong/part/wrong-part.gemspec": GEMSPEC.format(name="wrong-part", version="1.0", more=""),
    "wrong/part/lib/part.rb": "module Part\n  #: () -> Integer\n  def self.b = 'b'\nend\n",
    "types/Gemfile": "path('../wrong') { gem 'wrong'; gem 'wrong-part' }\n",
    "types/app.rb": "require 'wrong'\nrequire 'part'\nputs [-> { Wrong.a }, -> { Part.b }].map { |x| x.call rescue 'TypeError' }.join(' ')\n",
    "types/inline.rb": "require 'bundler/inline'\ngemfile { path('../wrong') { gem 'wrong'; gem 'wrong-part' } }\nload 'app.rb'\n",
    "inline.rb": "require 'bundler/inline'\ngemfile { gem 'hello', path: 'hello'; gem 'json' }\nputs Hello.to('inline')\nbegin; require 'logger'; rescue LoadError => e; puts e.message; end\n",
}
# Each has a directory, a command, its exit status, and parts of what it prints (or, after !, what it does not print), in any order.
STEPS = [
    (".", "boule gem --version", 0, ["4.0."]),
    # programs and libraries that Boule comes with, as CRuby does
    (".", "printf 'require \"csv\"\\n\"a,b\".parse_csv\\nexit\\n' | boule irb -f", 0, ['\n["a", "b"]\n']),
    (".", "PATH=/usr/bin:/bin:$(dirname $(command -v boule)); boule -S rake --version && boule -S rdoc --version && boule -S ri --version", 0, ["rake, version 13.3.1\n7.0.4\n"]),
    ("shipped", "boule bundle install --local && boule bundle exec rake", 0, ["Bundle complete!", 'rake 13.3.1, csv 3.3.5, #<LoadError: cannot load such file -- matrix>']),
    ("shipped", "boule -rbundler/setup -e 'require \"csv\"; p CSV.parse_line(\"1,2\")'", 0, ['["1", "2"]']),
    # the debugger, also from irb, and a newer version of it, which has no extension either
    (".", "printf 'x = 1\\ny = 2\\np x + y\\n' > stop.rb && printf 'n\\nn\\np [x, y]\\nc\\n' | NO_COLOR=1 RUBY_DEBUG_NO_RELINE=1 boule -S rdbg stop.rb", 0, ["=> [1, 2]\n", "(rdbg) 3\n"]),
    (".", "printf 'def f(a)\\n  binding.irb\\n  b = a * 2\\n  b\\nend\\np f(4)\\n' > irb_stop.rb && printf 'next\\nnext\\nc\\n' | NO_COLOR=1 boule irb_stop.rb", 0, ["=>   4|   b\n", "\n8\n"]),
    ("debug", "boule gem build debug.gemspec && boule gem install --local debug-99.0.gem && boule -e 'require \"debug\"; p DEBUGGER__' && boule gem uninstall debug --version 99.0", 0, ["\n99\n", "Successfully uninstalled debug-99.0"]),
    ("bootsnap", "boule gem build bootsnap.gemspec && boule gem install --local bootsnap-99.0.gem && boule -e 'require \"bootsnap\"' && boule gem uninstall bootsnap", 0, ["\ntrue\n", "Successfully uninstalled bootsnap-99.0", "!without its C extension"]),
    ("bootsnap", "boule -Ilib -e 'require \"bootsnap/cli\"; p Bootsnap::CLI.new.run(\"precompile\", \"app/\", \"lib/\")'", 0, ["0\n"]),
    # threads that ask for the same gem, of which only the first lines are read so far, while its file runs
    ("bootsnap", """boule gem build bootsnap.gemspec && boule gem install --local bootsnap-99.0.gem && boule -e '
        Gem::Specification.singleton_class.prepend(Module.new { def load(file) = super.tap { sleep 0.3 } })
        s = Gem::Specification.find_by_name("bootsnap")
        p s.stubbed?, 4.times.map { |x| Thread.new { sleep x * 0.05; s.summary } }.map(&:value), s.stubbed?' && boule gem uninstall bootsnap""", 0,
     ['\ntrue\n["A test", "A test", "A test", "A test"]\nfalse\n']),
    # as `rails new` does it, and the same under Bundler
    (".", "boule -e 'p system(Gem.ruby, Gem.bin_path(\"bundler\", \"bundle\"), \"version\"), Gem::Specification.find_by_name(\"bundler\").default_gem?, gem(\"bundler\")'", 0, ["\ntrue\ntrue\nfalse\n"]),
    (".", "boule -e 'gem \"bundler\", \"< 3\"'", 1, ["did find: [bundler-4.0."]),
    # not the shell script of rbenv in PATH, but a project's own program
    (".", "mkdir -p shims && for x in rake hello; do printf '#!/bin/sh\\necho wrong\\n' > shims/$x; chmod +x shims/$x; done; PATH=$PWD/shims:$PATH boule -S rake --version", 0, ["rake, version 13.3.1", "!no Ruby script"]),
    (".", "mkdir -p own && printf '#!/usr/bin/env ruby\nputs :mine\n' > own/rake; PATH=$PWD/shims:$PWD/own:$PATH boule -S rake --version", 0, ["mine\n", "!13.3.1"]),
    # one with a C extension, which the build has compiled, and what needs it
    ("rbs", "boule bundle install --local && boule bundle exec rbs --version && boule bundle exec typeprof --version", 0, ["Bundle complete!", "rbs 3.10.0\n", "typeprof 0.31.1", "!extensions are not built"]),
    ("rbs", "boule gem list '^rbs$' && boule -e 'require \"repl_type_completor\"; p ReplTypeCompletor.analyze(\"[1].first.succ.to_s.upc\", binding: binding).completion_candidates'", 0, ["rbs (3.10.0)", '["ase", "ase!"]', "!extensions are not built"]),
    (".", "echo 'class Stone; def price(x, y: 1) = 3; end' > stone.rb && boule -S rbs prototype runtime -R stone.rb Stone", 0, ["def price: (untyped x, ?y: untyped) -> untyped"]),
    # a newer one without its extension is of no use
    ("rbs", "boule gem build rbs.gemspec && BOULE_CLANG=no-clang boule gem install --local rbs-99.0.gem && boule -e 'require \"rbs\"; p RBS::VERSION' && boule gem uninstall rbs --version 99.0", 0, ["rbs-99.0 is installed without its C extension", '"3.10.0"\n', "Successfully uninstalled rbs-99.0"]),
    # also without irb in the Gemfile
    ("shipped", "echo 'p x + 1' | boule -rbundler/setup -e 'x = 41; binding.irb; require \"csv\"; p CSV::VERSION'", 0, ["irb used to be loaded from the standard library", "\n42\n", '"3.3.5"\n', "!LoadError"]),
    ("shipped", "boule bundle exec irb", 1, ["irb is not currently included in the bundle"]),
    ("shipped", "boule gem build csv.gemspec && boule gem install --local --document ri csv-99.0.gem && boule -S ri --no-pager CSV", 0, ["Installing ri documentation for csv-99.0", "Also found in:\n  gem csv-99.0"]),
    (".", "boule gem uninstall csv --version 99.0 && test ! -e $HOME/.local/share/gem/boule/4.0.0/doc/csv-99.0/ri", 0, ["Successfully uninstalled csv-99.0"]),
    (".", "boule gem list csv", 0, ["csv (3.3.5)"]),
    (".", "GEM_HOME=$PWD GEM_PATH=$PWD boule -e 'require \"csv\"'", 1, ["cannot load such file -- csv"]), # as in CRuby
    # a CRuby in PATH may have newer ones, which do not count, but a newer one for Boule does
    ("shipped", "boule gem build csv.gemspec && GEM_HOME=$HOME/.local/share/gem/ruby/4.0.0 boule gem install --local csv-99.0.gem && boule -e 'require \"csv\"; p CSV::VERSION'", 0, ['"3.3.5"\n']),
    ("shipped", "boule gem install --local csv-99.0.gem && boule -e 'require \"csv\"; p CSV::VERSION' && boule gem uninstall csv --version 99.0 && rm -r $HOME/.local/share/gem/ruby", 0, ['"99.0"\n']),
    (".", "boule gem env home", 0, ["/.local/share/gem/boule/4.0.0"]),
    ("hello", "boule gem build hello.gemspec", 0, ["File: hello-1.2.0.gem"]),
    ("native", "boule gem build native.gemspec", 0, ["File: native-0.1.0.gem"]),
    ("json", "boule gem build json.gemspec", 0, ["File: json-99.0.0.gem"]),
    (".", "BOULE_CLANG=no-clang boule gem install --local json/json-99.0.0.gem hello/hello-1.2.0.gem", 0,
     ["2 gems installed", "json-99.0.0 is installed without its C extension: no-clang is not installed", "Until then, Boule goes on with its own json 2.", "!ERROR"]),
    (".", "BOULE_CLANG=no-clang boule gem install --local native/native-0.1.0.gem", 0, ["native-0.1.0 is installed without its C extension: no-clang is not installed", "`boule gem pristine native` compiles it", "1 gem installed"]),
    (".", "boule gem list", 0, ["hello (1.2.0)", "json (99.0.0, default: 2.", "bundler (default: 4.0."]),
    # not the gems that come with Boule, nor the programs of its Bundler. Without a compiler, so that none is downloaded
    (".", "BOULE_CLANG=no-clang boule gem pristine --all", 0, ["Restored hello-1.2.0", "Restored json-99.0.0", "!rbs", "!bundler", "!csv"]),
    (".", "boule gem pristine rbs hello bundler && boule gem pristine rbs", 0, ["Skipped rbs-3.10.0, it comes with Boule\n", "Skipped bundler-4.0.", "Restored hello-1.2.0", "!Restored rbs", "!Restored bundler"]),
    (".", "GEM_HOME=$PWD/no-gems GEM_PATH=$PWD/no-gems boule gem pristine --all", 0, ["There are no gems to restore"]),
    (".", "boule -e 'require \"hello\"; puts Hello.to(1)'", 0, ['{"hello":1}']),
    (".", "hello you", 0, ['{"hello":"you"}']),
    # Files that only the original RubyGems and Bundler have
    (".", "boule -w original.rb", 0, ['["hello"]\nfalse\ntrue\ntrue\n"1.2.0"\n["hello", true]\n"packed"\nnil\n["boule", true]\n', "!warning"]),
    (".", "boule -w meanwhile.rb", 0, ['[[Hash, "{\\"hello\\":1}"]]\ntrue\ntrue\nfalse\nfalse\n1\n', "!warning"]), # while other threads use gems
    (".", "boule -w -rbundler timeout.rb", 0, ['true\n"Gem::Package"\n"Bundler::GemHelper"\n', "!warning"]),
    (".", "boule -w helper.rb", 0, ['true\nClass\n"uninitialized constant Bundler::Nothing"\n"uninitialized constant Gem::Nothing"\n', "!warning"]),
    (".", "boule -Icompiler -rrake/baseextensiontask -e 't = Rake::BaseExtensionTask.new(:a); p t.send(:binary), t.send(:binary, RUBY_PLATFORM), t.send(:binary, \"other\")'", 0, ['"a.so.dll"\n"a.so.dll"\n"a.so"\n']),
    ("tasks", "boule bundle install --local && boule bundle exec rake build && boule bundle exec rake -T && boule -rbundler/setup -S rake build", 0,
     ["tasks 0.1.0 built to pkg/tasks-0.1.0.gem.\nrake build", "# Build tasks-0.1.0.gem into the pkg directory", "!ignoring", "!warning"]),
    (".", "boule gem install --local hello/hello-1.2.0.gem", 0, ["1 gem installed"]),
    (".", "PATH=$PWD/shims:$PATH boule -S hello me", 0, ["!wrong", "!no Ruby script"]),
    ("hello", "sed -i.old s/1.2.0/1.3.0/ hello.gemspec && boule gem build hello.gemspec", 0, ["File: hello-1.3.0.gem"]),
    ("hello", "boule gem install --local hello-1.3.0.gem", 0, ["Successfully installed hello-1.3.0"]),
    (".", "hello you && boule gem uninstall hello --version 1.3.0 && hello you", 0, ['{"hello":"you"}', "Successfully uninstalled hello-1.3.0"]),
    ("built", "boule gem build built.gemspec", 0, ["File: built-0.1.0-"]),
    (".", "boule gem install --local built/built-0.1.0-*.gem", 0, ["has a C extension that was compiled for CRuby, which Boule cannot use", "1 gem installed"]),
    (".", "boule -e 'require \"built\"'", 1, ["is installed without its C extension"]),
    ("newer", "boule gem build newer.gemspec", 0, ["File: newer-0.1.0.gem"]),
    (".", "boule gem install --local newer/newer-0.1.0.gem", 0, ["1 gem installed"]),
    (".", "boule -e 'require \"newer\"; p NEWER, JSON::VERSION'", 0, ['"1"', '"2.', "warning: a gem needs json (>= 50), but Boule uses its own json 2."]),
    (".", "boule -e 'require \"json\"; gem \"json\"; require \"newer\"; p NEWER'", 0, ['"1"', "warning: a gem needs json (>= 50)"]),
    ("decimal/99.0.0", "boule gem build bigdecimal.gemspec && boule gem install --local bigdecimal-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule", "!C extension"]),
    ("selector", "boule gem build io-event.gemspec && boule gem install --local io-event-0.1.0.gem", 0, ["1 gem installed"]),
    (".", "boule -e 'require \"io/event/selector\"; S = IO::Event::Selector; p S.default, S.default({\"IO_EVENT_SELECTOR\" => \"EPoll\"}), S.nonblock($stdin) { 1 }'", 0,
     ["IO::Event::Selector::Select\nIO::Event::Selector::EPoll\n1\n"]),
    # a thread that is about to wait has to be woken up, too
    (".", "boule -e 'require \"io/event/selector\"; s = IO::Event::Selector::Select.new; p s.select, Thread.new { s.wakeup }.value'", 0, ["signal\nfalse\ntrue\n"]),
    ("console", "boule gem build io-console.gemspec && boule gem install --local io-console-0.9.6.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("console", "boule app.rb", 0, ['IO::Console::Mode\nNotImplementedError\n"0.9.6"\nfalse\n1\ntrue\nfalse\n"unknown tty type: :x"\n255\n(1/2)\nfalse\n(51/2)\n0\n']),
    ("console", "boule -rio/console -e 'p IO::ConsoleMode::VERSION, $stdin.respond_to?(:input_pending?)'", 0, ['"0.8.2"', "false"]),
    ("digest", "boule gem build digest.gemspec && boule gem install --local digest-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("digest/etc", "boule gem build etc.gemspec && boule gem install --local etc-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("digest", "boule app.rb", 0,
     ['"99.0.0"\n"99.0.0"\n"352441c2"\n64\naf1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262\n'
      "de1e5fa0be70df6d2be8fffd0e99ceaa8eb6e8c93a63f2d8d1c30ecb6b263dee\n42214739f095a406f3fc83deb889744ac00df831c10daa55189b5d121c855af7\n"
      "d00278ae47eb27b34faecf67b4fe263f82d5412916c1ffd97c8cb7fb814b8444\naae792484c8efe4f19e2ca7d371d8c467ffb10748d8a5a1ae579948f718a2a63\n"
      "bc3e3d41a1146b069abffad3c0d44860cf664390afce4d9661f7902e7943e085\n"]),
    (".", "boule -rdigest -retc -e 'p Digest::VERSION, Etc::VERSION, (require \"digest/crc32\" rescue 0)'", 1, ["cannot load such file -- digest/crc32"]),
    ("digest/other", "boule gem build other.gemspec && boule gem install --local other-0.1.0.gem", 0, ["1 gem installed"]),
    (".", "boule -e 'p require(\"digest/crc32\"), require(\"digest/crc32\"), Digest::CRC32.digest(\"\"), require(\"digest/blake3.rb\"), $blake3'", 0,
     ['true\nfalse\n"of the gem"\ntrue\n"of the gem"\n']),
    (".", "boule -rdigest -e 'p Digest::CRC32.digest(\"\")'", 0, ['"of the gem"\n']),
    ("digest", "boule app.rb", 0, ['"99.0.0"\n"99.0.0"\n"352441c2"\n64\n']),
    ("zlib", "boule gem build zlib.gemspec && boule gem install --local zlib-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("zlib", "boule app.rb newer", 0,
     ['99.0.0\ndump: "abc"\nflush: "abc"\ndictionary: "hello"\nheader: "abc"\nwrong header: Zlib::GzipFile::Error, header crc mismatch\n'
      'buffer: "abc"\nlimit: ArgumentError, invalid limit: 0 for readlines\ncharacters: [12354, 12288, 64]\nseparator: 5\n'
      'busy: Zlib::InProgressError, zlib stream is in progress\ninput: ArgumentError, cannot inflate into the input string\n'
      'params: true\nempty: ["abcabc"]\nafter the end: "more"\nrest: 40000\n']),
    ("zlib", "boule app.rb", 0,
     ['3.2.3\ndump: NoMethodError, undefined method \'dump\' for module Zlib\nflush: Zlib::BufError, buffer error\n'
      'dictionary: Zlib::BufError, buffer error\nheader: Zlib::GzipFile::Error, multi-part gzip file is not supported\n'
      'wrong header: Zlib::GzipFile::Error, multi-part gzip file is not supported\nbuffer: ""\n'
      'characters: Encoding::UndefinedConversionError, "\\x82" from ASCII-8BIT to UTF-8\nseparator: 4\nbusy: false\nparams: true\n'
      'empty: ["abcabc"]\nafter the end: ""\nrest: 40000\n']),
    ("strscan", "boule gem build strscan.gemspec && boule gem install --local strscan-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("strscan", "boule app.rb newer", 0,
     ['99.0.0\n"the gem\'s"\ninteger: 31\nsize: 1\nwithin: nil\nUTF-8: 2\ntext: nil\ncopy: "b"\nagain: [0, nil]\nshorter: 1\nconstants: [:Error, :Version]\n']),
    ("strscan", "boule app.rb", 0,
     ["3.1.6\n0\ninteger: NoMethodError, undefined method 'integer_at' for an instance of StringScanner\nsize: 3\nwithin: \"\\xA2\"\nUTF-8: 2\ntext: 3\n"
      "copy: IndexError, undefined group name reference: x\nagain: [1, \"x\"]\nshorter: 3\nconstants: [:Error, :Id, :Version]\n"]),
    ("strscan", "boule -e 'gem \"strscan\"; p require(\"strscan.rb\"), require(\"strscan\"), StringScanner::Version'", 0, ['true\nfalse\n"99.0.0"\n']),
    # where characters begin is remembered, but not when the text changes
    ("strscan", "boule -e 'gem \"strscan\"; require \"strscan\"; t = \"漢字漢字\".encode(\"EUC-JP\"); s = StringScanner.new(t); s.pos = 4; "
     "p s.check(t.byteslice(4, 2))&.bytesize; t.replace(\"a漢字漢b\".encode(\"EUC-JP\")); p s.check(t.byteslice(4, 2))'", 0, ["2\nnil\n"]),
    # another library with such names is not the gem
    ("strscan", "boule -Iother -e 'p require(\"mine/strscan\"), require_relative(\"other/mine/strscan\"), $mine'", 0, ["true\nfalse\n1\n"]),
    ("decimal/1.0.0", "boule gem build bigdecimal.gemspec && boule gem install --local bigdecimal-1.0.0.gem", 0,
     ["1 gem installed", "Boule cannot use bigdecimal-1.0.0, and goes on with its own bigdecimal 4."]),
    ("decimal", "boule gem build wants.gemspec && boule gem install --local wants-0.1.0.gem", 0, ["1 gem installed"]),
    ("decimal", "boule app.rb", 0, ["nil", '"4.', "0.0"]),
    ("decimal", "boule -e 'gem \"bigdecimal\"; load \"app.rb\"'", 0, ['"99.0.0"\n"99.0.0"', "0.1e1"]),
    ("decimal", "boule -e 'gem \"bigdecimal\", \"< 2\"'", 1, ["bigdecimal"]),
    ("decimal", "boule -e 'require \"wants\"; load \"app.rb\"'", 0, ["warning: a gem needs bigdecimal (< 2), but Boule uses its own bigdecimal 4.", "nil", '"4.']),
    ("decimal", "boule -e 'gem \"bigdecimal\"; require \"wants\"'", 1, ["because bigdecimal-99.0.0 conflicts with bigdecimal (< 2)"]),
    # The variant for CRuby is not taken if there is a general one. The one with only a program is
    (".", "boule -rboule/original_rubygems index.rb && boule gem install --clear-sources --source $SERVER variant tool", 0, ["Successfully installed variant-1.1.0\n", "Successfully installed tool-1.0.0-", "2 gems installed", "!WARNING"]),
    (".", "boule -e 'require \"variant\"; require \"tool\"; p VARIANT, TOOL'", 0, ['"1.1.0 general"\n"1.0.0 local"\n']),
    ("new_lock", "export BUNDLE_PATH=vendor; boule bundle install && boule app.rb && cat Gemfile.lock", 0, ["Bundle complete!", "!compiled for CRuby", '"1.1.0 general"\n"1.0.0 local"\n', "variant (1.1.0)", "variant (1.1.0-"]),
    ("old_lock", "export BUNDLE_PATH=vendor; boule bundle install && boule app.rb && cat Gemfile.lock", 0, ["Bundle complete!", "!compiled for CRuby", '"1.0.0 general"\n"1.0.0 local"\n', "variant (1.0.0)", "variant (1.0.0-"]),
    ("ruby_lock", "export BUNDLE_PATH=vendor; boule bundle install && boule app.rb && cat Gemfile.lock", 0, ["Bundle complete!", "!compiled for CRuby", '"1.0.0 general"\n"1.0.0 local"\n', "!Installing Bundler", "!variant (1.0.0-", "PLATFORMS\n  ruby\n\n"]),
    ("frozen_lock", "export BUNDLE_PATH=vendor BUNDLE_FROZEN=true; boule bundle install && boule app.rb", 0,
     ["compiled for CRuby, which Boule cannot use", "`boule bundle lock --add-platform ruby` adds it to Gemfile.lock", '"1.0.0 local"\n"1.0.0 local"\n']),
    ("frozen_lock", "export BUNDLE_PATH=vendor; boule bundle lock --add-platform ruby && BUNDLE_FROZEN=true boule bundle install && BUNDLE_FROZEN=true boule app.rb", 0, ["!compiled for CRuby", '"1.0.0 general"\n"1.0.0 local"\n']),
    ("concurrent", "boule -Ilib app.rb", 0, ["[:a, :a=, :b, :b=]\n1\n1\n[:@volatile_b, :@volatile_a]\nnil\n\"boule\"\ntrue\nfalse\n"]),
    ("concurrent", "boule -Ilib -e 'autoload :Concurrent, \"concurrent/synchronization\"; p Concurrent.on_cruby?'", 0, ["true\n"]),
    ("concurrent", "boule -Inewer -e 'require \"concurrent/utility/engine\"; p Concurrent.on_cruby?, Concurrent.singleton_methods(false)'", 0, ["false\n[]\n"]),
    ("concurrent", "for d in none class own; do boule -I$d -e 'p require(\"concurrent/utility/engine\"), defined?(Concurrent) && Concurrent.on_cruby?'; done", 0, ["true\nnil\ntrue\n:own\ntrue\n:own\n"]),
    ("rails", "boule -Ilib app.rb", 0, ['{first_lineno: 3, first_column: 19, last_column: 25, snippet: "a = 1; a.to_s; post.title; a\\n"}\nnil\nnil\nnil\nnil\nnil\nnil\nTypeError\nTypeError\nTypeError\n[3, 5]\n']),
    ("rails", "boule -Inone -e 'p require(\"action_view/template\"), require(\"action_dispatch/middleware/exception_wrapper\")'", 0, ["true\ntrue\n"]),
    ("bindex", "boule -Ilib app.rb", 0, ["[]\ntrue\nmain\n[]\n2\n[Location, nil, []]\nAdded\n3\nmain\n"]),
    ("bindex", "for d in none newer; do boule -I$d -e 'require \"skiptrace\"; p Exception.method_defined?(:bindings) && Exception.new.bindings'; done", 0, ["false\n:own\n"]),
    ("power", "boule -Ilib app.rb", 0, [
        "app.rb:12 assert { a.size + skipped == 3 && !a.empty? } assert size=2 +=3 ===true empty?=false !=true\n",
        "app.rb:13 assert { a[0] < 2 || a.last } assert []=1 <=true\n",
        "app.rb:14 assert { nil&.size; a.push(3).size; a } assert push=[1, 2, 3] size=3\n",
        "app.rb:8 assert { x.succ == 0 } assert succ=8 ===false\napp.rb:15 assert { inner(7) - 1 } assert inner=7 -=6\n",
        "app.rb:16 assert { a.map { |x| x * 2 }.sum } assert map=[2, 4, 6] sum=12\nno program first=1\napp.rb:20 assert { 1.no_method } rescue p $!.class assert\nNoMethodError\napp.rb:21 other { a.size } other\n",
        "app.rb:22 self.assert { a.last } assert\n\napp.rb:24 assert { a[0] += 1 } assert\napp.rb:25 assert { x = 0; while x < 3 do x = x.succ end; x.pred } assert pred=2\n",
        "app.rb:27 assert { Other.help(a.size).succ } assert size=3 help=3 succ=4\napp.rb:29 assert { a.fetch(9) } assert\npower/lib/power_assert/context.rb:29:in 'PowerAssert::Context#invoke_yield'\n",
        "2 + 2 == 5 assert +=4 ===false\n",
        "app.rb:36 assert { i + Fiber.yield } assert yield=10 +=11\napp.rb:36 assert { i + Fiber.yield } assert yield=10 +=12\ntrue\nnil\nNameError\n2\n",
    ]),
    ("power", "boule -Ilib expanded.rb", 0, ['"expanded.rb:5 assert { i.succ } assert succ=2"\n""\n']),
    ("power", "boule -Iold -e 'require \"power_assert\"'", 1, ["Boule does not know this version of power_assert (LoadError)"]),
    ("power", "boule -Iown -e 'require \"power_assert\"; puts OWN, defined?(PowerAssert).inspect'", 0, ["nil\nnil\n"]),
    # RubyGems requires monitor, so gems do without
    (".", "boule -e 'p Monitor.new.synchronize { 1 }, MonitorMixin' && boule --disable-gems -e 'p defined?(Monitor), defined?(MonitorMixin)'", 0, ["1\nMonitorMixin\nnil\nnil\n"]),
    # what the newest psych tests, and CRuby's own version gets wrong
    (".", "boule parser.rb", 0, ["Psych::Exception", '["a"]']),
    ("new", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("new", "boule -rbundler/setup ../decimal/app.rb", 0, ['"99.0.0"\n"99.0.0"', "!warning"]),
    # for the warning about C extensions in the build of a Ruby project
    ("new", "boule -rbundler/packing -e 'Bundler::Packing.gems(\"Gemfile\", []).first.each { p [it[2], it[5]] }'", 0, ['["bigdecimal-99.0.0", false]']),
    ("new", "boule -rbigdecimal -rbundler/setup ../decimal/app.rb", 0,
     ["nil", '"4.', "versions that come too late, after the libraries have been loaded: bigdecimal 99.0.0 (Boule uses its own 4."]),
    ("decimal", "boule -rbigdecimal -e 'gem \"bigdecimal\"; load \"app.rb\"'", 0, ["nil", '"4.', "!warning"]),
    ("decimal", "boule -rbigdecimal -e 'gem \"bigdecimal\", \"> 5\"'", 1, ["already activated bigdecimal-4."]),
    ("old", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("old", "boule -rbundler/setup ../decimal/app.rb", 0,
     ["nil", '"4.', "warning: Gemfile.lock has versions that Boule cannot use: bigdecimal 1.0.0 (Boule uses its own 4."]),
    ("old", "boule -W0 -rbundler/setup ../decimal/app.rb", 0, ['"4.', "!warning"]),
    ("old", "sed -i.old 's/bigdecimal (1.0.0)/logger (0.1.0)/; s/bigdecimal (< 2)/logger/' Gemfile.lock && echo 'gem \"logger\"' > Gemfile && boule -rbundler/setup -e 'require \"logger\"'", 0,
     ["warning: Gemfile.lock has versions that are not installed: logger 0.1.0 (Boule uses its own 1.", "Run `boule bundle install`."]),
    (".", "boule bundle nope", 15, ['Could not find command "nope".', "!backtrace"]),
    (".", "boule -e 'require \"native\"'", 1, ["native-0.1.0 is installed without its C extension; `boule gem pristine native` compiles it, or says why it cannot"]),
    (".", "boule gem contents hello", 0, ["gems/hello-1.2.0/lib/hello.rb"]),
    (".", "boule gem install --local nothing", 2, ["Could not find a valid gem 'nothing'"]),
    ("app", "boule app.rb", 1, ["Run `boule bundle install` first"]),
    ("app", "boule bundle config set --local path vendor/bundle", 0, []),
    ("app", "BOULE_CLANG=no-clang boule bundle install --local", 0, ["Bundle complete! 1 Gemfile dependency"]),
    ("app", "boule app.rb", 0, ['{"hello":"app"}', "/vendor/bundle/boule/4.0.0/gems/hello-1.2.0", "are not compiled for Boule: json 99.0.0 (Boule uses its own 2.", "`boule bundle pristine`"]),
    ("app", "boule bundle list", 0, ["* hello (1.2.0)", "* json (99.0.0)"]),
    ("app", "boule bundle exec hello you", 0, ['{"hello":"you"}', '"constant"']),
    ("app", "boule bundle exec boule -e 'require \"hello\"; puts Hello.to(2)'", 0, ['{"hello":2}']),
    ("app", "boule bundle exec boule gem list hello", 0, ["hello (1.2.0)"]),
    ("app", "boule bundle exec nothing", 127, ["command not found: nothing"]),
    # json with C files that are not compiled, from `path:` and `git:`
    ("json/path", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("json/path", "boule -rbundler/setup -e 'require \"json\"; p JSON::VERSION'", 0, ["Boule cannot use: json 99.0.0 (Boule uses its own 2.", '"2.']),
    ("json", "git init -q && git add json.gemspec lib ext && git -c user.name=a -c user.email=a@example.com -c commit.gpgsign=false commit -qm a", 0, []),
    ("json/git", "BOULE_CLANG=no-clang boule bundle install", 0, ["is installed without its C extension", "Bundle complete!"]),
    ("json/git", "boule -rbundler/setup -e 'require \"json\"; p JSON::VERSION'", 0, ["are not compiled for Boule: json 99.0.0 (Boule uses its own 2.", '"2.']),
    (".", "boule -e 'require \"json/ext/parser\"; p JSON::Ext::ParserConfig' && boule -e 'require \"json/ext/generator\"; p JSON::Ext::Generator'", 0,
     ["JSON::Ext::ParserConfig\nJSON::Ext::Generator\n"]),
    ("path", "boule bundle install --local", 0, ["Bundle complete! 2 Gemfile dependencies"]),
    ("path", "boule app.rb", 0, ['{"hello":"path"}\ntrue\n']),
    ("path", "boule -rbundler/setup -e 'gem \"bundler\"; p system(Gem.ruby, Gem.bin_path(\"bundler\", \"bundle\"), \"check\"), Gem.loaded_specs[\"bundler\"].version.to_s == Bundler::VERSION'", 0, ["dependencies are satisfied\ntrue\ntrue\n"]),
    # bundled gems have to be in the Gemfile, default gems do not
    ("path", "boule -rbundler/setup -e 'require \"optparse\"; begin; require \"logger\"; rescue LoadError => e; puts e.message; end'", 0,
        ["-e:1: warning: logger used to be loaded from the standard library", "You can add logger to your Gemfile", "cannot load such file -- logger"]),
    ("path", "boule -e 'require \"logger\"; p Logger::VERSION'", 0, ['"1.', "!warning"]),
    ("path", "boule -rbundler/setup -e 'require \"tsort\"; load \"logger.rb\"'", 1,
        ["-e:1: warning: tsort was loaded from the standard library, but will no longer be part of the default gems", "cannot load such file -- logger.rb"]),
    # as `bundle exec` does for the programs that it starts, such as the linker of C extensions
    ("path", "RUBYOPT=-rbundler/setup boule --disable-gems -e 'require \"hello\"; puts Hello.to(\"no gems\")'", 0, ['{"hello":"no gems"}']),
    # a program that `bundle exec` runs in the same process, and the part of mkmf that needs a library to be there
    ("path", "chmod +x probe.rb && boule bundle exec ./probe.rb", 0,
        ["probe.rb:2: warning: logger used to be loaded from the standard library", "cannot load such file -- logger", "\ntrue"]),
    (".", "boule inline.rb", 0, ['{"hello":"inline"}', "inline.rb:4: warning: logger used to be loaded", "cannot load such file -- logger"]),
    ("types", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("types", "boule -rbundler/setup app.rb", 0, ["TypeError TypeError"]),
    ("types", "boule --no-rbs-checks -rbundler/setup app.rb", 0, ["a b"]),
    ("types", "boule run --no-rbs-checks=wrong --no-rbs-checks=unused -rbundler/setup app.rb", 0, ["a TypeError"]),
    ("types", "boule --no-rbs-checks=wrong-part -rbundler/setup app.rb", 0, ["TypeError b"]),
    ("types", "boule --no-rbs-checks=wrong --no-rbs-checks=wrong-part -rbundler/setup app.rb", 0, ["a b"]),
    ("types", "boule --no-rbs-checks=wrong-part inline.rb", 0, ["TypeError b"]),
    ("types", "boule --no-rbs-checks= app.rb", 1, ["missing gem name"]),
    ("types", "RUBYOPT=--no-rbs-checks=wrong boule bundle exec boule app.rb", 0, ["a TypeError"]),
    ("types", "boule -rbundler/setup -e 'require \"part\"; Part.b'", 1,
        ["not String (TypeError)\nThis type is in the gem wrong-part. ", "Include=\"wrong-part\" />", "\n--no-rbs-checks=wrong-part\n"]),
    ("types", "boule build --no-rbs-checks=wrong app.rb -o app.dll && boule --no-rbs-checks=wrong -rbundler/setup app.dll", 0, ["a TypeError"]),
    ("wrong", "boule gem build wrong.gemspec && boule gem install --local wrong-1.0.gem", 0, ["1 gem installed"]),
    (".", "boule --no-rbs-checks=wrong -e 'require \"wrong\"; puts Wrong.a'", 0, ["a"]),
    (".", "boule gem uninstall --executables hello", 0, ["Successfully uninstalled hello-1.2.0"]),
    (".", "boule -e 'require \"hello\"'", 1, ["cannot load such file -- hello"]),
    (".", "boule gem cert --build me@example.com < /dev/null", 0, ["Certificate: ", "Private Key: "]),
    ("signed", "boule gem build signed.gemspec", 0, ["File: signed-1.0.0.gem"]),
    (".", "boule gem install --local -P HighSecurity signed/signed-1.0.0.gem", 1, ["root cert /CN=me/DC=example/DC=com is not trusted"]),
    (".", "boule gem cert --add gem-public_cert.pem", 0, ["Added '/CN=me/DC=example/DC=com'"]),
    (".", "boule gem install --local -P HighSecurity signed/signed-1.0.0.gem", 0, ["1 gem installed"]),
    (".", "boule gem install --local -P HighSecurity json/json-99.0.0.gem", 1, ["unsigned gems are not allowed by the High Security policy"]),
    (".", "BOULE_CLANG=bin/clang boule download.rb", 0,
     ["there is no C compiler for", " is damaged\nfalse\n", "cannot be downloaded: 404", "[nil, nil, nil]\nthe compiler\n1\n"]),
    (".", "sed -i.old s/22/99/ bin/clang; BOULE_CLANG=bin/clang boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["clang 99 is too new"]),
    (".", "mv bin/clang.old bin/clang", 0, []),
    *([] if MAC or MUSL else [
        (".", "printf '#!/bin/sh\\necho glibc 2.36\\n' > bin/getconf; chmod +x bin/getconf; "
         "PATH=$PWD/bin:$PATH BOULE_CLANG=bin/clang boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["Linux with glibc 2.38 or newer, and this is 2.36"]),
        (".", "BOULE_CLANG=bin/clang boule -rffi -rboule/c_compiler -e 'class << FFI::DynamicLibrary; alias old open; def open(x, y) = old(\"libm.so.6\", y); end; puts Boule::CCompiler.problem'", 0,
         ["it needs the libstdc++ of GCC 13.2 or newer, with GLIBCXX_3.4.32"]),
    ]),
    (".", "BOULE_C_COMPILER=$PWD boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["BOULE_C_COMPILER is no C compiler for Boule: /"]),
    (".", "BOULE_C_COMPILER='a b' boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["a makefile cannot have the path a b"]),
    (".", "mkdir 'c d'; cp bin/clang 'c d'; BOULE_CLANG='c d/clang' boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["a makefile cannot have the path c d/clang"]),
    (".", "BOULE_C_COMPILER= XDG_DATA_HOME=\"$PWD/c d\" boule gem install --local native/native-0.1.0.gem", 0,
     ["for good, and install the gem again", "1 gem installed", "!pristine"] if shutil.which("clang") and shutil.which("make") else ["is not installed"]),
    (".", "MAKE=no-make boule -rboule/c_compiler -e 'puts Boule::CCompiler.problem'", 0, ["no-make"]),
    # all at once, with the command that installs them
    (".", "mkdir apt && cp bin/clang apt/apt-get && boule -rboule/c_compiler -e 'ENV[\"PATH\"] = \"apt\"; puts Boule::CCompiler.problem, Boule::CCompiler.missing_programs(\"cc\")'", 0,
     ["clang and make are not installed (`xcode-select --install` installs them)\ncc is not installed (`xcode-select --install` installs it)\n"] if MAC else
     ["clang and make are not installed (`sudo apt-get install clang make` installs them)\ncc is not installed (`sudo apt-get install gcc libc6-dev` installs it)\n"]),
    # in Alpine Linux, clang can be a version that is too new, and others are next to it
    *([(".", "mkdir apk && cp bin/clang apk/apk && boule -rboule/c_compiler -e 'ENV[\"PATH\"] = \"apk\"; puts Boule::CCompiler.problem' && cp bin/clang apk/clang-22 && "
        "boule -rboule/c_compiler -e 'ENV[\"PATH\"] = \"apk\"; puts Boule::CCompiler.clang'", 0, ["(`apk add clang22 make` installs them)\n", "\nclang-22\n"])] if MUSL else []),
]
# These run at the same time as the others, in a directory of their own
C_STEPS = [
    ("counter", "boule gem build counter.gemspec", 0, ["File: counter-0.1.0.gem"]),
    (".", "boule gem install --local counter/counter-0.1.0.gem", 0, ["1 gem installed", "!WARNING:  counter"]),
    (".", "cat ../.local/share/gem/boule/4.0.0/extensions/*/*/counter-0.1.0/gem_make.out", 0,
     ["[true, false, true, false, true, true, false, true, false, true]\n", "\n[8, 8, true]\n", "\n[true, false]\ntrue\n\"undefined symbol: no_such\\n", "\ntrue\n", "\nfalse\ntrue\nfalse\n", "\"aarch64\"\n\"boule\"\n"]),
    (".", "boule -e 'require \"counter\"; p Counter.square(7), Counter.twice(\"banana\", \"a\"), (Counter.twice(\"a\", \"bc\") rescue $!)'", 0, ["49\n6\n#<ArgumentError: 2 characters>"]),
    (".", "boule -e 'require \"counter/counter.so\"; p $LOADED_FEATURES.last[/counter.counter.*/]'", 0, ["counter/counter.so"]),
    (".", "BOULE_CLANG=no-clang boule gem pristine counter && boule -e 'require \"counter\"'", 1, ["counter-0.1.0 is installed without its C extension"]),
    (".", "CC=no-cc CFLAGS=--no-such LIBS=-lnothing boule gem pristine counter && boule -e 'require \"counter\"; p Counter.twice(\"a\", \"a\")'", 0, ["\n2\n"]),
    ("compiled", "boule bundle config set --local path vendor/bundle && boule bundle install --local", 0, ["Bundle complete!", "!without its C extension"]),
    ("compiled", "boule app.rb && boule bundle exec boule app.rb", 0, ["4\n4\n"]),
    # Boule's own json is used until a newer one is compiled
    ("compiled_json", "boule gem build json.gemspec && boule gem install --local json-98.0.0.gem", 0, ["1 gem installed", "!WARNING:  json", "!Boule cannot"]),
    (".", "boule -e 'gem \"json\"; require \"json\"; p JSON::VERSION'", 0, ['"98 in C"']),
    (".", "boule -e 'require \"json\"; p JSON::VERSION, JSON.parse(\"[1]\")'", 0, ['"2.', "[1]"]),
    # the files of two versions do not fit together
    (".", "for x in version ext common; do boule -rjson/$x -e 'gem \"json\"; require \"json\"; p JSON::VERSION.to_i'; done", 0, ["2\n2\n2\n"]),
    ("compiled_json/app", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("compiled_json/app", "boule -rjson/version -rbundler/setup -e 'require \"json\"; p JSON::VERSION'", 0, ["come too late, after the libraries have been loaded: json 98.0.0", '"2.']),
    ("compiled_json/app", "boule -rbundler/setup -rjson -e 'p JSON::VERSION' && boule bundle exec boule -e 'require \"json\"; p JSON::VERSION'", 0, ['"98 in C"\n"98 in C"\n']),
    # C extensions are not packed
    ("compiled_json/app", "boule -rbundler/packing -e 'p(*Bundler::Packing.gems(\"Gemfile\", []))'", 0,
     ["[]\n", "Gemfile.lock has versions with C extensions, which are not packed: json 98.0.0 (Boule uses its own 2."]),
    (".", "BOULE_CLANG=no-clang boule gem pristine json --version 98.0.0 && boule -e 'gem \"json\"; require \"json\"; p JSON::VERSION'", 0,
     ["Until then, Boule goes on with its own json 2.", '"2.']),
    ("compiled_json/app", "boule -rbundler/setup -rjson -e 'p JSON::VERSION'", 0, ["are not compiled for Boule: json 98.0.0 (Boule uses its own 2.", '"2.']),
    # date and stringio the same way
    ("compiled_date", "boule gem build date.gemspec && boule gem install --local date-98.0.0.gem", 0, ["1 gem installed", "!WARNING:  date", "!Boule cannot"]),
    ("compiled_openssl", "boule gem build openssl.gemspec && boule gem install --local openssl-98.0.0.gem && boule -e 'gem \"openssl\"; require \"openssl\"; p OpenSSL::VERSION'",
     0, ["1 gem installed", '\n"98 in C"\n', "!WARNING:  openssl"]),
    # boule gem needs a real one
    ("compiled_openssl", "boule gem uninstall openssl -v 98.0.0 && boule -e 'require \"openssl\"; p OpenSSL::VERSION'", 0, ['\n"4.0.2"\n']),
    ("compiled_prism", "boule gem build prism.gemspec && BOULE_CLANG=no-clang boule gem install --local prism-98.0.0.gem && boule -e 'gem \"prism\"; require \"prism\"; p Prism::VERSION'",
     0, ["1 gem installed", '\n"98 in C"\n', "!WARNING:  prism"]),
    ("compiled_prism", "boule -e 'gem \"prism\"; require \"prism/node\"; require \"prism/visitor\"; p node; Class.new(Visitor) { alias visit_string visit_integer }.new.visit_string(\"s\")'", 0, ['"no Integer"\n"s"\n']),
    ("compiled_prism", "CC=no-cc boule gem pristine prism; boule -e 'gem \"prism\"; require \"prism\"; p Prism::VERSION'", 0, ["no-cc is not installed", "Until then, Boule goes on with its own prism 1.", '\n"1.']),
    ("compiled_prism", "boule gem uninstall prism -v 98.0.0 && boule -e 'require \"prism\"; p Prism::VERSION'", 0, ['\n"1.']),
    ("compiled_stringio", "boule gem build stringio.gemspec && boule gem install --local stringio-98.0.0.gem", 0, ["1 gem installed", "!WARNING:  stringio", "!Boule cannot"]),
    ("compiled_stringio/app", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("compiled_stringio/app", "ln -s app.rb link.rb && boule link.rb", 0, ['"98 in C"', "!warning"]),
    ("compiled_stringio/app", "boule app.rb", 0, ['"98.0.0"\ntrue\nfalse\n"98 in C"\nfalse\nFile\n"end\\n"\n', "!warning"]),
    (".", "boule -e 'require \"date\"; require \"stringio\"; p Date::VERSION, Date.new(2026, 12, 28).yday, StringIO::VERSION'", 0, ['"3.', "362", '"3.']),
    (".", "BOULE_CLANG=no-clang boule gem pristine date stringio && boule compiled_stringio/app/app.rb", 1, ["Until then, Boule goes on with its own stringio 3.", "IN_C"]),
    ("broken", "boule gem build broken.gemspec", 0, ["File: broken-0.1.0.gem"]),
    (".", "BOULE_C_EXTENSIONS=il boule gem install --local broken/broken-0.1.0.gem", 0, ["broken-0.1.0 is installed without its C extension", "gem_make.out", "1 gem installed"]),
    ("needy", "for x in xz pkg machine; do sed s/NAME/needy-$x/ needy.gemspec > $x.gemspec; WHAT=$x boule gem build $x.gemspec; done", 0, ["File: needy-xz-0.1.0.gem", "File: needy-machine-0.1.0.gem"]),
    ("needy", "WHAT=pkg boule gem install --local needy-pkg-0.1.0.gem", 0, ["because the program pkg-config is not installed", "Once that is solved, `boule gem pristine needy-pkg` compiles it"]),
    ("needy", "WHAT=xz boule gem install --local needy-xz-0.1.0.gem", 0, ["because the program xz is not installed", "`boule gem pristine needy-xz` compiles it"]),
    ("needy", "BOULE_C_EXTENSIONS=il WHAT=machine boule gem install --local needy-machine-0.1.0.gem", 0, ["because cannot find -lplain, compiled for Boule: ", "libplain.a is machine code of this system"]),
    ("needy", "boule linker.rb", 0, ["true\nfalse\n"]),
    (".", "cat ../.local/share/gem/boule/4.0.0/extensions/*/*/broken-0.1.0/gem_make.out", 0, ["rb_not_there"]),
    (".", "boule -e 'require \"broken\"; p BROKEN'", 0, [":ruby"]),
]
# Extensions that are machine code, also at the same time in a directory of their own
NATIVE_STEPS = [
    ("cpp", "boule gem build cpp.gemspec", 0, ["File: cpp-0.1.0.gem"]),
    ("cpp", "BOULE_C_EXTENSIONS=il boule gem install --local cpp-0.1.0.gem", 0, ["cpp-0.1.0 is installed without its C extension: its C files", "!machine code"]),
    ("cpp", "BOULE_C_EXTENSIONS=no boule gem pristine cpp", 0, ["BOULE_C_EXTENSIONS is no, and has to be il or native"]),
    ("cpp", "CC=no-cc boule gem pristine cpp", 0, ["cannot be compiled to machine code either: no-cc is not installed", "`boule gem pristine cpp` compiles it"]),
    ("cpp", "CXX=no-c++ boule gem pristine cpp", 0, ["there is no compiler for C++", "`boule gem pristine cpp` compiles it"]),
    (".", "cat ../.local/share/gem/boule/4.0.0/extensions/*/*/cpp-0.1.0/gem_make.out", 0, ["Compiled to IL:\n", "\nCompiled to machine code:\n"]),
    ("cpp", "boule gem pristine cpp", 0, ["cpp-0.1.0 cannot be compiled to IL, so it is compiled to machine code", "!WARNING"]),
    (".", "cat ../.local/share/gem/boule/4.0.0/extensions/*/*/cpp-0.1.0/gem_make.out", 0, ["[true, false, true, false, 8, nil]\n", "\ntrue\n"]),
    (".", "boule -e 'require \"cpp\"; p Cpp.half(\"four\"), (Cpp.half(\"odd\") rescue $!)'", 0, ["2\n#<ArgumentError: odd: odd>\n"]),
    ("rusty", "boule gem build rusty.gemspec && boule gem install --local rusty-0.1.0.gem", 0, ["rusty-0.1.0 cannot be compiled to IL, so it is compiled to machine code", "!WARNING"]),
    (".", "cat ../.local/share/gem/boule/4.0.0/extensions/*/*/rusty-0.1.0/gem_make.out", 0, ['["OF_THE_GEM", "RUBY", "RB_SYS_STABLE_API_COMPILED_FORCE"]\ntrue\n']),
    (".", "boule -e 'require \"rusty\"; p Rusty.up(\"é\")'", 0, ['"É"\n']),
    # the number of a file of Ruby means nothing to the C library of IL
    ("waiter", "boule gem build waiter.gemspec && BOULE_C_EXTENSIONS=il boule gem install --local waiter-0.1.0.gem", 0,
     ["waiter-0.1.0 is installed without its C extension", "rb_io_descriptor is for the file numbers of the system, which only machine code can use"]),
    ("waiter", "boule gem pristine waiter", 0, ["waiter-0.1.0 cannot be compiled to IL, so it is compiled to machine code", "!WARNING"]),
    (".", "boule -e 'require \"waiter\"; r, w = IO.pipe; p Waiter.readable(r); w << 1; w.flush; p Waiter.readable(r)'", 0, ["0\n1\n"]),
    ("stackprof", "boule gem build stackprof.gemspec && boule gem install --local stackprof-0.1.0.gem", 0, ["stackprof-0.1.0 cannot be compiled to IL, so it is compiled to machine code", "!WARNING"]),
    (".", "boule -e 'require \"stackprof\"; def work(i = 0) = (i += 1 until StackProf.seen || i > 1e9); StackProf.start; work; puts StackProf.seen'", 0, ["uses jobs\nObject#work\n"]),
    ("early", "boule gem build early.gemspec && boule gem install --local early-0.1.0.gem && boule -e 'require \"early\"; p Early::USES, Early.selected(\"\"), Early.selected(\"a\")'", 0,
     ["early-0.1.0 cannot be compiled to IL, so it is compiled to machine code", "!WARNING", "6\n0\n1\n"]),
    # a library that the gem can do without: machine code if the system has it
    ("chooser", "boule gem build chooser.gemspec && boule gem install --local chooser-0.1.0.gem && boule -e 'require \"chooser\"; p CHOSEN'", 0, ["1 gem installed", "!machine code", "!WARNING", "1\n"]),
    ("chooser", "cd system && cc -c -fPIC chosen.c && ar rcs libchosen.a chosen.o", 0, []),
    ("chooser", "LIBRARY_PATH=$PWD/system boule gem pristine chooser && boule -e 'require \"chooser\"; p CHOSEN'", 0, ["cannot be compiled to IL, so it is compiled to machine code", "!WARNING", "2\n"]),
    ("chooser", "BOULE_C_EXTENSIONS=il LIBRARY_PATH=$PWD/system boule gem pristine chooser && boule -e 'require \"chooser\"; p CHOSEN'", 0, ["!machine code", "!WARNING", "1\n"]),
    ("chooser", "CC='cc -DBROKEN' LIBRARY_PATH=$PWD/system boule gem pristine chooser && boule -e 'require \"chooser\"; p CHOSEN'", 0,
     ["compiled to IL without the library chosen, because machine code does not work", "!WARNING", "1\n"]),
    ("chooser", "chmod +x bin/pkg-config; CC=no-cc PATH=\"$PWD/bin:$PATH\" PKG_CONFIG_PATH=here boule gem pristine chooser && boule -e 'require \"chooser\"; p CHOSEN'", 0,
     ["compiled to IL without the library packed, because it cannot be compiled to machine code: no-cc is not installed", "!WARNING", "1\n"]),
    # a gem that could be IL, with the options of the user
    ("counter", "boule gem build counter.gemspec && BOULE_C_EXTENSIONS=native BOULE_CLANG=no-clang CC='cc -DNOTHING' boule gem install --local counter-0.1.0.gem", 0, ["1 gem installed", "!WARNING"]),
    (".", "boule -e 'require \"counter\"; p Counter.square(7), Counter.twice(\"banana\", \"a\"), (Counter.twice(\"a\", \"bc\") rescue $!)'", 0, ["49\n6\n#<ArgumentError: 2 characters>"]),
    (".", "head -c 4 ../.local/share/gem/boule/4.0.0/gems/counter-0.1.0/lib/counter/counter.so.dll; grep -a DNOTHING ../.local/share/gem/boule/4.0.0/extensions/*/*/counter-0.1.0/gem_make.out", 0, [MACHINE_CODE, "cc -DNOTHING"]),
    # sassc and mini_racer look for their files themselves
    (".", "boule -e 'gem \"counter\"; f = \"#{Gem.loaded_specs[\"counter\"].full_require_paths.last}/counter/counter.#{RbConfig::CONFIG[\"DLEXT\"]}\"; p File.file?(f), require(f), "
     "require(\"counter/counter.#{RbConfig::CONFIG[\"DLEXT\"]}\"), require(\"counter/counter.so\"), Counter.square(3)'", 0, ["true\ntrue\nfalse\nfalse\n9\n"]),
    (".", "boule -e 'p require(\"counter/counter.#{RbConfig::CONFIG[\"DLEXT\"]}\"), Counter.square(4)'", 0, ["true\n16\n"]), # without the gem being active
    # the gems that extconf.rb finds are Boule's, although RUBY_ENGINE is "ruby" there
    (".", "tail -n +4 ../.local/share/gem/boule/4.0.0/extensions/*/*/counter-0.1.0/gem_make.out", 0, ["\n\"boule\"\n"]),
    # the extension gets .NET's OpenSSL. On a Mac, .NET has none
    *([] if MAC else [
        ("oldssl", "boule gem build oldssl.gemspec && boule gem install --local oldssl-0.1.0.gem && "
         "boule -e 'require \"oldssl\"; require \"digest\"; p SSL, Digest::SHA256.hexdigest(\"a\")[0, 6], Random.new_seed.class'", 0, ['1\n"ca9781"\nInteger\n']),
        # musl does not look at versions of functions
        *([] if MUSL else [("newssl", "boule gem build newssl.gemspec && boule gem install --local newssl-0.1.0.gem && boule -e 'require \"newssl\"'", 1,
         ["(LoadError)", "it was compiled with OpenSSL 99.1.0 or newer, but .NET uses 3.", "Compile it with that one"])]),
    ]),
    # the object file that is linked into each has the whole path
    ("cpp", "GEM_HOME=\"$PWD/a space\" boule gem install --local cpp-0.1.0.gem && GEM_HOME=\"$PWD/a space\" boule -e 'require \"cpp\"; p Cpp.half(\"four\")'", 0, ["1 gem installed", "!WARNING", "2\n"]),
    # Three gems from one git repository, which Bundler compiles at once. Two of them have the same directory for what is made
    ("shared", "sed 's,ext/extconf,cpp/ext/extconf,; s/lib,exe,ext/cpp/' ../cpp/cpp.gemspec > cpp.gemspec && "
     "cp -r ../cpp/ext cpp/ && cp -r ../counter/ext ../counter/lib ../counter/counter.gemspec counter/ && "
     "git init -q && git add . && git -c user.name=a -c user.email=a@example.com -c commit.gpgsign=false commit -qm a", 0, []),
    ("shared/app", "boule bundle install --jobs 4", 0, ["Bundle complete!", "!WARNING", "!without its C extension"]),
    ("shared/app", "boule bundle exec boule -e 'require \"cpp\"; require \"counter\"; require \"second\"; p Cpp.half(\"four\"), Counter.square(7), Second'", 0, ["2\n49\nSecond\n"]),
    ("shared/app", "boule -e 'puts Dir.glob(Gem.user_dir + \"/bundler/gems/**/*.so.dll\", File::FNM_DOTMATCH).map { |x| File.basename(x) + \" \" + File.binread(x, 4).dump }.uniq.sort'", 0,
     ['counter.so.dll "MZ', f'cpp.so.dll "{DUMPED}"', 'second.so.dll "MZ']),
    # A function that Boule lacks is an error when it is called
    ("lacking", "boule gem build lacking.gemspec && boule gem install --local lacking-0.1.0.gem", 0,
     ["lacking-0.1.0 calls functions that Boule's C API does not have. That is a NotImplementedError: rb_hash_tbl\n", "1 gem installed", "!without its C extension"]),
    (".", "boule -e 'require \"lacking\"; p Lacking.size({1 => 2}); begin; Lacking.table({}); rescue NotImplementedError; puts $!.message; end; p Lacking.size({}), Lacking.own'", 0,
     ["1\nBoule's C API has no rb_hash_tbl\n0\n5\n"]),
    ("vernier", "boule -I lib -e 'require \"vernier/collector\"; Vernier::Collector::TimeCollector.new(:wall, {})'", 1, ["vernier cannot measure time in Boule", "(NotImplementedError)"]),
    # Extensions that are machine code can call functions of each other. In Windows they cannot, as in CRuby
    *([] if os.name == "nt" else [
        ("giver", "boule gem build giver.gemspec && boule gem install --local giver-0.1.0.gem", 0, ["1 gem installed", "!WARNING", "!machine code"]),
        ("taker", "boule gem build taker.gemspec && boule gem install --local taker-0.1.0.gem", 0, ["1 gem installed", "!WARNING"]),
        (".", "boule -e 'require \"giver\"; require \"taker\"'", 1, ["(LoadError)", "it needs the function giver_call of ", "giver.so.dll, which is IL", "BOULE_C_EXTENSIONS=native boule gem pristine"]),
        (".", "BOULE_C_EXTENSIONS=native boule gem pristine giver && boule -e 'require \"giver\"; require \"taker\"; p Taker.take(-> { 5 }); begin; Taker.take(-> { raise \"no\" }); rescue; p $!; end; p Taker.take(-> { 6 })'", 0,
         ["[5]\n#<RuntimeError: no>\n[6]\n"]),
    ]),
    ("needy", "sed s/NAME/needy/ needy.gemspec > x.gemspec && boule gem build x.gemspec && WHAT=xz boule gem install --local needy-0.1.0.gem", 0, ["because the program xz is not installed", "!machine code"]),
]


class Server(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass


def run(steps, root):
    """How many steps failed"""
    root = pathlib.Path(root).resolve()
    for name, text in FILES.items():
        (root / "work" / name).parent.mkdir(parents=True, exist_ok=True)
        (root / "work" / name).write_text(text)
    (root / "work/hello/exe/hello").chmod(0o755)
    (root / "work/app/vendor/cache").mkdir(parents=True)
    # `boule` in PATH, without the `run` that BOULE may have at its end
    command = [str(ROOT / c) if os.path.exists(ROOT / c) else c for c in BOULE if c != "run"]
    (root / "bin").mkdir()
    (root / "bin/boule").write_text(f'#!/bin/sh\nexec {shlex.join(command)} "$@"\n')
    (root / "bin/boule").chmod(0o755)
    env = {k: v for k, v in os.environ.items() if not k.startswith(("GEM", "BUNDLE", "RUBY", "XDG_"))}
    env |= {"HOME": str(root), "LC_ALL": "C.UTF-8", "PATH": f"{root}/bin:{root}/.local/share/gem/boule/4.0.0/bin:{env['PATH']}"}
    (root / "work/compiled/vendor/cache").mkdir(parents=True)
    (root / "work/bin").mkdir()
    (root / "work/bin/clang").write_text("#!/bin/sh\necho clang version 22.1.0\n")
    (root / "work/bin/clang").chmod(0o755)
    (root / "work/served/rilica").mkdir(parents=True)
    (root / "work/served/rilica/rilica.dll").write_text("the compiler\n")
    with tarfile.open(root / "work/served/archive", "w:gz") as tar:
        tar.add(root / "work/served/rilica", "rilica")
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Server, directory=root / "work/served"))
    threading.Thread(target=server.serve_forever, daemon=True).start()
    env |= {"SERVER": f"http://127.0.0.1:{server.server_port}", "no_proxy": "127.0.0.1"}
    failed = 0
    for directory, command, status, parts in steps:
        if command.endswith("boule bundle install --local") and directory == "app":
            for name in ("hello/hello-1.2.0.gem", "json/json-99.0.0.gem"):
                (root / "work/app/vendor/cache" / pathlib.Path(name).name).write_bytes((root / "work" / name).read_bytes())
        if command.startswith("boule bundle") and directory == "compiled":
            shutil.copy(root / "work/counter/counter-0.1.0.gem", root / "work/compiled/vendor/cache")
        more = {"BOULE_C_COMPILER_URL": env["SERVER"], "BOULE_C_COMPILER": ""} if "/clang " in command else {}
        done = subprocess.run(command, shell=True, cwd=root / "work" / directory, env=env | more, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, timeout=120, encoding="utf8", errors="backslashreplace")
        wrong = [p for p in parts if (p[1:] in done.stdout if p[0] == "!" else p not in done.stdout)]
        if done.returncode != status or wrong:
            failed += 1
            print(f"FAIL {directory}$ {command}\n  status {done.returncode}, expected {status}; wrong: {wrong}\n{done.stdout[:3000]}")
    return failed


groups = [STEPS] * (sys.argv[1:] != ["c"]) + [C_STEPS, NATIVE_STEPS] * bool(os.environ.get("BOULE_C_COMPILER"))
with tempfile.TemporaryDirectory() as a, tempfile.TemporaryDirectory() as b, tempfile.TemporaryDirectory() as c, concurrent.futures.ThreadPoolExecutor() as pool:
    failed = sum(pool.map(run, groups, (a, b, c)))
count = sum(map(len, groups))
print(f"{count - failed}/{count} commands")
sys.exit(failed > 0)
