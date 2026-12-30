# Uses gems_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/gems_test"
require "tempfile"
T = GemsTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.gsub(/0x\h+/, "0x")}"
end

# classes without a name
o = Class.new
singleton = "a".singleton_class
[String, o, Class.new(String), Module.new, singleton, o.new.singleton_class, Comparable].each do |c|
  t { T.class2name(c).gsub(/0x\h+/, "0x") }
end
[1, nil, o.new, Class.new(Array).new, o].each { |v| t { T.obj_classname(v).gsub(/0x\h+/, "0x") } }

# encodings
%w[UTF-7 UTF-16 UTF-32].each { |e| t(e) { T.is_unicode(e) } }
%w[UTF-8 US-ASCII BINARY ISO-8859-1 EUC-JP Windows-31J UTF-16LE UTF-32BE].each do |e|
  t(e) { T.is_unicode(e) }
  t(e) { (0..127).map { |c| T.ctypes(c, e) } }
end
[0xE9, 0xDF, 0x100, 0x3042, 0x660, 0x3000, 0x2028, 0x1F600, 0x10FFFF, 0x110000, 0xD800, 0x80].each do |c|
  %w[UTF-8 UTF-16BE UTF-32LE].each { |e| t([c, e]) { T.ctypes(c, e) } }
end
(128..255).each { |c| t(c) { [T.ctypes(c, "BINARY"), T.ctypes(c, "US-ASCII")] } }
[97, 32, 0x3042, 0x3000, 33].each { |c| t(c) { T.isalnum_isspace(c, "UTF-8") } }
["aBc1", "ÉÀß", "ΑΣ", "日本", "ﬁ", "İ", "a\xFFB"].each { |s| t(s) { T.fold(s) } }
t { T.fold("aÉ".encode("UTF-16LE")).map { |s, n| [s.encode("UTF-8"), n] } }
t { T.fold("aÉ".encode("ISO-8859-1")).map { |s, n| [s.encode("UTF-8"), n] } }
t { T.fold("aB\xC9".b) }

# names
%i[a A É é aB a= A= a? a! A? + [] []= == != ! -@ @a @@a $a $1 $~ @A 日本 _ _A ` nil].each { |s| t(s) { T.kinds(s) } }
["1a", "@", "$", "a b", "@1", "", "a-b="].each { |s| t(s) { T.kinds(s.to_sym) } }
c = Class.new
t { T.module_eval(c, "def x = 5; self") == c && c.new.x }
t { T.module_eval(c, "raise 'no'", "file.rb", 7) }
t { T.module_eval(c) { |x| [x == c, self == c] } }
t { T.module_eval(c) }

t { T.with_block([1, 2], proc { |x| x * 2 }, :map) }
t { T.with_block([1, 2], nil, :map).class }
t { T.passing_block([1, 2], :map) { |x| x * 3 } }
t { T.passing_block([1, 2], :map).class }
class Hidden
  def shown = 1
  private def hidden = 2
  protected def guarded = 3
end
%i[shown hidden guarded nothing].each { |name| t(name) { T.with_block(Hidden.new, nil, name) } }
%i[shown hidden guarded nothing].each { |name| t(name) { T.passing_block(Hidden.new, name) { 1 } } }

# numbers and procs
WINDOWS = RUBY_PLATFORM.include?("mingw")
(WINDOWS ? [0, 1] : [0, 1, 2**32 - 1, 2**32, -1, -2**31, -2**31 - 1, 2**70, 1.5]).each { |v| t(v) { T.fix2uint(v) } } # CRuby takes them all for Fixnums there
[0, 1, -1, 255, 256, -256, 2**31, 2**62, 2**64 - 1, 2**64, -2**64, 3**200, 1.5, nil].each { |v| [0, 1, 8, 31, 32, 64].each { |bits| t([v, bits]) { T.numwords(v, bits) } } }
[proc {}, proc { |a, b| }, lambda { |a, b = 1| }, lambda { |*| }, :to_s.to_proc, method(:puts).to_proc].each { |f| t { T.arity(f) } }
[1..5, 1...5, (1..), (..3), 1.step(10, 3), 10.step(1, -2), (1..10) % 3, (1...10).step(2), 1.0.step(2.0, 0.5), 1.step, "a".."c", 5, nil, [1]].each { |v| t(v) { T.sequence(v) } }
t { T.digits }

# IO and threads
Tempfile.create("bufwrite") do |f|
  t { [T.bufwrite(f, "ab"), T.bufwrite(f, ""), T.bufwrite(f, "\0é\xFF")] }
  f.print("end")
  f.flush
  t { File.binread(f.path) }
  f.close
  t { T.bufwrite(f, "ab") }
end
(WINDOWS ? {} : { external_encoding: "UTF-16LE", crlf_newline: true }).each do |name, v|
  Tempfile.create("bufwrite") do |f|
    f.close
    File.open(f.path, "w", name => v) { |x| t(name) { T.bufwrite(x, "é\n\xFF") } }
    t(name) { File.binread(f.path) }
  end
end
t do
  r, w = IO.pipe
  def w.write(*) = raise("not called")
  T.bufwrite(w, "own")
  w.close
  r.read
end
t { T.lock_thread }

# recursion
t { T::SHOWN }
t { T.recursive([1], nil); [Thread.current.keys, Fiber.current.instance_variables] }
a = [1, "two"]
t { T.recursive(a, nil) }
a << a << [a]
t { T.recursive(a, nil) }
t { T.recursive(a, "two".itself) }
t { T.recursive([1, 5], 5) }
t { T.recursive([1, 5], nil) } # the error above has ended it
t { T.recursive_other(a) }
t { T.recursive_block(a) { |x| T.recursive_block(x) { 1 } } }
t { T.recursive_block(a) { |x| T.recursive_block([]) { T.recursive_block(x) { 1 } } } }
t { T.recursive_block(a) { |x| Thread.new { T.recursive_block(x) { "another thread" } }.value } }
t { T.recursive_block(a) { |x| Fiber.new { T.recursive_block(x) { "another fiber" } }.resume } }
t { [1, 2].map { T.recursive_block(a) { break 5 } } }
t { T.recursive_block(a) { :after_break } }
b = [1, "two"]
b << b << [b]
t { [T.paired(a, b), T.paired(b, a), T.paired(a, [1, "two", a, 1]), T.paired([], []), T.paired([1], [2])] }

# constants, without those of Object
module Outer
  A = 1
  class Base
    B = 2
  end
  class Inner < Base
    C = 3
    private_constant :C
    def self.const_missing(name) = [:missing, name]
  end
  module Mixed
    include Comparable
    include Outer
  end
end
[Outer::Base, Outer::Inner, Outer::Mixed, Object, BasicObject].each { |k| %i[A B C String Outer Nope].each { |n| t { T.const_from(k, n) } } }

# finalizers
v = Object.new
block = proc { puts "finalizer" }
t { T.finalizer(v, block) == [0, block] }
t { T.finalizer(v, block).frozen? }
t { ObjectSpace.define_finalizer(v, block).frozen? }
t { T.finalizer(v, 1) }
t { T.finalizer(1, block) }
t { T.finalizer("a".freeze, block) }
t { T.no_finalizer(v).equal?(v) }
t { T.no_finalizer("a".freeze) }

# for Rust
stringy = Object.new
def stringy.to_str = "to_s"
[:to_s, "to_s", "never seen " + "before", stringy, 1, nil, "", "\xff"].each { |x| t { T.known(x) } }
t { m = T.define_id(Outer, :double); [m, Class.new { include m }.new.double(4), T.define_id(Outer, :other).equal?(m), m.instance_methods.sort] }
["1 + 1", "raise ArgumentError, 'no'", "throw :x", "x = 5; x", "1 +"].each { |x| t { T.eval_protect(x).then { |v, s, e| [v, s, e.class] } } }
both = proc { |*a, **k| [a, k] }
t { [T.call_kw(both, [1, { a: 2 }], true), T.call_kw(both, [1, { a: 2 }], false), T.call_kw(both, [], false)] }
t { T.call_kw(both, [1], true) }
t { T.fatal }
