# Uses openssl_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/openssl_test"
T = OpensslTest

def t(what = nil)
  r = yield
  puts "#{what} #{r.inspect} #{r.encoding if String === r}"
rescue Exception => e
  puts "#{what} #{e.class}: #{e.message}"
end

# the flags: most significant word first 1, least 2; most significant byte first 0x10, least 0x20, native 0x40; two's complement 0x80
numbers = [0, 1, -1, 255, 256, -256, -257, 65535, 65536, -65536, 2**63, 2**64, -(2**64), 0x0102030405060708090a, -0x0102030405060708090a, 2**200 + 5]
[[1, 2], [0x10, 0x20, 0x40], [0, 0x80]].inject(&:product).map(&:flatten).each do |word, byte, sign|
  [[1, 1, 0], [2, 1, 0], [8, 1, 0], [1, 8, 0], [2, 4, 0], [3, 4, 0], [4, 2, 3], [3, 1, 1], [12, 1, 0]].each do |size|
    t([word, byte, sign, *size]) { numbers.map { |n| T.integer_pack(n, *size, word | byte | sign) } }
  end
end
t { T.integer_pack(3.7, 1, 1, 0, 0x11) }
t { T.integer_pack("1", 1, 1, 0, 0x11) }

t { [String, Object, BasicObject, Class.new(Array)].map { T.superclass(_1) } }
t { [T.instance_of("", String), T.instance_of("", Object), T.instance_of(Class.new(String).new, String), T.instance_of("".tap { |s| def s.x = 1 }, String)] }

class Hidden
  def shown(a) = [a]
  private def hidden(a) = a
  protected def guarded(a) = a
end
%i[shown hidden guarded missing].each { |name| t(name) { T.call_public(Hidden.new, name, 5) } }
class Hidden
  def method_missing(*a) = [:missing, *a]
  def respond_to_missing?(*) = true
end
%i[shown hidden guarded missing].each { |name| t(name) { T.call_public(Hidden.new, name, 5) } }

t { a = []; [T.pass_block([1, 2]) { a << _1 }, a] }
t { T.pass_block([1, 2]).class }
t { T.pass_block([1, 2]) { break 7 } }
t { [T.set_default({ 1 => 2 }, 5)[3], T.set_default({}, nil)[3]] }
t { [nil, false, true].map { |v| begin; old, $VERBOSE = $VERBOSE, v; T.verbose; ensure; $VERBOSE = old; end } }

e = T::Error.new("told")
t { [e.detailed_message, e.detailed_message(highlight: false), e.detailed_message(highlight: true)] }
t { e.both = 3; [e.both, e.only_read, e.respond_to?(:only_read=), T::Error.public_instance_methods(false).sort] }
t { e.respond_to?(:absent) }
t { e.absent(1, 2) }

t { T.drop(+"hello", 2) }
t { [T.drop(+"hello", 0), T.drop(+"hello", 5), T.drop(+"h\u00e9llo", 3), T.drop(+"x" * 100, 99)] }
t { T.drop("hello".freeze, 2) }
t { s = +"hello world" * 5; u = s.dup; T.drop(s, 2); [s, u] }
t { s = Class.new(String).new("a\u00e9").freeze; r = T.resurrect(s); [r, r.class, r.frozen?, r.encoding] }

t { s = +"hello"; [T.locked(s) { |x| [x.dup, x.frozen?, x.size] }, s] }
t { s = +"hello"; T.locked(s) { |x| x << "a" } }
t { s = +"hello"; T.locked(s) { |x| T.lock(x) } }
t { s = +"hello"; T.locked(s) { |x| raise "in between" } rescue p $!; s << "a" }
t { T.unlock(+"a") }
t { T.lock("a".freeze) }
t { T.unlock("a".freeze) }
t { s = +"a"; T.lock(s); T.unlock(s) << "b" }

r, w = IO.pipe
t { [T.check_file(r, 0), T.check_file(r, 1), T.check_file(w, 2), T.check_file(w, 3)] }
t { T.check_file(r, 2) }
t { T.check_file(w, 1) }
t { [T.closed(r), T.timeout(r), (r.timeout = 0.5; T.timeout(r))] }
t { [T.maybe_wait(Errno::EINTR::Errno, r, 1, nil), T.maybe_wait(Errno::ENOENT::Errno, r, 1, nil), T.maybe_wait(Errno::EAGAIN::Errno, w, 4, nil)] }
t { r.timeout = 0.01; T.maybe_wait(Errno::EAGAIN::Errno, r, 1, nil) }
t { T.maybe_wait(Errno::EAGAIN::Errno, r, 1, 0.01) }
t { T.maybe_wait_for(Errno::EAGAIN::Errno, r, 0.01) }
t { w << "a"; w.flush; T.maybe_wait(Errno::EAGAIN::Errno, r, 1, nil) }
t { [T.maybe_wait_for(Errno::EINTR::Errno, r, 1), T.maybe_wait_for(Errno::ENOENT::Errno, r, 1)] }
t { r.close; [T.closed(r), T.closed(w)] }
t { T.check_file(r, 1) }

t { [T.keep(5), T.keep(6), Thread.new { T.keep(7) }.value, T.keep(0)] }
t { T.make(5000); GC.start; T.make(5000); GC.start; T.frees_in_gc }
