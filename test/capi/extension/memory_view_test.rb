# Memory views. ARGV[0] is the directory of the extension
$:.unshift ARGV[0]
require "memory_view_test"
T = MemoryViewTest
def t(name)
  puts "#{name.inspect} #{yield.inspect}"
rescue => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end

class Matrix; def initialize(**all) = all.each { |k, v| instance_variable_set("@#{k}", v) }; def inspect = "matrix"; end
class Small < Matrix; end
t(:before) { [T.available(Matrix.new), T.read_all(Matrix.new, 0)] }
$VERBOSE = nil
t(:register) { [T.registered(Matrix), T.registered(Matrix), T.registered(Small)] }
t(:no_class) { T.registered(Kernel) }
one = Small.new
def one.other = 1
t(:available) { [Matrix.new, Small.new, one, Matrix.new(hidden: true), Object.new, nil, 1, 1.5, :a, "a", BasicObject].map { |o| T.available(o) } }
t(:read) { [T.read_all(Matrix.new, 0), T.read_all(one, 1), T.read_all(Matrix.new(readonly: true), 1), T.read_all(Matrix.new(hidden: true), 0)] }
t(:kept) { T.read_all(Matrix.new(kept: true), 0) }
[nil, "", "c", "C3", "|iqc", "iqc", "|cs", "|cs!l!q", "s<S>i!<l_L!>q!Q>", "nNvVfegdEGjJ", "x2c x3 d", "|x3d x", "  c  ", "cz", "c<", "c!", "s<>", "s<<", "a", "|", "c0", "| c d", "f2|", "j!<"].each { |f| t([:parse, f]) { T.parse(f) } }
bytes = (1..64).map { |i| (i * 37 + 128) & 255 }.pack("C*")
small = "\x25" + bytes.byteslice(1..) # whether char has a sign depends on the machine
"c C s S s> S> n v i I i> l L l! L!> N V q Q q> Q!> j J".split.each { |f| t([:extract, f]) { T.extract(f == "c" ? small : bytes, f) } }
t(:floats) { ["f", "e", "g", "d", "E", "G"].map { |f| T.extract([1.5].pack(f), f) } }
t(:extract) { [T.extract(small, "cx2s<2"), T.extract(small, "|cis>"), T.extract(bytes, ""), T.extract(bytes, "x4")] }
t(:wrong) { T.extract(bytes, "c z") }
t(:places) { T.places }
