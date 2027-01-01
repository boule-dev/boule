# Uses small_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
$stdout.sync = true
require "#{ARGV[0]}/small_test"
require "tmpdir"
T = SmallTest
WINDOWS = RUBY_PLATFORM.include?("mingw") # where CRuby leaves out names that the encoding of the pattern does not have

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

# file names
["", "/", "//", "a", "a/", "/a", "/a/", "a/b", "a//b//", "//a/b.c", ".", "..", "...", ".a", ".a.b", "a.b.c", "a.b/", "a.b/c", "a.", "a..", "a.b.", "..a.b", "/usr/lib/", "ä/ö.ü", "c:/a", "a\\b.c", "表/能.rb", "表/能.rb".encode("Shift_JIS")].each { |s| t(s) { T.names(s) } }
Dir.mktmpdir do |d|
  d = File.realpath(d)
  Dir.chdir(d) do
    %w[a.rb b.txt c d{e} あ.rb].each { |f| File.write(f, "x\n") }
    Dir.mkdir("sub")
    File.write("sub/f.rb", "")
    ["a", "b", "c", "nothing", "sub"].each { |f| t(f) { n, found = T.find_ext("#{d}/#{f}"); [n, found.delete_prefix(d)] } }
    ["*", "*.rb", "{a,b}*", "d{e}", "d\\{e\\}", "**/*.rb", "c", "none*", "sub/*"].each { |g| [[0, true], [0, false], [File::FNM_DOTMATCH, true]].each { |f, b| t([g, f, b]) { T.glob(g, f, b).then { |n, all| [n, all.grep_v(WINDOWS ? /[^ -~]/n : /^$/)] } } } }
    t(:stat) { s = T.file_stat("a.rb"); o = File.stat("a.rb"); [s.class, s == o, *(WINDOWS ? [] : %i[ino nlink uid]), *%i[size mode mtime ctime file? directory? readable?].map { |m| s.send(m) == o.send(m) }] }
    t(:stat) { T.file_stat("sub").directory? }
    t(:cwd) { T.cwd == Dir.pwd }
    File.open("a.rb") do |f|
      t { [T.set_timeout(f, 1.5), T.set_timeout(f, nil)] }
      t { [T.binmode(f), f.external_encoding, f.binmode?] }
    end
    File.write("loaded.rb", "LOADED = 1\n")
    t { [T.f_require("#{d}/loaded"), T.f_require("#{d}/loaded"), LOADED] }
    File.write("auto.rb", "module Auto; Late = 5; end\n")
    module Auto; end
    Auto.autoload(:Late, "#{d}/auto.rb")
    t { x = T.autoloads(Auto, :Late); [x[0] == "#{d}/auto.rb", *x[1..]] }
    t { T.autoloads(Auto, :Other) }
  end
end
%w[r w a r+ w+ a+ rb wb+ rt wx wx+ rx x z ab+t r:utf-8 r:bom|utf-8 w:bom|utf-8:euc-jp r++ rw].push("").each { |m| t(m) { T.modes(m) } }
[nil, {}, { encoding: "utf-8" }, { encoding: "utf-8:euc-jp" }, { external_encoding: "euc-jp" }, { external_encoding: "euc-jp", internal_encoding: "utf-8" }, { encoding: Encoding::EUC_JP },
 { internal_encoding: nil }, { external_encoding: nil }, { mode: "r" }, { external_encoding: "utf-8", internal_encoding: "utf-8" }].each { |o| t(o) { T.encoding_option(o) } }

# processes
t { pid = spawn("exit 3"); s = T.wait_for(pid, 0); [s.class, s.pid == pid, s.exitstatus, $?.inspect] }
t { s = T.wait_for(-1, 0); [s.class, s.pid, s.exitstatus] }
t { s = T.last_status(256 * 4, 77); [s.pid, s.exitstatus, $?.pid] }
["", " \t\n"].each { |c| t(c) { T.proc_exec(c) } } # anything else replaces this program by a shell
t { T.f_exec("/nothing/here") }
t { T.leave(4) }
t { begin; T.leave(4); rescue SystemExit => e; [e.status, e.message]; end }
t { T.interrupt }
[0, 1, 2, 9, 11, 15, 63, 200, -1].each { |n| t(n) { T.signal_name(n) } }
t { [T.set_env("SMALL_TEST", "é"), ENV["SMALL_TEST"], T.set_env("SMALL_TEST", nil), ENV["SMALL_TEST"]] }
t { T.set_env("A=B", "x") }
["", "a", "a b", " a,b ,, c\t\nd,"].each { |s| t(s) { T.words(s) } }

# locks
t { T.locks }
t do
  all = 3.times.map { Thread.new { T.wait_native } }
  sleep 0.02
  2.times { T.wake_native(false) }
  a = all.map(&:alive?)
  T.wake_native(true)
  [a, all.map(&:value).max]
end

# classes, constants and variables
class Outer
  extend T
  include T
  def call = frame
end
t { T.frame }
t { a = Outer.new.call; [*a[0, 3], a[3].class] }
t { o = Object.new; def o.x = 1; T.freeze_singleton(o); [o.frozen?, o.singleton_class.frozen?] }
t { o = Object.new; T.freeze_singleton(o); [o.frozen?, o.singleton_class.frozen?] }
t { T.freeze_singleton(Class.new).singleton_class.frozen? }
t { a = Class.new { def x = 5 }; b = Class.allocate; [T.init_copy(b, a), b.new.x, b.superclass] }
t { T.init_copy(String, Array) }
t { T.set_path(Class.new, Outer, "Inner") }
t { T.set_path(Module.new, Object, :Top) }
t { T.set_path(Class.new, Class.new, "Inner")[0].sub(/0x\h+/, "") }
t { defined?(Outer::Inner) }
class Parent; @@a = 1; A = 1; B = 2; private_constant :B; end
module Mixed; @@m = 3; M = 1; end
class Child < Parent; include Mixed; @@c = 2; C = 1; end
%i[@@a @@m @@c @@none].each { |n| t(n) { T.cvar(Child, n) } }
t { T.cvar(Child.singleton_class, :@@c) }
t { [T.constants(Child, false), T.constants(Child, true), T.constants(Parent, false), T.constants(Object, false).include?(:String), T.constants(Class.new, true)] }
t { T.trace_var(:$small) { |v| puts "now #{v}" }; $small = 5; T.untrace_var(:$small).size }
t { T.trace_var(:$small, "puts 'text'"); $small = 6; T.untrace_var(:$small, "puts 'text'") }
t { T.trace_var }
t { c, m, b, s = T.bare_struct(nil); [c, m, b, s.respond_to?(:a), s[:a], s, c.respond_to?(:new)] }
t { c, m, b, s = T.bare_struct(Outer); [c, m, b, s.respond_to?(:a), s.to_a] }
class Own; def to_s = "own"; def initialize = nil; end
t { [T.basic(Own, :to_s), T.basic(Own, :inspect), T.basic(Object, :to_s), T.basic(Array, :each), T.basic(Own, :initialize), T.basic(Object, :initialize), T.basic(Own, :nothing)] }
t { T.refinement }
t do
  seen = Queue.new
  a, b = "a".dup, "b".dup
  ObjectSpace.define_finalizer(a, proc { seen << 1 })
  T.copy_finalizer(b, a)
  [ObjectSpace.undefine_finalizer(b).equal?(b), T.copy_finalizer(b, "c")]
end

# calls
class Target; def m(*a, **k, &b) = [a, k, b&.call]; def each(n = 0, k: 1) = yield(n, k); end
t { T.pass_block(Target.new, :m, 1, a: 2) { 3 } }
t { T.pass_block(Target.new, :m, 1, { a: 2 }) }
t { e = T.enumerator(Target.new, :each, 5, k: 6); [e.size[1], e.to_a, e.class] }
t { e = T.enumerator([1, 2], :each); [e.size, e.next, e.with_index.to_a] }
t { T.eval_cmd("[self, 1 + 1]", [], false) }
t { T.eval_cmd(->(a, k: 0) { [a, k] }, [1, { k: 2 }], true) }
t { T.eval_cmd(->(a, k: 0) { [a, k] }, [{ k: 2 }], false) }
t { T.eval_cmd(5, [], false) }
t { T.eval_wrap("[self.to_s, 1 + 2]") }
t { T.eval_wrap("def in_wrap = 5; IN_WRAP = 1; class InWrap; end; [in_wrap, IN_WRAP, InWrap.name.sub(/0x\\h+/, '')]") }
t { [respond_to?(:in_wrap, true), defined?(IN_WRAP), defined?(InWrap)] }
t { T.eval_wrap("raise 'oh'") }
t { T.eval_wrap("1 +").then { |v, f, e| [v, f, e.class] } }
t { T.rescue2(1) { |x| x + 1 } }
t { T.rescue2(1) { |x| raise ArgumentError, "a" } }
t { T.rescue2(1) { |x| [].fetch(3) } }
t { T.rescue2(1) { |x| raise "other" } }
t { ["Init_small_test", "nothing"].map { |n| T.symbol("#{ARGV[0]}/small_test", n) } }
t { T.symbol("nothing", "Init_small_test") }
a = [1, [2]]
t { T.recursive_outer(a) }
a[1] << a
t { T.recursive_outer(a) }
b = [3]
b << b
t { T.recursive_outer([1, b]) }
t { T.recursive_outer([]) }
c = [1, [2]]
c[1] << c
t { [T.recursive_paired(a, c), T.recursive_paired([1, [2]], [1, [3]]), T.recursive_paired(a, [1, [2, 3]])] }

# numbers, symbols and strings
t { [T.shift(2**70, 3), T.shift(-2**70, 69), T.shift(2**70, -2)] }
t { [T.polar(2, 0), T.polar(1.0, Math::PI / 2).imaginary, T.polar(2, 1)] }
class Num < Numeric; def to_f = 2.5; end
class Bad < Numeric; def to_f = 2; end
[1, 1.5, 2r, 2**70, "1", nil, Num.new, Bad.new].each { |v| t { T.check_float(v) } }
[1, 1.5, 2r, 2**70, "1", nil, Object.new, Struct.new(:to_int).new(7), Struct.new(:to_int).new("7")].each { |v| t { T.check_int(v) } }
[1, 1.9, -5, 2**62 - 1, 2**62, -2**62, -2**62 - 1, nil, "1"].each { |v| t { T.num2fix(v) } } unless RUBY_PLATFORM.include?("mingw")
t { [T.pack, T.pack(1), T.pack(1, 2)] }
[:a, :A, :@a, :@@a, :$a, :a=, :a?, :+, :[], :"a b", :"", :"a-b", :"9", :"!", :"あ", :"&&"].each { |s| t(s) { T.junk(s) } }
[:a, :A, :@a, :a=, :[], :[]=, :+, :a?, :"@a=", :"$a=", :"a?=", :a!, :"a b", :"あ"].each { |s| t(s) { T.attrset(s) } }
t { T.all_symbols }
u = ->(s) { s.encode("UTF-16LE") }
[["", "abc"], ["b", "abcb"], ["bc", "abbc"], ["abcd", "abc"], ["x", "abc"], ["語", "日本語"], [u["b"], u["ab"]], ["\0a".b.force_encoding("UTF-16LE"), "a\0\0a".dup.force_encoding("UTF-16LE")], [u["\u6100"], u["a\u6100"]],
 ["c", "a" * 300 + "c"], ["ca", "c" * 300 + "a"]].each { |x, y| t([x, y].map(&:b)) { T.memsearch(x, y) } }
["", "abc", "aé", "é", "a\xff", "a\xc3", "a\xffb".b, "ab".b, u["a"], "a".dup.force_encoding("UTF-16LE"), "\xa4\xa2a".dup.force_encoding("EUC-JP"), "\xa4".dup.force_encoding("EUC-JP")].each do |s|
  4.times { |r| t([s.b, s.encoding, r]) { T.coderange(s, r) } }
end
"nesuixmoa".each_byte { |c| t(c.chr) { T.kcode(c) } }
["", :a, :"a b", //, $stdout, Encoding::UTF_8, 1, nil, [], 1.5, Object].each { |v| t { T.capable(v) } }
t { T.add_encodings }
t { [Encoding.find("BOULE-DUMMY").dummy?, Encoding.find("BOULE-ALIAS"), Encoding.aliases["BOULE-ALIAS"], Encoding.name_list.include?("BOULE-ALIAS"), "a".dup.force_encoding("BOULE-DUMMY").encoding] }
t { T.add_again }

# small things
t { T.functions(+"a") }
t { T.functions("a".freeze) }
t { [T.modify([1]), T.modify([1].freeze)] }
[1, "a", nil, [:b]].each { |v| T.print(v) }
t { T.overflow }
t { [T.is_debug, ($DEBUG = true; x = T.is_debug; $DEBUG = false; x), T.is_debug] }
$stderr = $stdout
def Warning.warn(m, category: nil) = print("#{category.inspect} #{m}")
6.times { |n| t { T.compile_warn(n) } }
$VERBOSE = nil
T.compile_warn(0)
t { T.st_safe }
[0, 1, 4, 6, 16].each { |n| t(n) { T.random_bytes(n) } }

class OldRange; attr_accessor :both; end
class NewRange; attr_accessor :a, :b; def initialize(a, b) = (@a, @b = a, b); end
t { T.marshal_as(NewRange, OldRange) }
t do
  x = NewRange.new(1, "x")
  s = Marshal.dump([x, x, [x]])
  y = Marshal.load(s)
  [s, y[0].class, y[0].a, y[0].b, y[0].equal?(y[1]), y[0].equal?(y[2][0])]
end
t { x = NewRange.new(1, nil); x.b = x; y = Marshal.load(Marshal.dump(x)); [y.class, y.a, y.b.class, y.b.equal?(y)] }

# last, since there is no room for other encodings after it
t { 300.times { |i| T.add_dummy("BOULE-#{i}") } }

# the ends that the name of an extension can have: on macOS .bundle, too
%w[.so .o .bundle .dll .dylib .rb].each do |ending|
  puts "#{ending} #{require "#{ARGV[0]}/small_test#{ending}"}"
rescue LoadError
  puts "#{ending} LoadError"
end

# and if there is none, a Ruby file whose name goes on
require "tmpdir"
Dir.mktmpdir do |dir|
  %w[a.so b.o c.bundle d.dll].each do |name|
    File.write("#{dir}/#{name}.rb", "puts '#{name}.rb'")
    puts "#{name} #{require "#{dir}/#{name}"}"
  rescue LoadError
    puts "#{name} LoadError"
  end
end
