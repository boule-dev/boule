# A small stand-in for test-unit, with what the tests of Fiddle use of it. It runs on CRuby and Boule. run.py starts it.
require "fiddle"
module Test
  module Unit
    class AssertionFailedError < Exception; end
    class PendedError < Exception; end
    class TestCase
      def self.inherited(c) = (super; ALL << c)
      ALL = []
      def flunk(m) = raise(AssertionFailedError, m)
      def assert(v, m = nil) = v || flunk("#{m || "expected true"}, got #{v.inspect}")
      def assert_true(v, m = nil) = assert_equal(true, v, m)
      def assert_equal(a, b, m = nil) = a == b || flunk("#{m} expected #{a.inspect}, got #{b.inspect}")
      def assert_not_equal(a, b, m = nil) = a != b || flunk("#{m} expected something else than #{a.inspect}")
      def assert_nil(v, m = nil) = assert_equal(nil, v, m)
      def assert_not_nil(v, m = nil) = assert(!v.nil?, m)
      def assert_same(a, b, m = nil) = assert(a.equal?(b), m)
      def assert_not_same(a, b, m = nil) = assert(!a.equal?(b), m)
      def assert_instance_of(c, v, m = nil) = assert(v.instance_of?(c), m || "expected a #{c}")
      def assert_kind_of(c, v, m = nil) = assert(v.is_a?(c), m || "expected a #{c}")
      def assert_operator(a, o, b, m = nil) = assert(a.__send__(o, b), m || "#{a.inspect} #{o} #{b.inspect}")
      def assert_predicate(a, o, m = nil) = assert(a.__send__(o), m || "#{a.inspect}.#{o}")
      def assert_empty(v, m = nil) = assert(v.empty?, m)
      def assert_match(r, s, m = nil) = assert(r.is_a?(String) ? s.include?(r) : r =~ s, m || "#{s.inspect} does not match #{r.inspect}")
      def assert_include(a, b, m = nil) = assert(a.include?(b), m)
      def assert_in_delta(a, b, d = 0.001, m = nil) = assert((a - b).abs <= d, m || "#{a} is far from #{b}")
      alias assert_includes assert_include
      def refute(v, m = nil) = assert(!v, m)
      def refute_nil(v, m = nil) = assert_not_nil(v, m)
      alias refute_equal assert_not_equal
      def assert_nothing_raised(*) = yield
      def assert_raise(*c)
        m = c.pop if c.last.is_a?(String)
        c = [StandardError] if c.empty?
        want = c.map { |x| x.is_a?(Exception) ? x.class : x }
        begin
          yield
        rescue *want => e
          c.each { |x| assert_equal(x.message, e.message) if x.is_a?(Exception) }
          return e
        end
        flunk("#{m} expected #{c.inspect}, nothing raised")
      end
      alias assert_raises assert_raise
      def assert_raise_with_message(c, text, m = nil)
        e = assert_raise(c) { yield }
        text === e.message || flunk("expected message #{text.inspect}, got #{e.message.inspect}")
        e
      end
      def omit(why = "") = raise(PendedError, why)
      def omit_if(c, why = "") = c && omit(why)
      def omit_unless(c, why = "") = c || omit(why)
      alias pend omit
      alias skip omit
      def setup = nil
      def teardown = nil
    end
  end
end
module Fiddle
  LIBC_SO, LIBM_SO =
    case RUBY_PLATFORM
    when /darwin/ then ["/usr/lib/libSystem.B.dylib"] * 2
    when /mingw/ then ["ucrtbase.dll"] * 2
    else ["libc.so.6", "libm.so.6"]
    end
  class TestCase < Test::Unit::TestCase
    def setup
      @libc = Fiddle.dlopen(LIBC_SO)
      @libm = Fiddle.dlopen(LIBM_SO)
    end
    # the tests say with this what the ffi backend cannot do
    def ffi_backend? = RUBY_ENGINE != "ruby"
    def under_gc_stress = yield
    def assert_ractor_shareable(_) = omit
  end
end
module Kernel
  alias mini_require require
  def require(n) = n == "envutil" ? true : mini_require(n)
end
$LOADED_FEATURES << File.expand_path("helper.rb", File.dirname(ARGV[0]))
counts = Hash.new(0)
begin
  load ARGV[0]
rescue LoadError => e
  counts[:load] += 1
  puts "load\t#{e.message}" if ENV["FFI_VERBOSE"]
end
Test::Unit::TestCase::ALL.each do |c|
  c.instance_methods.grep(/\Atest_/).sort.each do |name|
    t = c.new
    e = nil
    result = begin
      t.setup
      t.__send__(name)
      :ok
    rescue Test::Unit::PendedError
      :skip
    rescue Test::Unit::AssertionFailedError => e
      :fail
    rescue Exception => e
      :error
    end
    t.teardown rescue nil
    counts[result] += 1
    puts "#{result}\t#{c}##{name}\t#{e.class}: #{e.message}\t#{(e.backtrace || []).first(3)}" if ENV["FFI_VERBOSE"] && e
  end
end
puts "#{File.basename(ARGV[0])}: ok #{counts[:ok]} fail #{counts[:fail]} error #{counts[:error]} skip #{counts[:skip]} load #{counts[:load]}"
