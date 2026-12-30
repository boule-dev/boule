# Uses methods_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
DIRECTORY = ARGV.shift # gets would read it
require "#{DIRECTORY}/methods_test"
T = MethodsTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.gsub(/0x\h+/, "0x")}"
end

# numbers
big = 3**50
t { %i[plus minus mul div idiv modulo divmod pow and or xor lshift eq eql].map { |f| T.send("rb_big_#{f}", big, 7) } }
t { T.rb_big_div(big, 0) }
a, b = Complex(3, 4), Complex(1, -2)
t { %i[real imag abs arg uminus conjugate].map { |f| T.send("rb_complex_#{f}", a) } }
t { %i[plus minus mul div pow].map { |f| T.send("rb_complex_#{f}", a, b) } }
t { [T.polar(2, 0), T.polar(1, Math::PI / 2), T.rb_flt_rationalize(0.3), T.rb_flt_rationalize_with_prec(3.14159, 0.01)] }
t { [T.cmp(1, 2), T.cmp(2, 2), T.cmp(3, 2), T.cmp(Float::NAN, 1)] }
t { T.zero(big) }
[5, -5, 40_000, 70_000, 2**64, 1.9, "1", nil].each { |v| t(v) { T.shorts(v) }; t(v) { T.longs(v) } }
["1", 2, nil, "x", 1r].each { |v| t(v) { T.rb_to_float(v) } }
[0x11, 0x12, 0x21, 0x22, 0x91, 0xa2].each { |f| t(f) { T.unpack("\xFE\x01\x02\x03\x04\x05\x06\x80".b, 4, f) } }
t { [T.pair(1, 2, true), T.pair(1, 2, false), T.pair(2**32 - 1, 2**32 - 1, true)] }
t { [T.random(Random.new(5)), T.random(Random.new(5))] }

# texts
["a", "a?", "A", "@a", "@@a", "$a", "a b", "[]=", "", "1a", "é", "a=", "!"].each { |s| t(s) { T.symname(s) } }
["a", "é", "", "\xff", "a".encode("UTF-16LE"), "é".encode("UTF-16LE")].each { |s| t { [T.ascget(s), s.empty? || T.mbclen(s)] } }
["a", "Z", "1", "é"].each { |s| t(s) { T.cases(s) } }
["a\xffb", "ab", "\xE3\x81", "é"].each { |s| t { [T.scrub(s, nil), T.scrub(s, "?")] } }
[0, 2, 3, 5, 9].each { |n| t(n) { T.ellipsize("héllo wörld", n) } }
t { T.ellipsize("a", -1) }
t { [T.comparable("a", "a"), T.comparable("é", "é".b), T.comparable("a", "a".b), T.comparable("é", "è")] }
t { [T.rb_str_dump("é\n"), T.rb_str_succ("az"), T.rb_reg_quote("a.b*"), T.rb_str_replace(+"a", "b")] }

# regular expressions
def search(*args) = [T.search(*args), $~&.begin(0), $~&.[](0)]
s = "aéb aéc"
t { [search(/é/, s, 0, false), search(/é/, s, 2, false), search(/é/, s, 9, true), search(/é/, s, 4, true), search(/x/, s, 0, false), search(//, s, 9, false)] }
t { search(/é/, s, 10, false) }
t { search(/é/, s, -1, false) }
t { "abc" =~ /b(x)?(?<n>c)/; [T.rb_reg_match_last($~), T.rb_reg_match_pre($~), T.rb_reg_match_post($~)] }
m = "abc".match(/b(?<x>x)?(?<n>c)/)
t { [T.defined(0, m), T.defined(1, m), T.defined(2, m), T.defined(-1, m), T.defined(9, m), T.defined(0, nil)] }
["n", :x, 1].each { |n| t(n) { T.backref_number(m, n) } }
t { T.backref_number(m, "no") }
t { T.regexp("a.b", 1) }
t { T.regexp("(", 0) }
t { $_ = "xay"; T.match2(/a/) }

# lists and tables
t { [T.rb_ary_assoc([[1, 2], [3, 4]], 3), T.rb_ary_rassoc([[1, 2], [3, 4]], 4), T.rb_ary_cmp([1, 2], [1, 3]), T.rb_ary_shared_with_p([1], [1])] }
t { [T.update_by({ a: 1, b: 2 }, { b: 3, c: 4 }, true), T.update_by({ a: 1 }, { a: 3 }, false)] }
t { T.update_by({}.freeze, { a: 1 }, false) }
t { T.values_at("v", 5, 1, -1, 1..3, 4..9, 7) }
t { T.clear }

# classes
class Base; def one(a, b = 1) = nil; def self.of_class = nil; X = 1; @@v = 5; end
class Sub < Base; Y = 2; include Comparable; end
t { [T.rb_mod_included_modules(Sub).first, T.rb_mod_include_p(Sub, Comparable), T.rb_mod_constants(Sub).sort, T.rb_mod_constants(Sub, false), T.rb_mod_class_variables(Sub)] }
t { [T.rb_class_subclasses(Base), T.rb_class_attached_object(Base.singleton_class), T.rb_obj_singleton_methods(Sub), T.rb_obj_singleton_methods(Sub, false)] }
t { T.rb_class_attached_object(Base) }
t { T.rb_mod_remove_cvar(Base, :@@v) }
t { T.rb_mod_remove_cvar(Base, :@@v) }
t { T.method_arity(Base, :one) }
t { T.method_arity(Base, :none) }
t { T.remove_method(Base, :one); Base.method_defined?(:one) }
t { T.remove_method(Base, :one) }
[Base, Class, Base.singleton_class, Comparable, 1].each { |c| t { T.inheritable(c) } }
t { o = Object.new; o.instance_variable_set(:@a, 1); [T.rb_obj_remove_instance_variable(o, :@a), o.instance_variables] }
t { T.rb_obj_instance_exec([1, 2], 3) { |x| size + x } }
t { T.rb_mod_module_exec(Base, 3) { |x| [self, x] } }
class WithKeywords; attr_reader :a; def initialize(*a, **k) = @a = [a, k]; end
t { [T.rb_class_new_instance_pass_kw(WithKeywords, 1, k: 2).a, T.rb_class_new_instance_pass_kw(WithKeywords, 1, { k: 2 }).a] }

# errors
[[1], "a", Object.new.freeze, :a].each { |v| t { T.frozen(v) }; t { T.frozen_object(v) } }
t { begin T.frozen([7]); rescue => e; e.receiver; end }
t { begin T.load_error("a/b"); rescue LoadError => e; [e.message, e.path]; end }
module Tag; end
t { begin T.sys_fail(Tag, "text"); rescue => e; [e.class, e.message, Tag === e]; end }
[0, 1].each { |how| t(how) { begin T.would_block(how); rescue IO::WaitReadable, IO::WaitWritable => e; [e.class, e.message]; end } }
$stderr = $stdout
[false, true, nil].each { |v| $VERBOSE = v; T.warnings }
$VERBOSE = false
def in_method = T.backtrace
in_method
$stderr = STDERR
t { begin T.exit(3); rescue SystemExit => e; [e.status, e.message]; end }
t { begin $stderr = $stdout; T.abort("ended"); rescue SystemExit => e; [e.status, e.message]; ensure $stderr = STDERR; end }

# keywords
class Asked; def pub(*a, **k, &b) = [a, k, b&.call]; private def priv(*) = 1; end
o = Asked.new
t { [T.public_kw(o, :pub, 1, k: 2), T.public_kw(o, :pub, 1, { k: 2 })] }
t { T.public_kw(o, :priv, 1) }
t { [T.check_kw(o, :pub, k: 1), T.check_kw(o, :none, k: 1), T.check_kw(o, :priv, 1)] }
t { [T.method_kw(o.method(:pub), 1, k: 2), T.method_kw(o.method(:pub), { k: 2 }), T.method_block(o.method(:pub), k: 2) { :block }] }
t { T.splat_kw([1, { k: 2 }], true) { |*a, **k| [a, k] } }
t { T.splat_kw([1, { k: 2 }], false) { |*a, **k| [a, k] } }
t { list = []; T.yield_block([1, 2]) { |*a| list << a }; list }
t { T.iterate([1, 2, 4]) }

# Fibers that C makes, and that wait in C
f = T.fiber(:data, false) { |x| x + 1 }
t { [f.resume(1), T.fiber_resume(f, 2), f.resume(3), f.resume(4), f.alive?] }
t { f.resume }
t { f = T.fiber(7, true); [f.resume, f.resume(:end), f.alive?] }
t { fibers = 20.times.map { |i| T.fiber(i, false) { i } }; fibers.each(&:resume); 3.times { |i| fibers.each { _1.resume(i) } }; fibers.map { _1.resume(:x) }.last }
t { Fiber[:a] = 1; T.fiber_storage({ a: 2 }).storage }
t { T.fiber_storage({ a: 2 }).resume }
t { [T.rb_obj_is_fiber(f), T.rb_obj_is_fiber(1), T.rb_obj_is_method(1.method(:+)), T.rb_obj_is_method(1)] }
f = Fiber.new { |*a, **k| Fiber.yield([a, k]) }
t { T.fiber_resume(f, 1, k: 2) }
f = Fiber.new { |*a, **k| [a, k] }
t { T.fiber_transfer(f, 1, k: 2) }

# global variables
t { [$methods_own, T.own] }
$methods_own = "set by Ruby"
t { [$methods_other, T.own] }
$methods_other = "by the other name"
t { [$methods_own, T.own, $methods_fixed] }
t { eval "$methods_fixed = 1" }
t { [global_variables.include?(:$methods_own), defined?($methods_other)] }
require "stringio"
class Out; def write(*a) = a.sum { _1.to_s.size }; end
t { T.streams == [$stdin, $stdout, $stderr] }
begin
  r, w = IO.pipe
  w << "a\nb\n"
  w.close
  $stdin, $stdout, $stderr = r, Out.new, StringIO.new
  is = T.streams
  same = is.map(&:object_id) == [$stdin, $stdout, $stderr].map(&:object_id)
  lines = [T.gets, T.gets, T.gets]
ensure
  $stdin, $stdout, $stderr = STDIN, STDOUT, STDERR
end
t { [same, is.map(&:class), lines, T.streams == [STDIN, STDOUT, STDERR]] }

# files
require "tmpdir"
Dir.mktmpdir do |d|
  d = File.realpath(d)
  file = File.join(d, "loaded.rb")
  File.write(file, "$loaded = [$loaded, self.to_s, self.class]\nA_CONSTANT = 1 unless defined? A_CONSTANT\n")
  t { [T.load(file, false), $loaded, T.load(file, true), $loaded, A_CONSTANT] }
  File.write(File.join(d, "bad.rb"), "raise 'bad'")
  t { T.load(File.join(d, "bad.rb"), true) }
  t { T.load(File.join(d, "bad.rb"), false) }
  t { [T.rb_require_string(file), T.rb_require_string(file), T.provided("loaded"), T.provided("tmpdir"), T.provided("no")] }
  t { [T.rb_find_file(file) == file, T.rb_find_file("no/such/file")] }
  t { [T.rb_file_directory_p(nil, d), T.rb_file_directory_p(nil, file), T.rb_file_dirname("/a/b"), T.paths("b", "/a"), T.paths("~x", "/a")] }
  t { [T.rb_file_expand_path("../b", "/a/c"), T.rb_file_absolute_path("~", "/a")] }
  Dir.chdir(d) { t { T.getwd == Dir.pwd } }
  File.open(file) do |io|
    t { [T.rb_file_size(io) == File.size(file), T.rb_io_eof(io), T.rb_io_getbyte(io), T.rb_io_ungetbyte(io, 36), T.rb_io_ungetc(io, "é"), T.rb_io_gets(io)] }
    io.read
    t { [T.rb_io_eof(io), T.rb_io_getbyte(io), T.rb_io_gets(io)] }
  end
end
t { [T.spawn("exit 3"), T.spawn("sh", "-c", "exit 4"), T.spawn("no-such-program-at-all")] }

# collections, threads
GC.start
t { T.gc }
t { T.gc_info(:nothing) }
t { T.gc_info(1) }
t { [T.gc_info({}).key?(:state), T.gc_info({}).key?(:major_by)] }
t { T.threads == [Thread.main, 0] }
t { th = Thread.new { Thread.stop; :over }; Thread.pass until th.stop?; T.rb_thread_run(th); th.value }
t { th = Thread.new { sleep }; Thread.pass until th.stop?; T.rb_thread_kill(th); th.join(5).equal?(th) }
t { th = Thread.new { }; th.join; T.rb_thread_wakeup_alive(th) }
t { T.rb_proc_times(nil).class }

# allocators
class Plain; end
t { [Plain, String, Array, Hash].map { |c| T.allocator(c).class } }
t { [Integer, Symbol, NilClass].map { |c| T.allocator(c) } }
T.set_allocator(Plain)
class Below < Plain; end
t { [T.allocator(Plain), T.allocator(Below), T.held(Below.new), T.held(Plain.allocate)] }
T.undef_allocator(Below)
t { T.allocator(Below) }
t { Below.new }
t { T.held(Plain.new) }
class NoAllocator; end
$stderr = $stdout
v = T.wrap(NoAllocator)
T.wrap(NoAllocator)
$stderr = STDERR
t { T.held(v) }
t { NoAllocator.new }
t { v.dup }
t { T.wrap(Plain); Plain.new.class }
t { [T.known(""), T.known("no such name at all"), T.known("dup")] }
