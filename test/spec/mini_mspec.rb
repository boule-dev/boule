# A small stand-in for mspec, able to run on an incomplete Ruby. test/spec/run.py installs it as ruby/spec's spec_helper.rb.
require "set" rescue nil
class SpecExpectationNotMetError < StandardError; end
class SpecSkip < StandardError; end
$sh = {}; $stk = []; $res = []
class Ctx
  attr_accessor :parent, :befores, :afters, :ba, :aa, :desc, :its, :kids, :blk, :ready
  def initialize(p, d); @parent = p; @desc = d; @befores = []; @afters = []; @ba = []; @aa = []; end
  def chain; @parent ? @parent.chain + [self] : [self]; end
end
class Object
  def describe(*a, **o, &b)
    d = a.map { |x| x.to_s }.join(" ")
    if o[:shared] || (a[0].is_a?(Symbol) && $stk.empty? && b) then $sh[a[0]] = b; return end
    c = Ctx.new($stk.last, d); $stk.push(c)
    begin; b.call; rescue Exception => e; __rep(d + " <describe>", false, e); end
    __all(c.aa); $stk.pop
  end
  def __all(l); l.each { |x| begin; $env.instance_eval(&x); rescue Exception; end }; end
  def context(*a, &b); describe(*a, &b); end
  def __rep(d, ok, e = nil); $out << "#{ok ? "PASS" : "FAIL"}\t#{d.gsub("\n", " ")}\t#{ok ? "" : (e.class.to_s + ": " + e.message.to_s)[0, 160].gsub(/[\n\t]/, " ")}\n"; end
  def it(d, *a, &b)
    c = $stk.last; full = (c.chain.map(&:desc) + [d]).join(" ")
    ok = true; err = nil; $mocks = []
    c.chain.each { |x| next if x.ready; x.ready = true; x.ba.each { |y| begin; $env.instance_eval(&y); rescue Exception => e; __rep(full + " <before all>", false, e); end } }
    o = $env.clone # with the variables and methods from before(:all)
    begin
      c.chain.each { |x| x.befores.each { |y| o.instance_eval(&y) } }
      o.instance_eval(&b) if b
      $mocks.each { |m| m.verify }
    rescue SpecSkip then return
    rescue Exception => e then ok = false; err = e
    end
    begin; c.chain.reverse.each { |x| x.afters.each { |y| o.instance_eval(&y) } }; rescue Exception; end
    $mocks.each { |m| m.undo }
    __rep(full, ok, err)
  end
  def specify(*a, &b); it(*a, &b); end
  def before(w = :each, &b); w == :all ? $stk.last.ba.push(b) : $stk.last.befores.push(b); end
  def after(w = :each, &b); w == :all ? $stk.last.aa.push(b) : $stk.last.afters.push(b); end
  def it_behaves_like(n, m = nil, obj = nil); s = $sh[n] or return __rep("shared #{n}", false, RuntimeError.new("no shared")); __shared(s, m, obj, n); end
  def __shared(s, m, obj, n)
    c = Ctx.new($stk.last, "#{n} #{m}"); $stk.push(c)
    c.befores.push(proc { @method = m; @object = obj })
    om = $env.instance_variable_get(:@method); $env.instance_variable_set(:@method, m); $env.instance_variable_set(:@object, obj)
    begin; $env.instance_eval(&s); rescue Exception => e; __rep("#{n} #{m} <shared>", false, e); end
    $env.instance_variable_set(:@method, om); $stk.pop
  end
end
$env = Object.new; $out = +""
class Pos < BasicObject
  def initialize(o, neg); @o = o; @n = neg; end
  def raise(c = ::Exception, m = nil, o = nil, &b); r = ::RaiseM.new(c, m, b); ok = r.matches?(@o); ok = !ok if @n; ::Kernel.raise ::SpecExpectationNotMetError, "should #{r.msg}" unless ok; r.got; end
  def ==(x); __ck(:==, @o == x, [x]); end
  def !=(x); __ck(:!=, @o != x, [x]); end
  def equal?(x); __ck(:equal?, @o.equal?(x), [x]); end
  def instance_exec(*a); method_missing(:instance_exec, *a); end
  def __ck(n, r, a); r = !r if @n; ::Kernel.raise ::SpecExpectationNotMetError, "Expected #{@o.inspect} #{@n ? "not " : ""}#{n} #{a.map(&:inspect).join(", ")}" unless r; true; end
  def method_missing(n, *a, **k, &b); __ck(n, k.empty? ? @o.__send__(n, *a, &b) : @o.__send__(n, *a, **k, &b), a); end
end
NO_M = Object.new
class Object
  def should(m = NO_M); return Pos.new(self, false) if NO_M.equal?(m); raise SpecExpectationNotMetError, "should #{m.msg}: #{self.inspect}" unless m.matches?(self); end
  def should_not(m = NO_M); return Pos.new(self, true) if NO_M.equal?(m); raise SpecExpectationNotMetError, "should not #{m.msg}: #{self.inspect}" if m.matches?(self); end
end
class Mt; def initialize(n, &b); @n = n; @b = b; end; def matches?(o); @b.call(o); end; def msg; @n; end; end
class RaiseM
  def initialize(c, m, b); @c = c; @m = m; @b = b; end
  def matches?(pr); begin; pr.call; rescue Exception => e; @got = e; raise e if e.is_a?(SpecSkip); return false unless e.is_a?(@c); return false if @m && !(@m.is_a?(Regexp) ? @m =~ e.message : @m == e.message); @b.call(e) if @b; return true; end; @got = nil; false; end
  def got; @got; end
  def msg; "raise #{@c} #{@m.inspect} but got #{@got ? @got.class.to_s + ":" + @got.message.to_s : "nothing"}"; end
end
class Capt; def initialize; @s = +""; end; def write(*a); a.each { |x| @s << x.to_s }; a.size; end; def print(*a); write(*a); nil; end; def <<(x); write(x); self; end; def puts(*a); a = [""] if a.empty?; a.flatten.each { |x| x = x.to_s; write(x.end_with?("\n") ? x : x + "\n") }; nil; end; def to_s; @s; end; def flush; self; end; def sync=(x); end; def tty?; false; end; end
class Object
  def raise_error(c = Exception, m = nil, &b); (m = c; c = Exception) if c.is_a?(String) || c.is_a?(Regexp); RaiseM.new(c, m, b); end
  def raise_consistent_error(c, m = nil, &b); RaiseM.new(c, m, b); end
  def be_nil; Mt.new("be nil") { |o| o.nil? }; end
  def be_true; Mt.new("be true") { |o| true == o }; end
  def be_false; Mt.new("be false") { |o| false == o }; end
  def be_true_or_false; Mt.new("be bool") { |o| o == true || o == false }; end
  def be_empty; Mt.new("be empty") { |o| o.empty? }; end
  def be_kind_of(c); Mt.new("be kind_of #{c}") { |o| o.is_a?(c) }; end
  def be_an_instance_of(c); Mt.new("be instance_of #{c}") { |o| o.instance_of?(c) }; end
  def be_ancestor_of(c); Mt.new("be ancestor of #{c}") { |o| c.ancestors.include?(o) }; end
  def equal(x); Mt.new("equal #{x.inspect}") { |o| o.equal?(x) }; end
  def eql(x); Mt.new("eql #{x.inspect}") { |o| o.eql?(x) }; end
  def include(*x); return super if self.is_a?(Module) || x.any? { |y| y.is_a?(Module) && !y.is_a?(Class) }; Mt.new("include #{x.inspect}") { |o| x.all? { |y| y.is_a?(Hash) && o.is_a?(Hash) ? y.all? { |k, v| o[k] == v } : o.include?(y) } }; end
  def include_any_of(*x); Mt.new("include any #{x.inspect}") { |o| x.any? { |y| o.include?(y) } }; end
  def be_close(x, t); Mt.new("be close #{x}") { |o| (o - x).abs < t }; end
  def be_nan; Mt.new("be nan") { |o| o.is_a?(Float) && o.nan? }; end
  def be_positive_infinity; Mt.new("be inf") { |o| o.is_a?(Float) && o.infinite? == 1 }; end
  def be_negative_infinity; Mt.new("be -inf") { |o| o.is_a?(Float) && o.infinite? == -1 }; end
  def be_positive_zero; Mt.new("be +0") { |o| o == 0 && 1 / o > 0 }; end
  def be_negative_zero; Mt.new("be -0") { |o| o == 0 && 1 / o < 0 }; end
  def have_method(n); Mt.new("have method #{n}") { |o| o.respond_to?(n) }; end
  def respond_to(n); Mt.new("respond to #{n}") { |o| o.respond_to?(n) }; end
  def have_instance_method(n, i = true); Mt.new("have imeth #{n}") { |o| o.instance_methods(i).include?(n.to_sym) }; end
  def have_public_instance_method(n, i = true); Mt.new("have pub imeth #{n}") { |o| o.public_instance_methods(i).include?(n.to_sym) }; end
  def have_private_instance_method(n, i = true); Mt.new("have priv imeth #{n}") { |o| o.private_instance_methods(i).include?(n.to_sym) }; end
  def have_protected_instance_method(n, i = true); Mt.new("have prot imeth #{n}") { |o| o.protected_instance_methods(i).include?(n.to_sym) }; end
  def have_private_method(n); Mt.new("have priv meth #{n}") { |o| o.private_methods.include?(n.to_sym) }; end
  def have_singleton_method(n, i = true); Mt.new("have smeth #{n}") { |o| o.singleton_methods(i).include?(n.to_sym) }; end
  def have_constant(n); Mt.new("have const #{n}") { |o| o.const_defined?(n) }; end
  def have_instance_variable(n); Mt.new("have ivar #{n}") { |o| o.instance_variables.include?(n.to_sym) }; end
  def have_class_variable(n); Mt.new("have cvar #{n}") { |o| o.class_variables.include?(n.to_sym) }; end
  def __cap(e = false); o = e ? $stderr : $stdout; c = Capt.new; e ? $stderr = c : $stdout = c; begin; yield; ensure; e ? $stderr = o : $stdout = o; end; c.to_s; end
  def output(a = nil, b = nil); Mt.new("output #{a.inspect}") { |pr| s = __cap { pr.call }; a.nil? || (a.is_a?(Regexp) ? a =~ s : a == s) }; end
  def complain(a = nil, **o); Mt.new("complain #{a.inspect}") { |pr| v = $VERBOSE; $VERBOSE = o.fetch(:verbose, false); begin; s = __cap(true) { pr.call }; ensure; $VERBOSE = v; end; a.nil? ? !s.empty? : (a.is_a?(Regexp) ? a =~ s : a == s) }; end
  def output_to_fd(*a); raise SpecSkip; end
  def __ver(v); a = v.split(".").map(&:to_i); a << 0 while a.size < 3; a; end
  def __vin(r, v); v = __ver(v); if r.is_a?(Range) then lo = r.begin; hi = r.end; (lo.nil? || lo == "" || (__ver(lo) <=> v) <= 0) && (hi.nil? || hi == "" || (r.exclude_end? ? (__ver(hi) <=> v) > 0 : (__ver(hi) <=> v) >= 0)) else (__ver(r) <=> v) <= 0 end; end
  def ruby_version_is(*r); m = r.any? { |x| __vin(x, "4.0.10") }; return m unless block_given?; yield if m; end
  def ruby_bug(b, r); yield unless __vin(r, "4.0.10"); end
  LONG = RUBY_PLATFORM =~ /mingw|mswin/ ? 32 : 64
  def __platform(a) = a.any? { |s| Symbol === s && (s == :windows ? LONG == 32 : RUBY_PLATFORM.include?(s.to_s)) }
  def __sizes(o) = o[:c_long_size] == LONG || o[:pointer_size] == 64 || o[:wordsize] == 64
  def platform_is(*a, **o); m = (a.empty? || __platform(a)) && (o.empty? || __sizes(o)); return m unless block_given?; yield if m; end
  def platform_is_not(*a, **o); m = !(__platform(a) || __sizes(o)); return m unless block_given?; yield if m; end
  def guard(c); yield if c.call; end
  def guard_not(c); yield unless c.call; end
  def as_user; yield; end
  def as_superuser; end
  def not_supported_on(*a); yield; end
  def with_feature(*a); yield; end
  def without_feature(*a); end
  def conflicts_with(*a); yield; end
  def little_endian; yield; end
  def big_endian; end
  def kernel_version_is(*a); end
  def suppress_warning; v = $VERBOSE; $VERBOSE = nil; yield; ensure; $VERBOSE = v; end
  def suppress_keyword_warning(&b); suppress_warning(&b); end
  def deviates_on(*a); end
  def extended_on(*a); end
  def compliant_on(*a); yield; end
  def nan_value; 0.0 / 0; end
  def infinity_value; 1.0 / 0; end
  def bignum_value(p = 0); (2**64) + p; end
  def max_long; 2**63 - 1; end
  def min_long; -(2**63); end
  def fixnum_max; 2**62 - 1; end
  def fixnum_min; -(2**62); end
  def fixture(f, *a); d = File.dirname(f); d = File.join(d, "fixtures") unless d.end_with?("/fixtures"); File.join(d, *a); end
  # these start another Ruby, which takes long: only with run.py --exe
  def ruby_cmd(code, options: nil, args: nil, escape: nil, **)
    raise SpecSkip unless exe = ENV["SPEC_RUBY_EXE"]
    code = File.exist?(code) ? code : "-e '#{code.gsub("'") { "'\\''" }}'" if code
    [exe, options, code, args].compact.join(" ")
  end
  def ruby_exe(code = :none, exit_status: 0, env: nil, dir: nil, **options)
    raise SpecSkip unless exe = ENV["SPEC_RUBY_EXE"]
    return exe.split if code == :none
    old = (env || {}).to_h { |k, _| [k.to_s, ENV[k.to_s]] }
    (env || {}).each { |k, v| ENV[k.to_s] = v }
    command = ruby_cmd(code, **options)
    out = dir ? Dir.chdir(dir) { `#{command}` } : `#{command}`
    status = $?.signaled? && Symbol === exit_status ? Signal.signame($?.termsig).then { |x| :"SIG#{x}" } : $?.exitstatus
    raise SpecExpectationNotMetError, "exit status #{status.inspect}, expected #{exit_status.inspect}: #{command}" if status != exit_status
    out
  ensure
    old&.each { |k, v| ENV[k] = v }
  end
  # run.py makes the directory and removes it afterwards
  def tmp(name, unique = true)
    if unique && !name.empty? then $tmps = $tmps.to_i + 1; at = (name.rindex("/") || -1) + 1; name = name[0, at] + "#{$tmps}-" + name[at..] end
    "#{SPEC_TEMP_DIR}/#{name}"
  end
  def touch(name, mode = "w"); mkdir_p File.dirname(name); text = Capt.new; yield text if block_given?; File.write(name, text.to_s); name; end
  def mkdir_p(path); return if File.directory?(path); mkdir_p(File.dirname(path)); Dir.mkdir(path); end
  def rm_r(*paths)
    paths.each do |path|
      if File.directory?(path) && !File.symlink?(path) then Dir.children(path).each { |x| rm_r("#{path}/#{x}") }; Dir.rmdir(path)
      elsif File.exist?(path) || File.symlink?(path) then File.delete(path)
      end
    end
  end
  def mock_to_path(path); m = mock("path"); m.should_receive(:to_path).and_return(path); m; end
  def with_timezone(name, offset = nil, dst = "")
    zone = name.dup; zone += "#{-offset}:00:00" if offset; old = ENV["TZ"]; ENV["TZ"] = zone + dst
    begin; yield; ensure; ENV["TZ"] = old; end
  end
  def new_fd(name, mode = "w:utf-8")
    mode = mode[:mode] || mode[:flags] if mode.is_a?(Hash)
    IO.sysopen(name, mode.is_a?(String) ? mode.split(":")[0] : mode)
  end
  def new_io(name, mode = "w:utf-8"); IO.new(new_fd(name, mode), mode); end
  def skip(*a); raise SpecSkip; end
  def flunk(m = "flunk"); raise SpecExpectationNotMetError, m; end
  def evaluate(str, desc = nil, &b); it("evaluates #{desc || str}") { eval str, binding; __ev = nil; instance_exec(&b) } if false; end
end
TOLERANCE = 0.00003 unless defined?(TOLERANCE)
TIME_TOLERANCE = 20.0 unless defined?(TIME_TOLERANCE)
module ScratchPad; def self.clear; @r = nil; end; def self.record(x); @r = x; end; def self.<<(x); @r << x; self; end; def self.recorded; @r; end; def self.inspect; "<ScratchPad>"; end; end
class MExp
  attr_reader :name, :args
  def initialize(o, n, neg); @o = o; @name = n; @min = neg ? 0 : 1; @max = neg ? 0 : 1; @calls = 0; @ret = [nil]; @args = nil; end
  def with(*a); @args = a; self; end
  def and_return(*r); @ret = r; if r.size > 1 && @max == 1 then @min = @max = r.size end; self; end
  def and_raise(e); @raise = e; self; end
  def and_yield(*a); (@y ||= []) << a; self; end
  def any_number_of_times; @min = 0; @max = nil; self; end
  def at_least(n); @min = { once: 1, twice: 2 }[n] || n; @max = nil; self; end
  def at_most(n); @min = 0; @max = { once: 1, twice: 2 }[n] || n; self; end
  def exactly(n); @min = @max = { once: 1, twice: 2 }[n] || n; self; end
  def once; exactly(1); end
  def twice; exactly(2); end
  def times; self; end
  def never; exactly(0); end
  def ok?(a); @args.nil? || @args == [:any_args] || (@args == [:no_args] ? a.empty? : @args == a); end
  def run(a, b); @calls += 1; raise SpecExpectationNotMetError, "mock #{@name} called too often" if @max && @calls > @max; raise @raise if @raise; if @y then @y.each { |z| b.call(*z) } end; @ret[@calls - 1] .nil? && @calls > @ret.size ? @ret.last : @ret[@calls - 1]; end
  def verify; raise SpecExpectationNotMetError, "mock #{@name} expected #{@min} calls, got #{@calls}" if @calls < @min; end
  def undo; (class << @o; self; end).__send__(:remove_method, @name); rescue NameError; end
end
$mx = {}.compare_by_identity
class Object
  def __mock(n, neg); e = MExp.new(self, n.to_sym, neg); $mocks << e; l = (($mx[self] ||= {})[n.to_sym] ||= []); l.reject! { |x| !$mocks.include?(x) }; l.unshift(e)
    define_singleton_method(n) { |*a, &b| x = l.find { |z| z.ok?(a) } or raise SpecExpectationNotMetError, "mock #{n} unexpected args #{a.size}"; x.run(a, b) }; e; end
  def should_receive(n); __mock(n, false); end
  def should_not_receive(n); __mock(n, true); end
  def stub!(n); __mock(n, false).any_number_of_times; end
  def any_args; :any_args; end
  def no_args; :no_args; end
  def mock(n = nil, **o); m = MockO.new(n); m; end
  def mock_int(v); m = MockO.new("int"); m.define_singleton_method(:to_int) { v }; m; end
  def mock_numeric(n = nil, **o); NumericMockObject.new(n); end
end
class MockO; def initialize(n); @name = n; end; def inspect; "#<Mock #{@name}>"; end; end
MockObject = MockO; class NumericMockObject < Numeric; def initialize(n = nil, **o); end; end
# makes @argf, an ARGF for some files
def argf(names)
  @argf = ARGF.class.new(*names)
  yield
ensure
  file = @argf.file
  file.close unless file.nil? || file.closed? || file == STDIN
end
module MSpec; def self.method_missing(*a); nil; end; end
class SpecVersion; def initialize(*a); end; end
SPEC_TEMP_DIR = ENV["SPEC_TEMP_DIR"] rescue SPEC_TEMP_DIR = "/nonexistent"
CODE_LOADING_DIR = File.expand_path("fixtures/code", File.dirname(__FILE__))
$VERBOSE = nil
class Object
  def be_computed_by(m, *a); Mt.new("be computed by #{m}") { |arr| arr.all? { |l| *r, v = l; x = r.shift; x.__send__(m, *(r + a)) == v } }; end
  def it_should_behave_like(*a); it_behaves_like(*a); end
end
