# A small stand-in for RSpec, with what the specs of the ffi gem use of it. It runs on CRuby and Boule. run.py starts it.
require "ffi" unless defined?(FFI)
if RUBY_ENGINE == "ruby"
  require "objspace"
else
  $LOADED_FEATURES << "delegate.rb"
  def DelegateClass(c)
    Class.new do
      def initialize(o) = @o = o
      def method_missing(n, *a, &b) = @o.__send__(n, *a, &b)
      def respond_to_missing?(n, p = false) = @o.respond_to?(n, p)
      def to_ptr = @o
    end
  end
  # Not in Boule yet
  module RbConfig
    CONFIG = { "host_os" => "linux-gnu", "host_cpu" => RUBY_PLATFORM[/[^-]+/] } unless const_defined?(:CONFIG)
  end
  module Kernel
    alias real_require require
    def require(n) = %w[delegate objspace timeout rbconfig].include?(n) ? true : real_require(n)
  end
end
module MiniRSpec
  class ExpectationFailed < Exception; end
  class Skip < Exception; end
  Receive = Struct.new(:name, :args, :value) do
    def with(*) = self
    def and_return(v) = (self.value = v; self)
    def once = self
  end
  RESULTS = []
  Matcher = Struct.new(:name, :blk) do
    def matches?(x, block) = blk.call(x, block)
    def and(o)
      a = blk
      Matcher.new("#{name} and #{o.name}", ->(x, b) { a.call(x, b) && o.blk.call(x, b) })
    end
    def of(x) = Matcher.new("within", ->(v, _) { (v - x).abs <= name })
  end
  class Target
    def initialize(v, b) = (@v, @b = v, b)
    def to(m, *) = m.is_a?(Receive) ? stub(m) : m.matches?(@v, @b) || raise(ExpectationFailed, "expected #{@b ? "block" : @v.inspect} to #{m.name}#{$mini_seen}")
    def stub(m)
      $mini_stubs << [@v, m]
      v, val = @v, m.value
      v.define_singleton_method(m.name) { |*| $mini_calls << [v, m.name]; val }
    end
    def not_to(m, *) = m.matches?(@v, @b) && raise(ExpectationFailed, "expected #{@v.inspect} not to #{m.name}#{$mini_seen}")
    alias to_not not_to
  end
  module Matchers
    def m(n, &b) = Matcher.new(n, b)
    def expect(*v, &b) = Target.new(v[0], b)
    def eq(x) = m("eq #{x.inspect}") { |v, _| v == x }
    def eql(x) = m("eql #{x.inspect}") { |v, _| v.eql?(x) }
    def equal(x) = m("equal") { |v, _| v.equal?(x) }
    def be(*x) = x.empty? ? BeOp.new : m("be #{x[0].inspect}") { |v, _| v.equal?(x[0]) }
    def be_nil = m("be nil") { |v, _| v.nil? }
    def be_falsey = m("be falsey") { |v, _| !v }
    def be_truthy = m("be truthy") { |v, _| v }
    def be_within(d) = Matcher.new(d, nil)
    def be_kind_of(c) = m("be a #{c}") { |v, _| v.is_a?(c) }
    alias be_a be_kind_of
    alias be_an be_kind_of
    alias be_a_kind_of be_kind_of
    def be_instance_of(c) = m("be instance of #{c}") { |v, _| v.instance_of?(c) }
    alias be_an_instance_of be_instance_of
    def include(*x) = m("include #{x.inspect}") { |v, _| x.all? { |y| v.include?(y) } }
    def match(x) = m("match #{x.inspect}") { |v, _| x === v || v == x || (v.respond_to?(:match) && v.match(x)) }
    def be_null = m("be null") { |v, _| v.null? }
    def be_include(x) = include(x)
    def raise_error(c = nil, msg = nil)
      c, msg = Exception, c if c.is_a?(Regexp) || c.is_a?(String)
      m("raise #{c} #{msg}") do |_, b|
        $mini_seen = " (nothing raised)"
        begin
          b.call
          false
        rescue Exception => e
          $mini_seen = " (got #{e.class}: #{e.message.to_s[0, 150]})"
          (c || Exception) === e && (msg.nil? || msg === e.message)
        end
      end
    end
    alias raise_exception raise_error
    def double(*) = Object.new
    def receive(n) = Receive.new(n)
    def allow(v) = Target.new(v, nil)
    def skip(why = "") = raise(Skip, why)
    def pending(why = "") = nil
  end
  class BeOp
    def name = "be op"
    def matches?(v, _) = v
    %i[== > < >= <=].each { |o| define_method(o) { |x| Matcher.new("be #{o} #{x.inspect}", ->(v, _) { v.__send__(o, x) }) } }
  end
  class Group
    include Matchers
    class << self
      attr_accessor :title, :parent
      def hooks = @hooks ||= { before: [], after: [], all: [], after_all: [] }
      def describe(*t, **o, &b)
        c = Class.new(self)
        c.title = [title, *t.map(&:to_s)].compact.join(" ")
        c.parent = self
        return if o[:gc_dependent] || o[:ractor] || t.include?(:gc_dependent) || t.include?(:ractor)
        begin
          c.class_eval(&b)
        rescue Exception => e
          RESULTS << [:load, c.title, "#{e.class}: #{e.message}", (e.backtrace || [])[0, 2]]
        end
        c.run_all
      end
      alias context describe
      def examples = @examples ||= []
      def it(t = "", *tags, **o, &b) = (examples << [t, b] unless tags.include?(:ractor) || o[:ractor] || o[:gc_dependent] || tags.include?(:gc_dependent))
      alias specify it
      alias example it
      def xit(*) = nil
      def before(w = :each, &b) = hooks[w == :all ? :all : :before] << b
      def after(w = :each, &b) = hooks[w == :all ? :after_all : :after] << b
      def around(*) = raise("around")
      def let(n, &b)
        define_method(n) { (@__let ||= {}).fetch(n) { @__let[n] = instance_eval(&b) } }
      end
      alias let! let
      def subject(n = :subject, &b) = let(n, &b)
      def chain(k) = (superclass.respond_to?(:chain) ? superclass.chain(k) : []) + hooks[k]
      def run_all
        return if examples.empty?
        shared = new
        hooks[:all].each { |h| shared.instance_eval(&h) }
        examples.each do |t, b|
          next unless b
          o = new
          shared.instance_variables.each { |i| o.instance_variable_set(i, shared.instance_variable_get(i)) }
          $mini_stubs, $mini_calls = [], []
          r = begin
            chain(:before).each { |h| o.instance_eval(&h) }
            o.instance_eval(&b)
            $mini_stubs.each { |v, m| $mini_calls.any? { |w, n| w.equal?(v) && n == m.name } || raise(ExpectationFailed, "#{m.name} never called") }
            [:ok]
          rescue Skip
            [:skip]
          rescue ExpectationFailed => e
            [:fail, e.message]
          rescue Exception => e
            [:error, "#{e.class}: #{e.message}", (e.backtrace || []).grep_v(/mini_rspec/)[0, 3]]
          end
          chain(:after).each { |h| o.instance_eval(&h) } rescue nil
          RESULTS << [r[0], "#{title} #{t}", *r[1..]]
        end
      end
    end
  end
end
module RSpec
  module Expectations
    ExpectationNotMetError = MiniRSpec::ExpectationFailed
  end
  def self.configure = nil
  def self.describe(*a, **o, &b) = MiniRSpec::Group.describe(*a, **o, &b)
end
def describe(*a, **o, &b) = MiniRSpec::Group.describe(*a, **o, &b)
class Module
  def describe(*a, **o, &b) = MiniRSpec::Group.describe(*a, **o, &b)
end
module TestLibrary
  PATH = ENV["FFI_TESTLIB"]
  OS = { "darwin" => "darwin", "mingw" => "windows" }.find { |part, _| RUBY_PLATFORM.include?(part) }&.last || "linux"
  CPU = RUBY_PLATFORM[/[^-]+/].sub(/\Ax64\z/, "x86_64").then { it == "arm64" ? "aarch64" : it }
  def self.force_gc = GC.start
end
module OrderHelper
  ORDER = :little
  OTHER_ORDER = :big
end
$LOADED_FEATURES << File.join(ENV["FFI_SPECS"], "spec_helper.rb")
load ARGV[0]
at_exit do
  c = Hash.new(0)
  MiniRSpec::RESULTS.each { |r| c[r[0]] += 1 }
  if ENV["FFI_VERBOSE"]
    MiniRSpec::RESULTS.each { |r| puts "#{r[0]}\t#{r[1]}\t#{r[2].to_s[0, 300].inspect}\t#{r[3]}" unless %i[ok skip].include?(r[0]) }
  end
  puts "#{File.basename(ARGV[0])}: ok #{c[:ok]} fail #{c[:fail]} error #{c[:error]} skip #{c[:skip]} load #{c[:load]}"
end
