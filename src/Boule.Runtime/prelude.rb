# Calls in this file find the methods that Boule comes with, even if the program has put others in their place.
# docs/architecture.md, "Core classes", has the exceptions.
module Kernel
  def pp(*objects)
    require "pp" # defines this method again
    __send__(:pp, *objects)
  end
  def warn(*messages, uplevel: nil, category: nil)
    unless category.nil?
      raise TypeError, "no implicit conversion of #{category.class} into Symbol" unless category.respond_to?(:to_sym)
      category = category.__send__(:to_sym) unless category.is_a?(Symbol)
      return unless Warning[category]
    end
    return if $VERBOSE.nil? || messages.empty?
    unless uplevel.nil?
      uplevel = Primitive.int(uplevel)
      raise ArgumentError, "negative level (#{uplevel})" if uplevel < 0
      place = caller_locations(uplevel + 1, 1)&.first
      place = place ? "#{place.path}:#{place.lineno}: warning: " : "warning: "
    end
    Primitive.warn_with([self, place, messages, category])
    nil
  end
  def display(o = $stdout); o.write(self); nil; end
  def loop
    return to_enum(:loop) { Float::INFINITY } unless block_given?
    begin
      while true
        yield
      end
    rescue StopIteration => e
      e.result
    end
  end
  def tap; yield self; self; end
  def then; return to_enum(:then) { 1 } unless block_given?; yield self; end
  alias yield_self then
  def throw(tag, value = nil)
    Primitive.throw_to(tag, value)
    raise UncaughtThrowError.new(tag, value, "uncaught throw %p")
  end
  # a Chain has no `next`, so its methods without a block give an Enumerator over an Enumerator
  def to_enum(m = :each, *args, **kw, &size); Enumerator.__make(Enumerator::Chain === self ? Enumerator.__make(self, :each, [], {}, proc { self.size }) : self, Symbol === m ? m : Primitive.name(m), args, kw, size); end
  def enum_for(m = :each, *args, **kw, &size); Enumerator.__make(Enumerator::Chain === self ? Enumerator.__make(self, :each, [], {}, proc { self.size }) : self, Symbol === m ? m : Primitive.name(m), args, kw, size); end
end
class Thread
  def fetch(name, default = (none = true))
    Primitive.warn "block supersedes default value argument" if block_given? && !none
    return self[name] if key?(name)
    return yield(name) if block_given?
    return default unless none
    ::Kernel.raise KeyError.new("key not found: #{name.inspect}", receiver: self, key: name)
  end
  def self.handle_interrupt(kinds)
    raise ArgumentError, "block is needed." unless block_given?
    Primitive.push_interrupt_mask(kinds)
    begin
      Primitive.check_interrupts
      yield
    ensure
      Primitive.pop_interrupt_mask
    end
  end
  def self.each_caller_location(start = 1, length = nil, **keywords)
    raise ArgumentError, "unknown keyword: #{keywords.keys.map(&:inspect).join(", ")}" unless keywords.empty?
    raise LocalJumpError, "no block given" unless block_given?
    callers = Primitive.callers(start, length)
    while place = Primitive.next_caller(callers)
      yield place
    end
    nil
  end
  class Mutex
    def synchronize
      raise ThreadError, "must be called with a block" unless block_given?
      lock
      begin
        yield
      ensure
        unlock
      end
    end
  end
end
class TracePoint
  def self.allow_reentry
    state = Primitive.allow_trace
    begin
      raise ArgumentError, "no block given" unless block_given?
      yield
    ensure
      Primitive.forbid_trace(state)
    end
  end
  def enable(target: nil, target_line: nil, target_thread: true)
    before = Primitive.enable_trace(self, target, target_line, target_thread, block_given?)
    return before unless block_given?
    begin
      yield
    ensure
      Primitive.disable_trace(self, false) unless before
    end
  end
  def disable
    before = Primitive.disable_trace(self, block_given?)
    return before unless block_given?
    begin
      yield
    ensure
      Primitive.resume_trace(self) if before
    end
  end
end
class Fiber
  def self.blocking
    fiber = current
    before = Primitive.set_blocking(true)
    begin
      yield fiber
    ensure
      Primitive.set_blocking(before)
    end
  end
end
class Proc
  def >>(other)
    raise TypeError, "callable object is expected" unless other.respond_to?(:call)
    first = self
    if lambda?
      ->(*args, **options, &block) { other.__send__(:call, first.call(*args, **options, &block)) }
    else
      proc { |*args, **options, &block| other.__send__(:call, first.call(*args, **options, &block)) }
    end
  end
  def <<(other)
    raise TypeError, "callable object is expected" unless other.respond_to?(:call)
    last = self
    if !other.is_a?(Proc) || other.lambda?
      ->(*args, **options, &block) { last.call(other.__send__(:call, *args, **options, &block)) }
    else
      proc { |*args, **options, &block| last.call(other.__send__(:call, *args, **options, &block)) }
    end
  end
  def curry(arity = nil)
    wanted = Primitive.curry_arity(self, arity)
    all = self
    collect =
      if lambda?
        ->(given) { ->(*args, &block) { (args = given + args).size < wanted ? collect.call(args) : all.call(*args, &block) } }
      else
        ->(given) { proc { |*args, &block| (args = given + args).size < wanted ? collect.call(args) : all.call(*args, &block) } }
      end
    collect.call([])
  end
end
class Binding
  # irb replaces this method with its own
  def irb(...)
    suppressed = Thread.current[:__bundled_gems_warning_suppression]
    Thread.current[:__bundled_gems_warning_suppression] = ["reline", "rdoc"]
    begin
      require "irb"
    rescue LoadError
      raise unless defined?(Gem)
      Gem.respond_to?(:__force_activate) ? Gem.__force_activate("irb") : Gem::BUNDLED_GEMS.force_activate("irb")
      require "irb"
    end
    __send__(:irb, ...)
  ensure
    Thread.current[:__bundled_gems_warning_suppression] = suppressed
  end
  alias irb irb # so that -w has no warning about that, as in CRuby
end
class Method
  def >>(other); to_proc >> other; end
  def <<(other); to_proc << other; end
  def curry(arity = nil); to_proc.curry(arity); end
end
class NameError
  def initialize(message = nil, name = nil, receiver: (none = true)); super(message); @__name = name; @__receiver = receiver unless none; self; end
  def name; @__name; end
  def receiver; defined?(@__receiver) ? @__receiver : raise(ArgumentError, "no receiver is available"); end
end
class FrozenError
  def initialize(message = nil, receiver: (none = true)); super(message); @__receiver = receiver unless none; self; end
  def receiver; defined?(@__receiver) ? @__receiver : raise(ArgumentError, "no receiver is available"); end
end
class NoMethodError
  def initialize(message = nil, name = nil, args = nil, private_call = false, receiver: (none = true))
    super(message, name); @__args = args; @__private = private_call; @__receiver = receiver unless none; self
  end
  def args; @__args; end
  def private_call?; @__private ? true : false; end
end
class StopIteration; def result; @__result; end; def __set(r); @__result = r; self; end; end
class UncaughtThrowError
  # the message is a format for the tag
  def initialize(tag, value, *message); super(*message); @__tag = tag; @__value = value; self; end
  def to_s; format(super, @__tag); end
  def tag; @__tag; end
  def value; @__value; end
end
class SystemExit
  def initialize(status = 0, *message)
    @__status = case status when true then 0 when false then 1 when Integer then status end
    message.unshift(status) if @__status.nil?
    @__status ||= 0
    super(*message)
  end
  def status; @__status; end
  def success?; @__status.nil? || @__status == 0; end
end
class SignalException
  def initialize(signal, *message)
    number = Primitive.signal(signal)
    if signal.is_a?(Integer)
      raise ArgumentError, "invalid signal number (#{number})" unless number.between?(0, 64)
    elsif !message.empty?
      raise ArgumentError, "wrong number of arguments (given #{message.size + 1}, expected 1)"
    end
    @__signo = number
    super(message.empty? ? "SIG#{Signal.signame(number) || number}" : message[0])
  end
  def signo; @__signo; end
  def signm; message; end
end
class Interrupt; def initialize(message = self.class.to_s); super(2, message); end; end
class LoadError; attr_reader :path; end
class SyntaxError; attr_reader :path; end
class NoMatchingPatternKeyError
  def initialize(message = nil, matchee: (no_matchee = true), key: (no_key = true))
    super(message)
    @__matchee = matchee unless no_matchee
    @__key = key unless no_key
    self
  end
  def key; defined?(@__key) ? @__key : raise(ArgumentError, "no key is available"); end
  def matchee; defined?(@__matchee) ? @__matchee : raise(ArgumentError, "no matchee is available"); end
end
class KeyError
  def initialize(message = nil, receiver: (no_receiver = true), key: (no_key = true))
    super(message)
    @__receiver = receiver unless no_receiver
    @__key = key unless no_key
    self
  end
  def key; defined?(@__key) ? @__key : raise(ArgumentError, "no key is available"); end
  def receiver; defined?(@__receiver) ? @__receiver : raise(ArgumentError, "no receiver is available"); end
end
module Warning
  @on = { deprecated: false, experimental: true, performance: false, strict_unused_block: false }
  def self.[](c); raise TypeError, "wrong argument type #{c.class} (expected Symbol)" unless c.is_a?(Symbol); @on.fetch(c) { raise ArgumentError, "unknown category: #{c}" }; end
  def self.[]=(c, v)
    self[c]
    Primitive.warn_of_unused_blocks(v) if c == :strict_unused_block
    @on[c] = v ? true : false
  end
  def self.categories; @on.keys; end
  def warn(message, category: nil)
    raise TypeError, "wrong argument type #{message.class} (expected String)" unless message.is_a?(String)
    Primitive.write_warning(message) if category.nil? || self[category]
    nil
  end
  extend self
end
module Comparable
  def <(o); __c(o) < 0; end
  def >(o); __c(o) > 0; end
  def <=(o); __c(o) <= 0; end
  def >=(o); __c(o) >= 0; end
  def __c(o); (self <=> o) || Primitive.cmp(nil, self, o); end
  def __between?(a, b); __c(a) >= 0 && __c(b) <= 0; end
  def clamp(min, max = (one = true; nil))
    if one
      raise TypeError, "wrong argument type #{min.class} (expected Range)" unless Range === min
      raise ArgumentError, "cannot clamp with an exclusive range" if min.exclude_end? && !min.end.nil?
      min, max = min.begin, min.end
    end
    return self < min ? min : self > max ? max : self if Integer === self && Integer === min && Integer === max && min <= max
    raise ArgumentError, "min argument must be less than or equal to max argument" if !min.nil? && !max.nil? && ((min <=> max) || Primitive.cmp(nil, min, max)) > 0
    unless min.nil?
      way = __c(min)
      return self if way == 0
      return min if way < 0
    end
    !max.nil? && __c(max) > 0 ? max : self
  end
end
class Integer
  def times
    return to_enum(:times) { self < 0 ? 0 : self } unless block_given?
    i = 0
    while i < self
      yield i
      i += 1
    end
    self
  end
  def upto(n)
    return to_enum(:upto, n) { __steps_to(n, 1, false) } unless block_given?
    i = self
    while i <= n
      yield i
      i += 1
    end
    self
  end
  def downto(n)
    return to_enum(:downto, n) { __steps_to(n, -1, false) } unless block_given?
    i = self
    while i >= n
      yield i
      i -= 1
    end
    self
  end
  def allbits?(m); m = Primitive.int(m) unless Integer === m; self & m == m; end
  def nobits?(m); self & (Integer === m ? m : Primitive.int(m)) == 0; end
  def ceildiv(o); -div(0 - o); end
  def gcdlcm(o); [gcd(o), lcm(o)]; end
  def self.try_convert(x)
    return x if Integer === x
    return nil unless x.respond_to?(:to_int)
    i = x.to_int
    raise TypeError, "can't convert #{x.class} to Integer (#{x.class}#to_int gives #{i.class})" unless i.nil? || Integer === i
    i
  end
  def anybits?(m); self & (Integer === m ? m : Primitive.int(m)) != 0; end
end
class Numeric
  def <=>(other); equal?(other) ? 0 : nil; end
  def clone(freeze: true)
    raise ArgumentError, "can't unfreeze #{self.class}" if freeze == false
    raise ArgumentError, "unexpected value for freeze: #{freeze.class}" unless freeze.nil? || freeze == true
    self
  end
  def dup; self; end
  def singleton_method_added(name)
    singleton_class.remove_method(name)
    raise TypeError, "can't define singleton method \"#{name}\" for #{self.class}"
  end
  def coerce(other)
    return [other, self] if self.class == Primitive.class_of(other)
    me = Float(self)
    [Float(other), me]
  end
  def step(limit = (no_limit = true; nil), step = (no_step = true; nil), **options, &b)
    if options.empty?
      # what most programs do, first
      if block_given?
        if Primitive.fixnum?(self) && (limit.nil? || Primitive.fixnum?(limit)) && (no_step || Primitive.fixnum?(step) && step != 0)
          __integer_steps(limit, no_step ? 1 : step, &b)
          return self
        elsif is_a?(Float) && limit.is_a?(Float) && (no_step || step.is_a?(Float) && step != 0)
          __float_steps(limit, no_step ? 1.0 : step, false, &b)
          return self
        end
      end
    else
      unknown = options.keys - %i[by to]
      raise ArgumentError, "unknown keyword#{"s" if unknown.size > 1}: #{unknown.map(&:inspect).join(", ")}" unless unknown.empty?
      if options.key?(:to)
        raise ArgumentError, "to is given twice" unless no_limit
        limit = options[:to]
      end
      if options.key?(:by)
        raise ArgumentError, "step is given twice" unless no_step
        step = options[:by]
      end
    end
    unless block_given?
      args = no_limit ? [] : no_step ? [limit] : [limit, step]
      step = 1 if step.nil?
      raise ArgumentError, "step can't be 0" if step == 0
      if (limit.nil? || limit.is_a?(Numeric)) && step.is_a?(Numeric)
        return Enumerator::ArithmeticSequence.__of(self, :step, args, options, self, limit, step, false)
      end
      return to_enum(:step, limit, step) do
        down = Numeric.__down?(step)
        __steps_to(limit.nil? ? (down ? -Float::INFINITY : Float::INFINITY) : limit, step, false)
      end
    end
    raise TypeError, "step must be numeric" if step.nil? && !no_step
    raise ArgumentError, "step can't be 0" if step == 0
    step = 1 if step.nil?
    down = Numeric.__down?(step)
    limit = down ? -Float::INFINITY : Float::INFINITY if limit.nil?
    endless = limit.is_a?(Float) && limit.infinite? == (down ? -1 : 1)
    i = self
    if Primitive.fixnum?(i) && Primitive.fixnum?(step) && (endless || Primitive.fixnum?(limit))
      __integer_steps(endless ? nil : limit, step, &b)
    elsif i.is_a?(Float) || limit.is_a?(Float) || step.is_a?(Float)
      __float_steps(limit, step, false, &b)
    elsif down
      until i < limit; yield i; i += step; end
    else
      until i > limit; yield i; i += step; end
    end
    self
  end
  # a method of its own, because loops are faster in small methods
  def __integer_steps(limit, step)
    i = self
    if limit.nil?
      while true; yield i; i += step; end
    elsif step > 0
      while i <= limit; yield i; i += step; end
    else
      while i >= limit; yield i; i += step; end
    end
  end
  def self.__down?(step)
    raise TypeError, "0 can't be coerced into #{step.class}" unless step.respond_to?(:>)
    !(step > 0)
  end
  # Computes each Float from the first one, so that errors do not add up. The last is never beyond the limit
  def __float_steps(limit, step, without_end)
    step = Primitive.double(step)
    from = Primitive.double(self)
    limit = limit.nil? ? (step < 0 ? -Float::INFINITY : Float::INFINITY) : Primitive.double(limit)
    n = Primitive.float_steps(from, limit, step, without_end)
    return if n.is_a?(Float) && n.nan?
    if step.infinite?
      yield from if n > 0
    elsif step == 0
      while true; yield from; end
    else
      i = 0
      if step > 0
        while i < n
          x = i * step + from
          yield x > limit ? limit : x
          i += 1
        end
      else
        while i < n
          x = i * step + from
          yield x < limit ? limit : x
          i += 1
        end
      end
    end
  end
  def self.__whole(n); n.is_a?(Float) && n.nan? ? n.floor : n; end # raises a FloatDomainError
  # how many numbers there are from here to the limit
  def __steps_to(limit, step, without_end)
    return Numeric.__whole(Primitive.float_steps(self, limit, step, without_end)) if is_a?(Float) || limit.is_a?(Float) || step.is_a?(Float)
    order = Primitive.cmp(step <=> 0, step, 0)
    return Float::INFINITY if order == 0
    return 0 if order < 0 ? self < limit : self > limit
    n = (limit - self).div(step)
    last = self + n * step
    !without_end || (order < 0 ? limit < last : limit > last) ? n + 1 : n
  end
  def nonzero?; zero? ? nil : self; end
  # Integer and Float have their own; these are for the classes of a program, which define coerce, <=> and arithmetic
  def +@; self; end
  def -@; zero, me = coerce(0); zero - me; end
  def zero?; self == 0; end
  def positive?; self > 0; end
  def negative?; self < 0; end
  def abs; self < 0 ? -self : self; end
  alias magnitude abs
  def div(o); raise ZeroDivisionError, "divided by 0" if 0 == o; (self / o).floor; end
  def %(o); self - o * __send__(:div, o); end
  alias modulo %
  def divmod(o); [div(o), self % o]; end
  def remainder(o)
    x = self
    x, o = Primitive.coerced(x, o) unless Numeric === o
    r = x % o
    return r unless r != 0 && (x < 0 && o > 0 || x > 0 && o < 0)
    o.is_a?(Float) && o.infinite? ? x : r - o
  end
  def fdiv(o); Float(self) / o; end
  def floor(*a); Float(self).floor(*a); end
  def ceil(*a); Float(self).ceil(*a); end
  def round(*a, **k); Float(self).round(*a, **k); end
  def truncate(*a); Float(self).truncate(*a); end
  def numerator; to_r.numerator; end
  def denominator; to_r.denominator; end
end
module Enumerable
  # each may yield several values; most methods see them as one array, or nil if there is none
  Primitive.for_caller self, def __each1(&b); each(&Primitive.packed(b, false)); end
  # the block also learns whether there were several
  Primitive.for_caller self, def __each_many(&b); each(&Primitive.packed(b, true)); end
  # For methods that call their own block without a value if each yields none. The block gets a second value: nil for none, true for
  # several, anything else for one, because a loop has the index there. Optional parameters or |*x| would be much slower.
  Primitive.for_caller self, def __each_or_none(*a, &b); each(*a, &Primitive.packed(b, true)); end
  def chain(*others); Enumerator::Chain.__of([self, *others]); end
  def __esize; respond_to?(:size) ? __send__(:size) : nil; end
  Primitive.for_caller self, def to_a(*a, **k); r = []; each(*a, **k) { |*x| r << (x.size > 1 ? x : x[0]); nil }; r; end
  # what each yields. Array and Hash answer faster unless the program has changed each
  Primitive.for_caller self, def __to_a(*a, **k); r = []; each(*a, **k) { |*x| r << (x.size > 1 ? x : x[0]); nil }; r; end
  Primitive.for_caller self, def entries(*a); __to_a(*a); end
  def map(&b); return to_enum(:map) { __esize } unless b; r = []; each(&Primitive.gathering(b, r)); r; end
  def collect(&b); return to_enum(:collect) { __esize } unless b; r = []; each(&Primitive.gathering(b, r)); r; end
  def flat_map
    return to_enum(:flat_map) { __esize } unless block_given?
    r = []
    each { |*x| v = yield(*x); a = Primitive.try_ary(v); a ? r.concat(a) : r << v }
    r
  end
  def collect_concat(&b); b ? flat_map(&b) : to_enum(:collect_concat) { __esize }; end
  def select; return to_enum(:select) { __esize } unless block_given?; r = []; __each_or_none { |x, n| r << x if (n.nil? ? yield : yield(x)) }; r; end
  def filter(&b); b ? select(&b) : to_enum(:filter) { __esize }; end
  def find_all; return to_enum(:find_all) { __esize } unless block_given?; r = []; __each_or_none { |x, n| r << x if (n.nil? ? yield : yield(x)) }; r; end
  def filter_map; return to_enum(:filter_map) { __esize } unless block_given?; r = []; each { |*x| v = yield(*x); r << v if v }; r; end
  def reject; return to_enum(:reject) { __esize } unless block_given?; r = []; __each_or_none { |x, n| r << x unless (n.nil? ? yield : yield(x)) }; r; end
  def find(ifnone = nil, &b)
    return to_enum(:find, ifnone) unless b
    # a lambda gets several yielded values one by one, unlike in most other methods
    return each { |*x| return x.size < 2 ? x[0] : x if yield(*x) } && ifnone&.call if b.lambda? && (b.arity > 1 || b.arity < -2)
    __each_or_none { |x, n| return x if (n.nil? ? yield : yield(x)) }
    ifnone&.call
  end
  def detect(ifnone = nil, &b); b ? find(ifnone, &b) : to_enum(:detect, ifnone); end
  def find_index(v = (none = true; nil))
    return to_enum(:find_index) if none && !block_given?
    Primitive.warn "given block not used" if !none && block_given?
    i = 0
    return each { |*x| return i if yield(*x); i += 1 } && nil if none
    own = Primitive.own_equal?(v)
    __each1 { |x| return i if x == v || own && Primitive.same(x, v); i += 1 }
    nil
  end
  def each_with_index(*a); return to_enum(:each_with_index, *a) { __esize } unless block_given?; i = 0; each(*a) { |*x| yield((x.size > 1 ? x : x[0]), i); i += 1 }; self; end
  def each_with_object(o); return to_enum(:each_with_object, o) { __esize } unless block_given?; __each1 { |x| yield x, o }; o; end
  Primitive.for_caller self, def each_entry(*a); return to_enum(:each_entry, *a) { __esize } unless block_given?; __each_or_none(*a) { |x, n| n.nil? ? yield : yield(x) }; self; end
  def reverse_each(*a); return to_enum(:reverse_each, *a) { __esize } unless block_given?; __to_a(*a).reverse_each { |x| yield x }; self; end
  Primitive.for_caller self, def inject(init = (none = true; nil), op = (noop = true; nil), &b)
    raise ArgumentError, "wrong number of arguments (given 0, expected 1..2)" if none && !b
    Primitive.warn "given block not used" if !noop && b && $VERBOSE
    if noop && !b && !none then op = init; init = nil; none = true; noop = false end
    op = Primitive.name(op) unless noop
    acc = init
    first = none
    if noop
      __each1 { |x| if first then acc = x; first = false else acc = b.call(acc, x) end }
    elsif Array === self && !(all = __fold(op, none, init)).nil?
      return all if all
      # in one go, without a line for each in backtraces
      __each_element { |x| if first then acc = x; first = false else acc = acc.__send_public(op, x) end }
    else
      __each1 { |x| if first then acc = x; first = false else acc = acc.__send_public(op, x) end }
    end
    acc
  end
  Primitive.for_caller self, def reduce(*a, &b); inject(*a, &b); end
  def sum(init = 0)
    return __to_a.__sum_of_each(init) unless block_given?
    r = Primitive.summing(init, true)
    __each1 { |x| r.__add(yield(x)) }
    r.__result
  end
  def count(v = (none = true; nil)); Primitive.warn "given block not used" if !none && block_given?; n = 0; if !none then own = Primitive.own_equal?(v); __each1 { |x| n += 1 if x == v || own && Primitive.same(x, v) } elsif block_given? then each { |*x| n += 1 if yield(*x) } else each { n += 1 } end; n; end
  Primitive.for_caller self, def all?(p = (none = true; nil)); Primitive.warn "given block not used" if !none && block_given?; each { |*x| return false unless !none ? p === (x.size > 1 ? x : x[0]) : block_given? ? yield(*x) : (x.size > 1 ? x : x[0]) }; true; end
  Primitive.for_caller self, def any?(p = (none = true; nil)); Primitive.warn "given block not used" if !none && block_given?; each { |*x| return true if !none ? p === (x.size > 1 ? x : x[0]) : block_given? ? yield(*x) : (x.size > 1 ? x : x[0]) }; false; end
  Primitive.for_caller self, def none?(p = (none = true; nil)); Primitive.warn "given block not used" if !none && block_given?; each { |*x| return false if !none ? p === (x.size > 1 ? x : x[0]) : block_given? ? yield(*x) : (x.size > 1 ? x : x[0]) }; true; end
  Primitive.for_caller self, def one?(p = (none = true; nil)); Primitive.warn "given block not used" if !none && block_given?; n = 0; each { |*x| if !none ? p === (x.size > 1 ? x : x[0]) : block_given? ? yield(*x) : (x.size > 1 ? x : x[0]) then n += 1; return false if n > 1 end }; n == 1; end
  Primitive.for_caller self, def include?(v); own = Primitive.own_equal?(v); __each1 { |x| return true if x == v || own && Primitive.same(x, v) }; false; end
  Primitive.for_caller self, def member?(v); own = Primitive.own_equal?(v); __each1 { |x| return true if x == v || own && Primitive.same(x, v) }; false; end
  Primitive.for_caller self, def first(n = (none = true; nil))
    # not is_a?, which a class on BasicObject lacks
    if Enumerator::Lazy === self
      # it stops by itself, which is much faster than a break out of the blocks of all its steps
      a = take(none ? 1 : n).__to_a
      return none ? a[0] : a
    end
    if none
      __each1 { |x| return x }
      return nil
    end
    take(n)
  end
  Primitive.for_caller self, def take(n)
    n = Primitive.long(n)
    raise ArgumentError, "attempt to take negative size" if n < 0
    r = []
    return r if n == 0
    __each1 { |x| r << x; break if r.size >= n }
    r
  end
  def take_while; return to_enum(:take_while) unless block_given?; r = []; __each_or_none { |x, n| return r unless (true.equal?(n) ? yield(*x) : n.nil? ? yield : yield(x)); r << x }; r; end
  def drop(n); n = Primitive.int(n); raise ArgumentError, "attempt to drop negative size" if n < 0; __to_a.drop(n); end
  def drop_while; return to_enum(:drop_while) unless block_given?; r = []; d = true; __each_or_none { |x, n| d = false if d && !(n.nil? ? yield : yield(x)); r << x unless d }; r; end
  def group_by; return to_enum(:group_by) { __esize } unless block_given?; h = {}; __each_or_none { |x, n| k = (n.nil? ? yield : yield(x)); (h[k] ||= []) << x }; h; end
  def partition; return to_enum(:partition) { __esize } unless block_given?; a = []; b = []; __each_or_none { |x, n| (n.nil? ? yield : yield(x)) ? a << x : b << x }; [a, b]; end
  def min(n = nil, &b); return __to_a.__minmax(-1) if n.nil? && !b; !n.nil? && (n = __extreme_count(n)) == 0 ? [] : __to_a.min(n, &b); end
  def max(n = nil, &b); return __to_a.__minmax(1) if n.nil? && !b; !n.nil? && (n = __extreme_count(n)) == 0 ? [] : __to_a.max(n, &b); end
  def __extreme_count(n)
    n = Primitive.long(n)
    n < 0 ? raise(ArgumentError, "negative size (#{n})") : n
  end
  def minmax(&b)
    return __to_a.__minmax(3) unless b
    # two at a time, and only the lower one with the lowest and the higher one with the highest, as in CRuby
    low = high = last = nil
    none = true
    waiting = false
    __each1 do |x|
      if waiting
        n = Primitive.cmp(b.call(last, x), last, x)
        if n < 0 then x, last = last, x elsif n == 0 then x = last end
        # now x is the lower one and last the higher one
        low = x if none || Primitive.cmp(b.call(x, low), x, low) < 0
        high = last if none || Primitive.cmp(b.call(last, high), last, high) > 0
        none = false
      else
        last = x
      end
      waiting = !waiting
    end
    if waiting
      low = last if none || Primitive.cmp(b.call(last, low), last, low) < 0
      high = last if none || Primitive.cmp(b.call(last, high), last, high) > 0
    end
    [low, high]
  end
  def min_by(n = nil); return to_enum(:min_by, *(n.nil? ? [] : [n])) { __esize } unless block_given?; return sort_by { |x| yield x }.first(n) if n; r = k = nil; f = true; __each_or_none { |x, n| v = (n.nil? ? yield : yield(x)); if f || Primitive.cmp(v <=> k, v, k) < 0 then r = x; k = v; f = false end }; r; end
  def max_by(n = nil); return to_enum(:max_by, *(n.nil? ? [] : [n])) { __esize } unless block_given?; return sort_by { |x| yield x }.reverse.first(n) if n; r = k = nil; f = true; __each_or_none { |x, n| v = (n.nil? ? yield : yield(x)); if f || Primitive.cmp(v <=> k, v, k) > 0 then r = x; k = v; f = false end }; r; end
  def minmax_by
    return to_enum(:minmax_by) { __esize } unless block_given?
    low = high = lowest = highest = last = key = nil
    none = true
    waiting = false
    __each_or_none do |x, n|
      v = n.nil? ? yield : yield(x)
      if waiting # as in minmax
        n = Primitive.cmp(key <=> v, key, v)
        if n < 0
          x, last = last, x
          v, key = key, v
        elsif n == 0
          x = last
          v = key
        end
        if none || Primitive.cmp(v <=> lowest, v, lowest) < 0 then low = x; lowest = v end
        if none || Primitive.cmp(key <=> highest, key, highest) > 0 then high = last; highest = key end
        none = false
      else
        last = x
        key = v
      end
      waiting = !waiting
    end
    if waiting
      low = last if none || Primitive.cmp(key <=> lowest, key, lowest) < 0
      high = last if none || Primitive.cmp(key <=> highest, key, highest) > 0
    end
    [low, high]
  end
  def sort(&b); __to_a.sort(&b); end
  def sort_by; return to_enum(:sort_by) { __esize } unless block_given?; a = []; k = []; __each_or_none { |x, n| a << x; k << (n.nil? ? yield : yield(x)) }; a.__sort_keys(k); end
  def uniq
    return __to_a.uniq unless block_given?
    seen = {}
    r = []
    each do |*x|
      k = yield(*x)
      next if seen.key?(k)
      seen[k] = true
      r << (x.size > 1 ? x : x[0])
    end
    r
  end
  def tally(h = nil)
    if h
      h = Primitive.hash(h)
      Primitive.check_frozen(h)
      __each1 { |x| n = h.fetch(x, 0); raise TypeError, "wrong argument type #{n.class} (expected Integer)" unless n.is_a?(Integer); h[x] = n + 1 }
      return h
    end
    h = {}
    __each1 { |x| h[x] = (h[x] || 0) + 1 }
    h
  end
  # Array#zip calls each of the others, this one makes an Enumerator
  def zip(*o, &b); __to_a.__zip(o.map { |x| Array.__zip_array(x) || x.__send__(:to_enum, :each) }, &b); end
  def each_slice(n)
    n = Primitive.int(n)
    raise ArgumentError, "invalid slice size" if n <= 0
    return to_enum(:each_slice, n) { (s = __esize) && (s + n - 1) / n } unless block_given?
    b = []
    __each1 { |x| b << x; if b.size == n then yield b; b = [] end }
    yield b unless b.empty?
    self
  end
  def each_cons(n)
    n = Primitive.int(n)
    raise ArgumentError, "invalid size" if n <= 0
    return to_enum(:each_cons, n) { (s = __esize) && (s < n ? 0 : s - n + 1) } unless block_given?
    b = []
    __each1 { |x| b = b.size == n ? b.drop(1) << x : b + [x]; yield b if b.size == n }
    self
  end
  def to_h(*a)
    h = {}
    each(*a) do |*x|
      x = block_given? ? yield(*x) : x.size > 1 ? x : x[0]
      a = Primitive.try_ary(x) or raise TypeError, "wrong element type #{x.class} (expected array)"
      raise ArgumentError, "element has wrong array length (expected 2, was #{a.size})" unless a.size == 2
      h[a[0]] = a[1]
    end
    h
  end
  def to_set(*a, &b)
    return Set.new(self, &b) if a.empty?
    warn("passing arguments to Enumerable#to_set is deprecated", uplevel: 0)
    a.shift.new(self, *a, &b)
  end
  def cycle(n = nil, &b)
    return to_enum(:cycle, n) { s = __esize; s.nil? ? nil : s == 0 ? 0 : n.nil? ? Float::INFINITY : (n = Primitive.int(n); n <= 0 ? 0 : s * n) } unless b
    n = Primitive.int(n) unless n.nil?
    return nil if n && n <= 0
    a = []
    __each1 { |x| a << x; yield x }
    n ? a.cycle(n - 1, &b) : a.cycle(&b)
    nil
  end
  def lazy; Enumerator::Lazy.__of(self); end
  def compact; __to_a.compact; end
  Primitive.for_caller self, def grep(p); m = $~; r = []; __each1 { |x| r << (block_given? ? yield(x) : x) if p === x }; $~ = m unless block_given?; r; end
  Primitive.for_caller self, def grep_v(p); m = $~; r = []; __each1 { |x| r << (block_given? ? yield(x) : x) unless p === x }; $~ = m unless block_given?; r; end
  def chunk_while(&b); raise ArgumentError, "tried to create Proc object without a block" unless b; slice_when { |x, y| !b.call(x, y) }; end
  def slice_when(&b)
    raise ArgumentError, "wrong number of arguments (given 0, expected 1)" unless b
    e = self
    Enumerator.new { |y| c = nil; e.__each1 { |x| if c.nil? then c = [x] elsif b.call(c.last, x) then y << c; c = [x] else c << x end }; y << c if c }
  end
  def slice_before(p = (none = true; nil), &b)
    raise ArgumentError, none ? "wrong number of arguments (given 0, expected 1)" : "wrong number of arguments (given 1, expected 0)" if !none != !b
    e = self
    Enumerator.new { |y| c = nil; e.__each1 { |x| split = none ? b.call(x) : p === x; if c.nil? then c = [x] elsif split then y << c; c = [x] else c << x end }; y << c if c }
  end
  def slice_after(p = (none = true; nil), &b)
    raise ArgumentError, none ? "wrong number of arguments (given 0, expected 1)" : "both pattern and block are given" if !none != !b
    e = self
    Enumerator.new { |y| c = []; e.__each1 { |x| c << x; if none ? b.call(x) : p === x then y << c; c = [] end }; y << c unless c.empty? }
  end
  def chunk(&b)
    return to_enum(:chunk) { __esize } unless b
    e = self
    Enumerator.new do |y|
      key = nil
      c = nil
      e.__each1 do |x|
        k = b.call(x)
        if k.nil? || k == :_separator
          y << [key, c] if c
          c = nil
        elsif k == :_alone
          y << [key, c] if c
          y << [k, [x]]
          c = nil
        elsif k.is_a?(Symbol) && k.to_s.start_with?("_")
          raise RuntimeError, "symbols beginning with an underscore are reserved"
        elsif c && key == k
          c << x
        else
          y << [key, c] if c
          key = k
          c = [x]
        end
      end
      y << [key, c] if c
    end
  end
end
class Array
  # Another thread may remove elements while a block runs. So after `while i < size`, self[i] is nil if there is no longer an element
  # or if it is nil, and __at tells which: Primitive.absent? is for what it returns then.
  def initialize(size = (none = true; nil), val = (noval = true; nil))
    if none
      Primitive.warn "given block not used" if $VERBOSE && block_given?
      return __init
    end
    return(noval ? __init(size) : __init(size, val)) unless block_given? && !size.is_a?(Array) && (size.is_a?(Integer) || !size.respond_to?(:to_ary))
    Primitive.warn "block supersedes default value argument" unless noval
    n = __size(size)
    __init
    i = 0
    while i < n
      self[i] = yield(i)
      i += 1
    end
    self
  end
  def each
    return to_enum(:each) { size } unless block_given?
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      yield x
      i += 1
    end
    self
  end
  def __to_a; __own_each? ? to_a : super; end
  # each for this file
  def __each_element
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      yield x
      i += 1
    end
  end
  def each_index
    return to_enum(:each_index) { size } unless block_given?
    i = 0
    while i < size
      yield i
      i += 1
    end
    self
  end
  def reverse_each
    return to_enum(:reverse_each) { size } unless block_given?
    i = size - 1
    while i >= 0
      i = size - 1 if i >= size
      break if i < 0
      x = self[i]
      next if !x && (x = __at(i)) && Primitive.absent?(x)
      yield x
      i -= 1
    end
    self
  end
  def cycle(n = nil)
    return to_enum(:cycle, n) { n.nil? ? (empty? ? 0 : Float::INFINITY) : (n = Primitive.int(n); n <= 0 ? 0 : size * n) } unless block_given?
    if n.nil?
      until empty?
        i = 0
        while i < size
          x = self[i]
          break if !x && (x = __at(i)) && Primitive.absent?(x)
          yield x
          i += 1
        end
      end
    else
      n = Primitive.int(n)
      while n > 0
        i = 0
        while i < size
          x = self[i]
          break if !x && (x = __at(i)) && Primitive.absent?(x)
          yield x
          i += 1
        end
        n -= 1
      end
    end
    nil
  end
  def map
    return to_enum(:map) { size } unless block_given?
    r = []
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r << yield(x)
      i += 1
    end
    r
  end
  def collect(&b); b ? map(&b) : to_enum(:collect) { size }; end
  def map!
    return to_enum(:map!) { size } unless block_given?
    Primitive.check_frozen(self)
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      self[i] = yield(x)
      i += 1
    end
    self
  end
  def collect!(&b); b ? map!(&b) : to_enum(:collect!) { size }; end
  def select
    return to_enum(:select) { size } unless block_given?
    r = []
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r << x if yield(x)
      i += 1
    end
    r
  end
  def filter(&b); b ? select(&b) : to_enum(:filter) { size }; end
  def reject
    return to_enum(:reject) { size } unless block_given?
    r = []
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r << x unless yield(x)
      i += 1
    end
    r
  end
  # keeps the elements the block accepts; what has been decided stays decided if the block breaks or raises
  def __keep
    Primitive.check_frozen(self)
    i = j = 0
    begin
      while i < size
        x = self[i]
        break if !x && (x = __at(i)) && Primitive.absent?(x)
        keep = yield(x)
        i += 1
        if keep
          self[j] = x if j != i - 1
          j += 1
        end
      end
    ensure
      __cut(j, i - j) if i != j
    end
    i == j ? nil : self
  end
  def select!; return to_enum(:select!) { size } unless block_given?; __keep { |x| yield x }; end
  def filter!; return to_enum(:filter!) { size } unless block_given?; __keep { |x| yield x }; end
  def keep_if; return to_enum(:keep_if) { size } unless block_given?; __keep { |x| yield x }; self; end
  def reject!; return to_enum(:reject!) { size } unless block_given?; __keep { |x| !yield(x) }; end
  def delete_if; return to_enum(:delete_if) { size } unless block_given?; __keep { |x| !yield(x) }; self; end
  def delete(v)
    found = __delete(v)
    if found == false
      found = nil
      i = 0
      while i < size
        x = self[i]
        break if !x && (x = __at(i)) && Primitive.absent?(x)
        if x == v
          Primitive.check_frozen(self) unless found
          found = [x] if __delete_same(i, x)
        else
          i += 1
        end
      end
    end
    return found[0] if found
    block_given? ? yield(v) : nil
  end
  def sort(&b); b ? __sortb(&b) : __sort; end
  def sort!(&b); Primitive.check_frozen(self); b ? replace(sort(&b)) : __sort!; end
  def sort_by
    return to_enum(:sort_by) { size } unless block_given?
    return super { |x| yield x } unless __own_each?
    # the block may change the Array, and so may other threads
    all = []
    keys = []
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      all << x
      keys << yield(x)
      i += 1
    end
    all.__sort_keys(keys)
  end
  def sort_by!; return to_enum(:sort_by!) { size } unless block_given?; Primitive.check_frozen(self); replace(sort_by { |x| yield x }); end
  def uniq
    return __uniq unless block_given?
    seen = {}
    __each_element { |x| k = yield(x); seen[k] = x unless seen.key?(k) }
    seen.values
  end
  def uniq!(&b); Primitive.check_frozen(self); return __uniq! unless b; r = uniq(&b); return nil if r.size == size; replace(r); end
  def find_index(v = (none = true; nil))
    unless none
      Primitive.warn "given block not used" if block_given?
      return __index(v)
    end
    return to_enum(:find_index) unless block_given?
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      return i if yield(x)
      i += 1
    end
    nil
  end
  def index(*a, &b); a.empty? && !b ? to_enum(:index) : find_index(*a, &b); end
  def rindex(v = (none = true; nil))
    unless none
      Primitive.warn "given block not used" if block_given?
      return __rindex(v)
    end
    return to_enum(:rindex) unless block_given?
    i = size - 1
    while i >= 0
      return i if yield(self[i])
      i = size if i > size
      i -= 1
    end
    nil
  end
  def find(ifnone = nil)
    return to_enum(:find, ifnone) unless block_given?
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      return x if yield(x)
      i += 1
    end
    ifnone&.call
  end
  def detect(ifnone = nil, &b); b ? find(ifnone, &b) : to_enum(:detect, ifnone); end
  def rfind(ifnone = nil)
    return to_enum(:rfind, ifnone) unless block_given?
    i = size - 1
    while i >= 0
      i = size - 1 if i >= size
      break if i < 0
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      return x if yield(x)
      i -= 1
    end
    ifnone&.call
  end
  def count(v = (none = true; nil))
    unless none
      Primitive.warn "given block not used" if block_given?
      return __count(v)
    end
    return size unless block_given?
    n = 0
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      n += 1 if yield(x)
      i += 1
    end
    n
  end
  def fill(*a)
    Primitive.check_frozen(self)
    if block_given?
      raise ArgumentError, "wrong number of arguments (given #{a.size}, expected 0..2)" if a.size > 2
    else
      raise ArgumentError, "wrong number of arguments (given #{a.size}, expected 1..3)" if a.empty? || a.size > 3
      v = a.shift
    end
    from, len = a
    if from.is_a?(Range)
      raise TypeError, "no implicit conversion of Range into Integer" if len
      r = from
      from = r.begin.nil? ? 0 : Primitive.int(r.begin)
      from += size if from < 0
      raise RangeError, "#{r.inspect} out of range" if from < 0
      to = r.end.nil? ? size : Primitive.int(r.end)
      to += size if to < 0
      to += 1 unless r.end.nil? || r.exclude_end?
      to = from if to < from
    else
      from = from.nil? ? 0 : Primitive.int(from)
      from += size if from < 0
      from = 0 if from < 0
      if len.nil?
        to = size
        return self if to < from
      else
        len = Primitive.int(len)
        return self if len < 0
        raise ArgumentError, "argument too big" if len > 1 << 59
        to = from + len
      end
    end
    raise ArgumentError, "argument too big" if to > size && to > 1 << 28
    self[to - 1] = nil if to > size && (to == from || block_given?)
    return __fill(from, to, v) unless block_given?
    i = from
    while i < to
      v = yield(i)
      break if i >= size
      self[i] = v
      i += 1
    end
    self
  end
  def fetch(i, d = (none = true; nil))
    n = i.is_a?(Integer) ? i : Primitive.int(i)
    Primitive.warn "block supersedes default value argument" if !none && block_given?
    x = self[n]
    return x if x || !Primitive.absent?(__at(n))
    return yield(i) if block_given?
    raise IndexError, "index #{n} outside of array bounds: #{-size}...#{size}" if none
    d
  end
  def fetch_values(*is, &b); is.map { |i| fetch(i, &b) }; end
  def product(*o)
    return __product(*o) unless block_given?
    o = o.map { |x| Primitive.ary(x) }
    __each_product(o, []) { |x| yield x }
    self
  end
  def __each_product(rest, pre, &b)
    __each_element { |x| rest.empty? ? b.call(pre + [x]) : rest[0].__each_product(rest[1..], pre + [x], &b) }
  end
  def self.__choose(n, k); return 0 if k < 0 || k > n; r = 1; k.times { |i| r = r * (n - i) / (i + 1) }; r; end
  def self.__arrange(n, k); return 0 if k < 0 || k > n; r = 1; k.times { |i| r *= n - i }; r; end
  def combination(k)
    k = Primitive.int(k)
    return to_enum(:combination, k) { Array.__choose(size, k) } unless block_given?
    (k < 0 || k > size ? [] : __comb(k)).__each_element { |x| yield x }
    self
  end
  def permutation(k = nil)
    return to_enum(:permutation, *(k.nil? ? [] : [k])) { Array.__arrange(size, k.nil? ? size : Primitive.int(k)) } unless block_given?
    k = k.nil? ? size : Primitive.int(k)
    (k < 0 || k > size ? [] : __perm(k)).__each_element { |x| yield x }
    self
  end
  def repeated_combination(k)
    k = Primitive.int(k)
    return to_enum(:repeated_combination, k) { k < 0 ? 0 : k == 0 ? 1 : empty? ? 0 : Array.__choose(size + k - 1, k) } unless block_given?
    __rcomb(k).__each_element { |x| yield x } if k >= 0
    self
  end
  def repeated_permutation(k)
    k = Primitive.int(k)
    return to_enum(:repeated_permutation, k) { k < 0 ? 0 : size**k } unless block_given?
    __rperm(k).__each_element { |x| yield x } if k >= 0
    self
  end
  def __bsearch
    lo = 0
    hi = size
    hit = nil
    while lo < hi
      m = lo + (hi - lo) / 2
      r = yield(self[m])
      if r == true
        hit = m
        hi = m
      elsif r == false || r.nil?
        lo = m + 1
      elsif r.is_a?(Numeric)
        return m if r == 0
        r < 0 ? hi = m : lo = m + 1
      else
        raise TypeError, "wrong argument type #{r.class} (must be numeric, true, false or nil)"
      end
    end
    hit
  end
  def bsearch; return to_enum(:bsearch) unless block_given?; i = __bsearch { |x| yield x }; i && self[i]; end
  def bsearch_index; return to_enum(:bsearch_index) unless block_given?; __bsearch { |x| yield x }; end
  def zip(*o, &b); __zip(o.map { |x| Array.__zip_array(x) || __first_of(x, size) }, &b); end
  def __zip(o)
    i = -1
    r = map { |x| i += 1; [x, *o.map { |y| y.is_a?(Array) ? y[i] : begin; y.next; rescue StopIteration; nil; end }] }
    return r unless block_given?
    r.__each_element { |x| yield x }
    nil
  end
  # nil if it only has each
  def self.__zip_array(x)
    return x if x.is_a?(Array)
    return Primitive.ary(x) if x.respond_to?(:to_ary)
    raise TypeError, "wrong argument type #{x.class} (must respond to :each)" unless x.respond_to?(:each)
  end
  def __first_of(from, n)
    r = []
    return r if n == 0
    from.each { |*x| r << (x.size > 1 ? x : x[0]); break if r.size >= n }
    r
  end
  def take_while
    return to_enum(:take_while) unless block_given?
    i = 0
    __each_element { |x| break unless yield(x); i += 1 }
    self[0, i]
  end
  def drop_while
    return to_enum(:drop_while) unless block_given?
    i = 0
    __each_element { |x| break unless yield(x); i += 1 }
    self[i..] || []
  end
  def min(n = nil, &b)
    return(b ? sort(&b) : sort).first(__extreme_count(n)) unless n.nil?
    return __minmax(-2) unless b
    r = nil
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r = x if i == 0 || Primitive.cmp(yield(x, r), x, r) < 0
      i += 1
    end
    r
  end
  def max(n = nil, &b)
    return(b ? sort(&b) : sort).reverse.first(__extreme_count(n)) unless n.nil?
    return __minmax(2) unless b
    r = nil
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r = x if i == 0 || Primitive.cmp(yield(x, r), x, r) > 0
      i += 1
    end
    r
  end
  def minmax(&b); b ? super : (a = __settled; high = a.__minmax(2); [a.__minmax(-2), high]); end
  def sum(init = 0)
    return __sum(init) unless block_given?
    r = Primitive.summing(init, false)
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      r.__add(yield(x))
      i += 1
    end
    r.__result
  end
  Primitive.for_caller self, def any?(p = (none = true; nil))
    Primitive.warn "given block not used" if !none && block_given? && !empty?
    return __true(true, 1) > 0 if none && !block_given?
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      return true if none ? yield(x) : p === x
      i += 1
    end
    false
  end
  Primitive.for_caller self, def all?(p = (none = true; nil))
    Primitive.warn "given block not used" if !none && block_given? && !empty?
    return __true(false, 1) == 0 if none && !block_given?
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      return false unless none ? yield(x) : p === x
      i += 1
    end
    true
  end
  Primitive.for_caller self, def none?(*a, &b); !any?(*a, &b); end
  Primitive.for_caller self, def one?(p = (none = true; nil))
    Primitive.warn "given block not used" if !none && block_given? && !empty?
    return __true(true, 2) == 1 if none && !block_given?
    n = 0
    i = 0
    while i < size
      x = self[i]
      break if !x && (x = __at(i)) && Primitive.absent?(x)
      n += 1 if none ? yield(x) : p === x
      return false if n > 1
      i += 1
    end
    n == 1
  end
  def to_h
    h = {}
    all = block_given? ? self : __settled
    i = 0
    while i < all.size
      x = all[i]
      break if !x && (x = all.__at(i)) && Primitive.absent?(x)
      x = yield(x) if block_given?
      a = Primitive.try_ary(x) or raise TypeError, "wrong element type #{x.class} at #{i} (expected array)"
      raise ArgumentError, "wrong array length at #{i} (expected 2, was #{a.size})" unless a.size == 2
      h[a[0]] = a[1]
      i += 1
    end
    h
  end
  def freeze; super; end
  def shuffle(random: nil); dup.to_a.shuffle!(random: random); end
  # draws the same numbers in the same order as CRuby, so a seed gives the same sample
  def sample(n = (none = true; nil), random: nil)
    len = size
    if none
      return if len == 0
      i = Primitive.random(random, len)
      return self[i] || ((a = __pick(i)) ? a[0] : sample(random: random)) # another thread may have removed it
    end
    n = Primitive.int(n)
    raise ArgumentError, "negative sample number" if n < 0
    n = len if n > len
    if n == 0
      []
    elsif n == 1
      __pick(Primitive.random(random, len)) || sample(n, random: random)
    elsif n == 2
      i = Primitive.random(random, len)
      j = Primitive.random(random, len - 1)
      j += 1 if j >= i
      __pick(i, j) || sample(n, random: random)
    elsif n <= 10
      picked = []
      sorted = []
      while picked.size < n
        k = Primitive.random(random, len - picked.size)
        at = 0
        while at < sorted.size && k >= sorted[at]
          k += 1
          at += 1
        end
        sorted.insert(at, k)
        picked << k
      end
      __pick(*picked) || sample(n, random: random)
    else
      a = Array.new(self)
      return sample(n, random: random) if a.size != len
      i = 0
      while i < n
        j = Primitive.random(random, len - i) + i
        a[i], a[j] = a[j], a[i]
        i += 1
      end
      a[0, n]
    end
  end
  def __aref_seq(s)
    r = Primitive.slice_steps(self, s.begin, s.end, s.step, s.exclude_end?)
    raise RangeError, "#{s.inspect} out of range" if r == false
    r
  end
end
class Hash
  # Methods that share their work do it in one whose name starts with two underscores, so that a subclass can define one of them in
  # terms of the other.
  #
  # Blocks see an entry as one [key, value] array, or as two values from the methods that yield two. A block that takes two
  # parameters cannot tell the difference, so it is spared the array. A block may delete the entry: read it before the yield.
  def each(&b); b ? __each_pair(&b) : to_enum(:each) { size }; end
  def each_pair(&b); b ? __each_pair(&b) : to_enum(:each_pair) { size }; end
  def __each_pair(&b)
    __lock
    begin
      i = -1
      if b.arity > 1 && !b.lambda?
        while i = __next(i)
          yield __k(i), __v(i)
        end
      else
        while i = __next(i)
          yield __pair(i)
        end
      end
    ensure
      __unlock
    end
    self
  end
  # yields the index of every entry
  def __each
    __lock
    begin
      i = -1
      while i = __next(i)
        yield i
      end
    ensure
      __unlock
    end
    self
  end
  def each_key; return to_enum(:each_key) { size } unless block_given?; __each { |i| yield __k(i) }; end
  def each_value; return to_enum(:each_value) { size } unless block_given?; __each { |i| yield __v(i) }; end
  # From here to partition, Enumerable has the same methods. These are faster, but do not see an each that a subclass overrides
  def map(&b); b ? __map(&b) : to_enum(:map) { size }; end
  def collect(&b); b ? __map(&b) : to_enum(:collect) { size }; end
  def __map(&b)
    r = []
    unless __own_each?
      each { |*x| r << yield(*x) }
      return r
    end
    __lock
    begin
      i = -1
      if b.arity > 1
        while i = __next(i)
          r << yield(__k(i), __v(i))
        end
      else
        while i = __next(i)
          r << yield(__pair(i))
        end
      end
    ensure
      __unlock
    end
    r
  end
  def __to_a; __own_each? ? to_a : super; end
  def sum(init = 0, &b)
    return super unless b && !b.lambda? && __own_each?
    r = Primitive.summing(init, true)
    __lock
    begin
      i = -1
      if b.arity > 1
        while i = __next(i)
          r.__add(yield(__k(i), __v(i)))
        end
      else
        while i = __next(i)
          r.__add(yield(__pair(i)))
        end
      end
    ensure
      __unlock
    end
    r.__result
  end
  def find(ifnone = nil, &b)
    return to_enum(:find, ifnone) unless b
    return super unless __own_each?
    if b.arity > 1
      __each { |i| k = __k(i); v = __v(i); return [k, v] if yield(k, v) }
    else
      __each { |i| x = __pair(i); return x if yield(x) }
    end
    ifnone&.call
  end
  def count(v = (none = true; nil), &b)
    return super(v) unless none
    return super(&b) unless __own_each?
    return __size unless b
    n = 0
    if b.arity > 1 && !b.lambda?
      __each { |i| n += 1 if yield(__k(i), __v(i)) }
    else
      __each { |i| n += 1 if yield(__pair(i)) }
    end
    n
  end
  def partition
    return to_enum(:partition) { size } unless block_given?
    return super { |x| yield x } unless __own_each?
    a = []
    b = []
    __each { |i| x = __pair(i); yield(x) ? a << x : b << x }
    [a, b]
  end
  Primitive.for_caller self, def any?(p = (none = true; nil), &b)
    if !none
      Primitive.warn "given block not used" if b && !empty?
      __each { |i| return true if p === __pair(i) }
    elsif !b
      return __size > 0
    elsif b.arity > 1 && !b.lambda?
      __each { |i| return true if yield(__k(i), __v(i)) }
    else
      __each { |i| return true if yield(__pair(i)) }
    end
    false
  end
  def select(&b); b ? __select(&b) : to_enum(:select) { size }; end
  def filter(&b); b ? __select(&b) : to_enum(:filter) { size }; end
  def __select; h = __like; c = __copy; c.__each { |i| h.__add(c, i, c.__v(i)) if yield(c.__k(i), c.__v(i)) }; h; end
  def reject; return to_enum(:reject) { size } unless block_given?; h = __like; c = __copy; c.__each { |i| h.__add(c, i, c.__v(i)) unless yield(c.__k(i), c.__v(i)) }; h; end
  # deletes the entries for which the block is not as wanted, and tells if there were any
  def __retain(wanted)
    Primitive.check_frozen(self)
    n = __size
    if wanted
      __each { |i| __del_at(i) unless yield(__k(i), __v(i)) }
    else
      __each { |i| __del_at(i) if yield(__k(i), __v(i)) }
    end
    n != __size
  end
  def select!(&b); return to_enum(:select!) { size } unless b; __retain(true, &b) ? self : nil; end
  def filter!(&b); return to_enum(:filter!) { size } unless b; __retain(true, &b) ? self : nil; end
  def keep_if(&b); return to_enum(:keep_if) { size } unless b; __retain(true, &b); self; end
  def reject!(&b); return to_enum(:reject!) { size } unless b; __retain(false, &b) ? self : nil; end
  def delete_if(&b); return to_enum(:delete_if) { size } unless b; __retain(false, &b); self; end
  def delete(k)
    Primitive.check_frozen(self)
    return __del(k) unless block_given?
    none = []
    v = __take(k, none)
    v.equal?(none) ? yield(k) : v
  end
  def fetch_values(*ks); ks.map { |k| v = __get(k, ks); !v.equal?(ks) ? v : block_given? ? yield(k) : __missing(k) }; end
  def merge(*os, &b); dup.__merge(os, &b); end
  def update(*os, &b); __merge(os, &b); end
  def merge!(*os, &b); __merge(os, &b); end
  def __merge(os)
    Primitive.check_frozen(self)
    os.__each_element do |o|
      next __update(o) unless block_given?
      o = Primitive.hash(o)
      o.__each { |i| k = o.__k(i); v = o.__v(i); w = __get(k, os); __store(k, w.equal?(os) ? v : yield(k, w, v)) }
    end
    self
  end
  def transform_values; return to_enum(:transform_values) { size } unless block_given?; h = __copy; h.__each { |i| h.__set_at(i, yield(h.__v(i))) }; end
  def transform_values!
    return to_enum(:transform_values!) { size } unless block_given?
    Primitive.check_frozen(self)
    __each { |i| __set_at(i, yield(__v(i))) }
  end
  def transform_keys(map = (none = true; nil))
    return to_enum(:transform_keys) { size } if none && !block_given?
    map = Primitive.hash(map) unless none
    h = {}
    __each { |i| k = __k(i); v = __v(i); n = map ? map.__get(k, h) : h; h[!n.equal?(h) ? n : block_given? ? yield(k) : k] = v }
    h
  end
  def transform_keys!(map = (none = true; nil))
    return to_enum(:transform_keys!) { size } if none && !block_given?
    map = Primitive.hash(map) unless none
    Primitive.check_frozen(self)
    done = __like
    old = __copy
    old.__each do |i|
      k = old.__k(i)
      n = map ? map.__get(k, done) : done
      n = block_given? ? yield(k) : k if n.equal?(done)
      __del(k) unless done.key?(k)
      __store(n, old.__v(i))
      done[n] = true
    end
    self
  end
  def to_h
    return __to_h unless block_given?
    h = {}
    __each do |i|
      x = yield(__k(i), __v(i))
      a = Primitive.try_ary(x) or raise TypeError, "wrong element type #{x.class} (expected array)"
      raise ArgumentError, "element has wrong array length (expected 2, was #{a.size})" unless a.size == 2
      h[a[0]] = a[1]
    end
    h
  end
  def to_proc; h = self; ->(k) { h[k] }; end
  def freeze; super; end
  Primitive.same_methods(self, :each, :each_pair)
  Primitive.same_methods(self, :select, :filter)
  Primitive.same_methods(self, :select!, :filter!)
  Primitive.same_methods(self, :update, :merge!)
end
class Range
  def to_s; "#{self.begin}#{exclude_end? ? "..." : ".."}#{self.end}"; end
  def __include_element?(v)
    if String === self.begin && String === self.end
      v = Primitive.try_str(v)
      self.begin.upto(self.end, exclude_end?) { |x| return true if x == v }
    else
      each { |x| return true if x == v }
    end
    false
  end
  def overlap?(o)
    raise TypeError, "wrong argument type #{o.class} (expected Range)" unless Range === o
    a, b, x, y = self.begin, self.end, o.begin, o.end
    return false if Range.__empty?(a, y, o.exclude_end?) || Range.__empty?(x, b, exclude_end?)
    if !a.nil? && !x.nil?
      c = a <=> x
      return false if c.nil?
      return true if Primitive.cmp(c, a, x) == 0
    elsif a.nil? && x.nil? && !b.nil? && !y.nil?
      return !(b <=> y).nil?
    end
    !Range.__empty?(a, b, exclude_end?) && !Range.__empty?(x, y, o.exclude_end?)
  end
  def self.__empty?(from, to, without_end)
    return false if from.nil? || to.nil?
    c = from <=> to
    c.nil? || (c = Primitive.cmp(c, from, to)) > 0 || c == 0 && without_end
  end
  # -1, 0, 1, or 2 if they cannot be compared
  def self.__order(a, b); c = a <=> b; c.nil? ? 2 : Primitive.cmp(c, a, b); end
  # The order in which the numbers are tried is that of CRuby
  def bsearch(&b)
    from, to = self.begin, self.end
    if from.is_a?(Float) || to.is_a?(Float)
      return to_enum(:bsearch) unless block_given?
      # Floats have the same order as their bits, apart from the sign
      low = Float(from.nil? ? -Float::INFINITY : from).__place
      high = Float(to.nil? ? Float::INFINITY : to).__place
      return Range.__bsearch_float(low, high, exclude_end?, &b)
    end
    unless (from.is_a?(Integer) || from.nil?) && (to.is_a?(Integer) || to.nil?) && !(from.nil? && to.nil?)
      raise TypeError, "can't do binary search for #{from.class}"
    end
    return to_enum(:bsearch) unless block_given?
    without_end = exclude_end?
    step = 1
    if to.nil?
      without_end = false
      while true
        to = from + step
        s = Range.__side(yield(to))
        return to if s == 0
        break if s < 0
        step *= 2
        from = to
      end
    elsif from.nil?
      without_end = false
      while true
        from = to - step
        s = Range.__side(yield(from))
        return from if s == 0
        break if s > 0
        step *= 2
        to = from
      end
    end
    Range.__bsearch(from, to, without_end, Primitive.fixnum?(from) && Primitive.fixnum?(to), &b)
  end
  # 1: look further up, -1: this one will do, or one further down, 0: found, -2: too high
  def self.__side(r)
    case r
    when true then -1
    when false, nil then 1
    when Numeric then (c = Primitive.cmp(r <=> 0, r, 0)) == 0 ? 0 : c < 0 ? -2 : 1
    else raise TypeError, "wrong argument type #{r.class} (must be numeric, true, false or nil)"
    end
  end
  # The same as __bsearch with the places of Floats, which are the fixnums in their order
  def self.__bsearch_float(low, high, without_end)
    hit = nil
    high += 1 unless without_end
    low -= 1
    while (rest = high - low) > 1
      m = low + rest / 2 # low + high can have more than 64 bits, which is slow
      m += 1 if low < 0 && high >= 0 && rest.odd? && low + high < 0
      x = Float.__at(m)
      r = yield(x)
      if true.equal?(r)
        hit = x
        high = m
      elsif !r
        low = m
      else
        s = __side(r)
        return x if s == 0
        s == 1 ? low = m : high = m
      end
    end
    hit
  end
  # up: between a negative and a positive number, round the middle towards 0
  def self.__bsearch(low, high, without_end, up)
    hit = nil
    high += 1 unless without_end
    low -= 1
    while low + 1 < high
      sum = low + high
      m = sum / 2
      m += 1 if up && sum < 0 && sum.odd? && (low >= 0 || high >= 0)
      r = yield(m)
      if true.equal?(r)
        hit = high = m
      elsif !r
        low = m
      else
        s = __side(r)
        return m if s == 0
        s == 1 ? low = m : high = m
      end
    end
    hit
  end
  def each
    return to_enum(:each) { size } unless block_given?
    i = self.begin
    e = self.end
    raise TypeError, "can't iterate from #{i.class}" unless i.respond_to?(:succ)
    if e.nil?
      while true; yield i; i = i.succ; end
    elsif i.is_a?(Integer)
      if !e.is_a?(Float) || e.finite?
        e = e.floor
        e -= 1 if exclude_end? && e == self.end
      end
      while i <= e
        yield i
        i += 1
      end
    elsif i.is_a?(String)
      i.upto(e, exclude_end?) { |x| yield x }
    elsif i.is_a?(Symbol)
      i.to_s.upto(e.to_s, exclude_end?) { |x| yield x.to_sym }
    else
      until (order = i <=> e).nil? || order > 0 || order == 0 && exclude_end?
        yield i
        break if order == 0
        i = i.succ
      end
    end
    self
  end
  def reverse_each
    return to_enum(:reverse_each) { __reverse_size } unless block_given?
    from = self.begin
    i = self.end
    raise TypeError, "can't iterate from NilClass" if i.nil?
    return super unless i.is_a?(Integer) && (from.nil? || from.is_a?(Integer))
    i -= 1 if exclude_end?
    if from.nil?
      while true; yield i; i -= 1; end
    end
    while i >= from; yield i; i -= 1; end
    self
  end
  def __reverse_size
    from = self.begin
    to = self.end
    return Float::INFINITY if from.nil? && to.is_a?(Integer)
    raise TypeError, "can't iterate from #{to.class}" if from.nil? || to.nil? || (from.is_a?(Integer) ? !to.is_a?(Numeric) : !from.respond_to?(:succ))
    from.is_a?(Integer) ? from.__steps_to(to, 1, exclude_end?) : nil
  end
  def to_a
    raise RangeError, "cannot convert endless range to an array" if self.end.nil?
    __integers || super
  end
  def entries
    raise RangeError, "cannot convert endless range to an array" if self.end.nil?
    __integers || super
  end
  def __to_a(*a, **k); __integers || super; end
  def to_set(*a, &b)
    raise RangeError, "cannot convert endless range to a set" if self.end.nil?
    super
  end
  def __first(n)
    n = Primitive.long(n)
    raise ArgumentError, "negative array size (or size too big)" if n < 0
    r = []
    each { |x| break if r.size >= n; r << x }
    r
  end
  def first(n = (none = true; nil))
    raise RangeError, "cannot get the first element of beginless range" if self.begin.nil?
    none ? self.begin : __first(n)
  end
  def last(n = (none = true; nil))
    from = self.begin
    to = self.end
    raise RangeError, "cannot get the last element of endless range" if to.nil?
    return to if none
    return to_a.last(n) unless to.is_a?(Integer) && (from.nil? || from.is_a?(Integer)) && __own_each?
    to -= 1 if exclude_end?
    return [] if from && to < from
    n = Primitive.long(n)
    raise ArgumentError, "negative array size" if n < 0
    n = to - from + 1 if from && n > to - from
    Array.new(n) { |i| to - n + 1 + i }
  end
  def size
    from = self.begin
    to = self.end
    if from.is_a?(Integer)
      if to.is_a?(Integer)
        n = to - from
        n += 1 unless exclude_end?
        return n < 0 ? 0 : n
      end
      return Float::INFINITY if to.nil?
      return from.__steps_to(to, 1, exclude_end?) if to.is_a?(Numeric)
    end
    raise TypeError, "can't iterate from #{from.class}" unless from.respond_to?(:succ)
    nil
  end
  def count(*a, &b)
    return super unless a.empty? && !b
    return Float::INFINITY if self.begin.nil? || self.end.nil?
    self.begin.is_a?(Integer) && size || super
  end
  def min(n = (none = true; nil), &b)
    from = self.begin
    to = self.end
    return (exclude_end? ? from < to : from <= to) ? from : nil if none && !b && from.is_a?(Integer) && to.is_a?(Integer)
    raise RangeError, "cannot get the minimum of beginless range" if from.nil?
    if b
      raise RangeError, "cannot get the minimum of endless range with custom comparison method" if to.nil?
      return super
    end
    return first(n) unless none
    c = to.nil? ? -1 : Primitive.cmp(from <=> to, from, to)
    c > 0 || c == 0 && exclude_end? ? nil : from
  end
  def max(n = (none = true; nil), &b)
    from = self.begin
    to = self.end
    if none && !b && from.is_a?(Integer) && to.is_a?(Integer)
      to -= 1 if exclude_end?
      return from <= to ? to : nil
    end
    raise RangeError, "cannot get the maximum of endless range" if to.nil?
    if b || exclude_end? && !to.is_a?(Numeric)
      raise RangeError, "cannot get the maximum of beginless range with custom comparison method" if from.nil?
      return super
    end
    unless none
      n = Primitive.long(n)
      raise ArgumentError, "negative array size (or size too big)" if n < 0
      r = []
      reverse_each { |x| break if r.size >= n; r << x }
      return r
    end
    c = from.nil? ? -1 : Primitive.cmp(from <=> to, from, to)
    return nil if c > 0
    return to unless exclude_end?
    raise TypeError, "cannot exclude non Integer end value" unless to.is_a?(Integer)
    return nil if c == 0
    raise TypeError, "cannot exclude end value with non Integer begin value" unless from.nil? || from.is_a?(Integer)
    to - 1
  end
  def minmax(&b)
    return super if b
    high = __send__(:max)
    [__send__(:min), high]
  end
  def sum(i = 0)
    from = self.begin
    to = self.end
    return super unless !block_given? && from.is_a?(Integer) && to.is_a?(Integer) && !i.is_a?(Float)
    to -= 1 if exclude_end?
    return i if to < from
    n = (to - from + 1) * (to + from) / 2
    return i + n if i.is_a?(Integer)
    i, n = n.coerce(i)
    i + n
  end
  def step(n = (none = true; nil), &b)
    if block_given? && Primitive.fixnum?(n) && n != 0
      from = self.begin
      to = self.end
      if Primitive.fixnum?(from) && Primitive.fixnum?(to)
        to += n > 0 ? -1 : 1 if exclude_end?
        from.__integer_steps(to, n, &b)
        return self
      end
    end
    __step(:step, none ? [] : [n], &b)
  end
  def %(n, &b); __step(:%, [n], &b); end
  def __step(name, args, &b)
    raise ArgumentError, "wrong number of arguments (given #{args.size}, expected 0..1)" if args.size > 1
    from = self.begin
    to = self.end
    without_end = exclude_end?
    number = from.is_a?(Numeric)
    text = from.is_a?(Symbol) ? from.to_s : Primitive.try_str(from)
    if !args.empty?
      step = args[0]
    elsif number || text || from.nil? && to.is_a?(Numeric)
      step = 1
    else
      raise ArgumentError, "step is required for non-numeric ranges"
    end
    by_number = step.is_a?(Numeric)
    raise ArgumentError, "step can't be 0" if by_number && number && step == 0
    unless block_given?
      if by_number && (number && (to.nil? || to.is_a?(Numeric)) || from.nil? && to.is_a?(Numeric))
        return Enumerator::ArithmeticSequence.__of(self, name, args, {}, from, to, step, without_end)
      end
      raise ArgumentError, "#step for non-numeric beginless ranges is meaningless" if from.nil?
      return to_enum(name, *args)
    end
    raise ArgumentError, "#step iteration for beginless ranges is meaningless" if from.nil?
    x = from
    if from.is_a?(Integer) && step.is_a?(Integer) && (to.nil? || to.is_a?(Integer))
      if to.nil?
        while true; yield x; x += step; end
      elsif step < 0
        to += 1 if without_end
        while x >= to; yield x; x += step; end
      else
        to -= 1 if without_end
        while x <= to; yield x; x += step; end
      end
    elsif number && by_number && (from.is_a?(Float) || to.is_a?(Float) || step.is_a?(Float))
      from.__float_steps(to, step, without_end, &b)
    elsif text && Primitive.fixnum?(step)
      left = 1
      symbol = from.is_a?(Symbol)
      each = lambda do |s|
        left -= 1
        if left == 0
          left = step
          yield symbol ? s.to_sym : s
        end
      end
      if to.nil?
        while true; each.call(text); text = text.succ; end
      else
        text.upto(symbol ? to.to_s : to, without_end, &each)
      end
    elsif to.nil?
      while true; yield x; x += step; end
    elsif number && by_number && Range.__order(step, 0) < 0
      while (c = Range.__order(to, x)) < 0 || c == 0 && !without_end
        yield x
        break if c == 0
        x += step
      end
    elsif (way = Range.__order(from, to)) == 0
      yield x unless without_end
    elsif way == Range.__order(from, from + step)
      while (c = Range.__order(x, to)) == way || c == 0 && !without_end
        yield x
        break if c == 0
        x += step
      end
    end
    self
  end
end
class Regexp
  def self.try_convert(x)
    return x if Regexp === x
    return nil unless x.respond_to?(:to_regexp)
    r = x.to_regexp
    raise TypeError, "can't convert #{x.class} to Regexp (#{x.class}#to_regexp gives #{r.class})" unless r.nil? || Regexp === r
    r
  end
  Primitive.for_caller self, def match(s, pos = 0); m = __match(s, pos); return m unless m && block_given?; yield m; end
  Primitive.for_caller self, def ~; self =~ $_; end
end
class MatchData
  def match_length(n); match(n)&.length; end
  def named_captures(symbolize_names: false); __named_captures(symbolize_names); end
  alias deconstruct captures
  def deconstruct_keys(keys)
    all = __named_captures(true)
    return all if keys.nil?
    raise TypeError, "wrong argument type #{keys.class} (expected Array)" unless Array === keys
    h = {}
    return h if keys.size > all.size
    keys.each do |k|
      raise TypeError, "wrong argument type #{k.class} (expected Symbol)" unless Symbol === k
      return h unless all.key?(k)
      h[k] = all[k]
    end
    h
  end
end
class String
  Primitive.for_caller self, def match(r, pos = (none = true; 0))
    r = Primitive.pattern(r)
    m = none ? r.match(self) : r.match(self, pos)
    return m unless m && block_given?
    yield m
  end
  def __each_match(r)
    r = __rx(r)
    p = 0
    s = Primitive.settled(self)
    n = s.bytesize
    while p <= n
      m = s.__at(r, p)
      break unless m
      yield m
      p = m.__e > m.__b ? m.__e : m.__e + s.__clen(m.__e)
    end
  end
  # Changes a String as a whole while other threads can change it too: the block gets a copy to change, and maybe another one if somebody
  # was faster.
  def __change
    tries = 0
    while true
      s = Primitive.settled(self)
      o = String.new(s)
      r = yield o
      if o == s && o.encoding == s.encoding || Primitive.replace_settled(self, s, o)
        Primitive.keep(self, nil) if tries > 2
        return r
      end
      tries += 1
      Primitive.keep(self, tries) if tries > 2 # the others wait for some milliseconds, longer each time
    end
  end
  Primitive.for_caller self, def gsub(r, t = (none = true; nil), &b)
    return to_enum(:gsub, r) if none && !b
    r = Primitive.text_or_regexp(r)
    return __gsub_each(r, t, &b) if none || t.is_a?(Hash) || !t.is_a?(String) && t.respond_to?(:to_hash) && !t.respond_to?(:to_str)
    __gs(__rx(r), Primitive.str(t), true)
  end
  Primitive.for_caller self, def sub(r, t = (none = true; nil), &b)
    raise ArgumentError, "wrong number of arguments (given 1, expected 2)" if none && !b
    r = Primitive.text_or_regexp(r)
    if none || t.is_a?(Hash) || !t.is_a?(String) && t.respond_to?(:to_hash) && !t.respond_to?(:to_str)
      s = String.new(self) # the block can change self, which does not matter
      s.__sub_once(r, t, &b)
      return s
    end
    __gs(__rx(r), Primitive.str(t), false)
  end
  # Replaces the first match in this String. Returns nil if there is none.
  Primitive.for_caller self, def __sub_once(r, h)
    h = Primitive.hash(h) if h
    s = Primitive.settled(self)
    n = s.bytesize
    $~ = m = s.__at(__rx(r), 0)
    return nil unless m
    t = h ? h[m[0]] : yield(m[0])
    t = "#{t}" unless t.is_a?(String)
    s.__modified if s.bytesize != n
    Primitive.check_frozen(self)
    first = s.__bs(0, m.__b)
    rest = s.__bs(m.__e, n)
    s.__check_encoding(t) unless first.ascii_only? && rest.ascii_only?
    replace(first << t << rest)
  end
  Primitive.for_caller self, def __gsub_each(r, h)
    h = Primitive.hash(h) if h
    s = Primitive.settled(self)
    n = s.bytesize
    o = "".dup.force_encoding(s.encoding)
    l = 0
    lm = nil
    s.__each_match(r) do |m|
      lm = m
      $~ = m
      t = h ? h[m[0]] : yield(m[0])
      t = "#{t}" unless t.is_a?(String)
      s.__modified if s.bytesize != n
      o << s.__bs(l, m.__b) << t
      l = m.__e
    end
    $~ = lm
    o << s.__bs(l, n)
  end
  # For methods that run a block between looking at the String and using what they have found. As in CRuby, only another length counts. If other
  # threads can change the String, this is a settled one: a switch to them in a short block is rare in CRuby, so that must not be an error.
  def __modified; raise RuntimeError, "string modified"; end
  Primitive.for_caller self, def gsub!(r, *a, &b)
    return to_enum(:gsub!, r) if a.empty? && !b
    Primitive.check_frozen(self)
    if !b && Primitive.shared?(self)
      __change { |s| s.replace(s.gsub(r, *a)) }
      return $~ && self
    end
    o = gsub(r, *a, &b)
    return nil unless $~
    Primitive.check_frozen(self)
    replace(o)
  end
  Primitive.for_caller self, def sub!(r, t = (none = true; nil), &b)
    raise ArgumentError, "wrong number of arguments (given 1, expected 2)" if none && !b
    t = Primitive.str(t) unless none || t.is_a?(Hash) || t.respond_to?(:to_hash) && !t.respond_to?(:to_str)
    r = Primitive.text_or_regexp(r)
    Primitive.check_frozen(self)
    return __sub_once(r, t, &b) unless t.is_a?(String)
    if Primitive.shared?(self)
      __change { |s| s.replace(s.sub(r, t)) }
      return $~ && self
    end
    o = sub(r, t)
    $~ && replace(o)
  end
  Primitive.for_caller self, def scan(r)
    r = Primitive.text_or_regexp(r)
    x = __rx(r)
    __need_valid
    return __scan(x) unless block_given?
    lm = nil
    s = Primitive.settled(self)
    n = s.bytesize
    s.__each_match(r) { |m| lm = m; $~ = m; m.size == 1 ? yield(m[0]) : yield(m.captures); s.__modified if s.bytesize != n }
    $~ = lm
    self
  end
  Primitive.for_caller self, def split(r = nil, lim = 0)
    lim = Primitive.int(lim)
    r = $; if r.nil?
    r = Primitive.text_or_regexp(r) unless r.nil?
    a = r.is_a?(Regexp) ? __split_rx(r, lim) : __split(r, lim)
    return a unless block_given?
    s = Primitive.settled(self)
    n = s.bytesize
    a.__each_element { |x| yield x; s.__modified if s.bytesize != n }
    self
  end
  Primitive.for_caller self, def []=(i, *r)
    Primitive.check_frozen(self)
    return __aset(i, *r) unless i.is_a?(Regexp)
    raise ArgumentError, "wrong number of arguments (given #{r.size + 1}, expected 2..3)" if r.empty? || r.size > 2
    if Primitive.shared?(self)
      __change { |s| s.__put(i, *r) }
    else
      __put(i, *r)
    end
    r[-1]
  end
  Primitive.for_caller self, def __put(i, *r)
    m = i.match(self) or raise IndexError, "regexp not matched"
    g = r.size > 1 ? r[0] : 0
    unless g.is_a?(String) || g.is_a?(Symbol)
      g = Primitive.int(g)
      raise IndexError, "index #{g} out of regexp" if g >= m.size || g < -m.size + 1 && g != 0
      g += m.size if g < 0
    end
    b, e = m.byteoffset(g)
    raise IndexError, "regexp group #{g} not matched" if b.nil?
    v = Primitive.str(r[-1])
    raise RuntimeError, "string modified" if e > bytesize
    __check_encoding(v)
    replace(__bs(0, b) << v << __bs(e, bytesize))
  end
  Primitive.for_caller self, def slice!(*a)
    Primitive.check_frozen(self)
    raise ArgumentError, "wrong number of arguments (given #{a.size}, expected 1..2)" if a.empty? || a.size > 2
    return __cut(*a) unless a[0].is_a?(Regexp)
    Primitive.shared?(self) ? __change { |s| s.__cut_match(*a) } : __cut_match(*a)
  end
  Primitive.for_caller self, def __cut_match(*a)
    r = self[*a]
    return nil if r.nil?
    m = $~
    self[*a] = ""
    $~ = m
    r
  end
  Primitive.for_caller self, def index(r, pos = 0)
    return __index(r, pos) unless r.is_a?(Regexp)
    pos = Primitive.int(pos)
    s = Primitive.settled(self)
    pos += s.size if pos < 0
    if pos < 0 || pos > s.size
      $~ = nil
      return nil
    end
    m = r.match(s, pos)
    m && m.begin(0)
  end
  Primitive.for_caller self, def __last_match(r, from)
    p = from
    while p >= 0
      m = r.__match_at(self, p, from) and break
      p = p == 0 ? -1 : __prev(p)
    end
    $~ = m
    m
  end
  Primitive.for_caller self, def rindex(r, pos = (none = true; nil))
    raise TypeError, "no implicit conversion from nil to integer" if pos.nil? && !none
    return(none ? __rindex(r) : __rindex(r, pos)) unless r.is_a?(Regexp)
    s = Primitive.settled(self)
    size = s.size
    pos = none ? size : Primitive.int(pos)
    pos += size if pos < 0
    if pos < 0
      $~ = nil
      return nil
    end
    m = s.__last_match(r, s.__boff(pos > size ? size : pos))
    m && m.begin(0)
  end
  Primitive.for_caller self, def byteindex(r, pos = 0)
    return __byteindex(r, pos) unless r.is_a?(Regexp)
    pos = Primitive.int(pos)
    s = Primitive.settled(self)
    pos += s.bytesize if pos < 0
    if pos < 0 || pos > s.bytesize
      $~ = nil
      return nil
    end
    Primitive.need_boundary(s, pos)
    m = s.__at(r, pos)
    m && m.__b
  end
  Primitive.for_caller self, def byterindex(r, pos = (none = true; nil))
    raise TypeError, "no implicit conversion from nil to integer" if pos.nil? && !none
    return(none ? __byterindex(r) : __byterindex(r, pos)) unless r.is_a?(Regexp)
    s = Primitive.settled(self)
    bytesize = s.bytesize
    pos = none ? bytesize : Primitive.int(pos)
    pos += bytesize if pos < 0
    if pos < 0
      $~ = nil
      return nil
    end
    pos = bytesize if pos > bytesize
    Primitive.need_boundary(s, pos)
    m = s.__last_match(r, pos)
    m && m.__b
  end
  Primitive.for_caller self, def partition(r)
    if r.is_a?(Regexp)
      s = Primitive.settled(self)
      m = r.match(s)
      return [String.new(s), s.__bs(0, 0), s.__bs(0, 0)] unless m
      return [m.pre_match, m[0], m.post_match]
    end
    r = r.respond_to?(:to_str) ? Primitive.str(r) : raise(TypeError, "type mismatch: #{r.class} given")
    s = Primitive.settled(self)
    r = Primitive.settled(r)
    i = s.byteindex(r) or return [String.new(s), s.__bs(0, 0), s.__bs(0, 0)]
    [s.__bs(0, i), String.new(r), s.__bs(i + r.bytesize, s.bytesize)]
  end
  Primitive.for_caller self, def rpartition(r)
    if r.is_a?(Regexp)
      s = Primitive.settled(self)
      m = s.__last_match(r, s.bytesize)
      return [s.__bs(0, 0), s.__bs(0, 0), String.new(s)] unless m
      return [m.pre_match, m[0], m.post_match]
    end
    r = r.respond_to?(:to_str) ? Primitive.str(r) : raise(TypeError, "type mismatch: #{r.class} given")
    s = Primitive.settled(self)
    r = Primitive.settled(r)
    i = s.byterindex(r) or return [s.__bs(0, 0), s.__bs(0, 0), String.new(s)]
    [s.__bs(0, i), String.new(r), s.__bs(i + r.bytesize, s.bytesize)]
  end
  def each_char; return to_enum(:each_char) { size } unless block_given?; a = __chars; i = 0; while i < a.size; yield a[i]; i += 1; end; self; end
  def each_byte; return to_enum(:each_byte) { bytesize } unless block_given?; i = 0; while x = getbyte(i); yield x; i += 1; end; self; end
  def each_codepoint; return to_enum(:each_codepoint) { size } unless block_given?; __codes.__each_element { |c| yield c }; self; end
  def chars(&b); b ? each_char(&b) : __chars; end
  def bytes(&b); b ? each_byte(&b) : __bytes; end
  def codepoints(&b); b ? each_codepoint(&b) : __codes; end
  def each_grapheme_cluster; return to_enum(:each_grapheme_cluster) { __graphemes.size } unless block_given?; __graphemes.__each_element { |c| yield c }; self; end
  def lines(*a, **kw, &b); b ? each_line(*a, **kw, &b) : __lines(*a, **kw); end
  def each_line(*a, **kw); return to_enum(:each_line, *a, **kw) unless block_given?; __lines(*a, **kw).__each_element { |c| yield c }; self; end
  def grapheme_clusters(&b); b ? each_grapheme_cluster(&b) : __graphemes; end
  def scrub(r = nil, &b); s = Primitive.settled(self); s.__scrub(r, &b) || String.new(s); end
  def scrub!(r = nil, &b)
    if !b && Primitive.shared?(self)
      __change { |s| (t = s.__scrub(r)) && s.replace(t) }
      return self
    end
    s = __scrub(r, &b)
    s ? replace(s) : self
  end
  def upto(last, exclusive = false)
    return to_enum(:upto, last, exclusive) unless block_given?
    last = Primitive.str(last)
    __check_encoding(last)
    if bytesize == 1 && last.bytesize == 1 && ascii_only? && last.ascii_only?
      a = ord
      b = last.ord
      while exclusive ? a < b : a <= b
        yield a.chr.force_encoding(encoding)
        a += 1
      end
    elsif match?(/\A\d+\z/) && last.match?(/\A\d+\z/)
      w = size
      a = to_i
      b = last.to_i
      while exclusive ? a < b : a <= b
        yield a.to_s.rjust(w, "0")
        a += 1
      end
    else
      n = self <=> last
      return self if n > 0 || exclusive && n == 0
      s = String.new(self)
      stop = last.succ
      until s == stop
        n = exclusive || s != last ? s.succ : nil
        yield s
        break if n.nil? || exclusive && n == last || n.bytesize > last.bytesize || n.empty?
        s = n
      end
    end
    self
  end
  def between?(a, b); self >= a && self <= b; end
end
class Symbol
  include Comparable
  %i[capitalize downcase upcase swapcase].each { |n| define_method(n) { |*a| to_s.__send__(n, *a).to_sym } }
  %i[succ next].each { |n| define_method(n) { to_s.succ.to_sym } }
  Primitive.for_caller self, def [](*a); to_s[*a]; end
  Primitive.for_caller self, def slice(*a); to_s[*a]; end
  Primitive.for_caller self, def =~(o); to_s =~ o; end
  Primitive.for_caller self, def match(*a, &b); to_s.match(*a, &b); end
  Primitive.for_caller self, def start_with?(*a); to_s.start_with?(*a); end
  %i[match? end_with?].each { |n| define_method(n) { |*a| to_s.__send__(n, *a) } }
  def casecmp(o); Symbol === o ? to_s.casecmp(o.to_s) : nil; end
  def casecmp?(o); Symbol === o ? to_s.casecmp?(o.to_s) : nil; end
  def empty?; to_s.empty?; end
  def encoding; to_s.encoding; end
  alias id2name to_s
  def ===(o); self == o; end
end
class Enumerator
  include Enumerable
  # What the block of Enumerator.new gets: << and yield call the block that iterates
  class Yielder
    def initialize(&b)
      raise LocalJumpError, "no block given" unless b
      @__b = b
      self
    end
    def __missing; raise ArgumentError, "uninitialized yielder"; end
    def <<(x); (@__b || __missing).call(x); self; end
    def yield(*x, **kw); b = @__b || __missing; kw.empty? ? b.call(*x) : b.call(*x, **kw); end
    def to_proc; method(:yield).to_proc; end
  end
  # What an Enumerator made by Enumerator.new iterates over
  class Generator
    include Enumerable
    def initialize(b = (none = true; nil), &given)
      Primitive.check_frozen(self)
      if none
        raise LocalJumpError, "no block given" unless given
        b = given
      else
        raise TypeError, "wrong argument type #{b.class} (expected Proc)" unless Proc === b
        Primitive.warn "given block not used" if given
      end
      @__b = b
      self
    end
    def each(*a, &b)
      raise ArgumentError, "uninitialized generator" unless @__b
      b ||= ->(*) { raise LocalJumpError, "no block given (yield)" }
      @__b.call(Yielder.new(&b), *a)
    end
  end
  # What an Enumerator made by Enumerator.produce iterates over
  class Producer
    def __setup(first, b); @__first = first; @__b = b; self; end
    # first holds the initial value, or nothing
    def each
      raise LocalJumpError, "no block given" unless block_given?
      raise ArgumentError, "uninitialized producer" unless @__b
      begin
        x = nil
        yield x = @__first[0] unless @__first.empty?
        while true
          yield x = @__b.call(x)
        end
      rescue StopIteration => e
        e.result
      end
    end
  end
  def self.produce(*first, size: Float::INFINITY, &b)
    raise ArgumentError, "no block given" unless b
    raise ArgumentError, "wrong number of arguments (given #{first.size}, expected 0..1)" if first.size > 1
    Enumerator.__make(Producer.allocate.__setup(first, b), :each, [], {}, __feasible_size(size))
  end
  def self.product(*enums, **unknown, &b)
    e = Product.new(*enums, **unknown)
    return e unless b
    e.__run(&b)
    nil
  end
  def self.__feasible_size(n)
    n.nil? || n.respond_to?(:call) || Float::INFINITY.equal?(n) || Float === n && n == Float::INFINITY ? n : Primitive.int(n)
  end
  def self.__size_of(o); Primitive.answers?(o, :size) ? o.__send__(:size) : nil; end
  def self.__make(o, m, args, kw, size); allocate.__setup(o, m, args, kw, size); end

  def initialize(size = nil, &b)
    raise ArgumentError, "tried to create Proc object without a block" unless b
    Primitive.check_frozen(self)
    __setup(Generator.new(&b), :each, [], {}, Enumerator.__feasible_size(size))
  end
  # Iterating means calling method m of o. size is the size, or something to call for it.
  # Of an external iteration, @__f is the Fiber, @__buf what peek has read ahead, @__fed holds the value of feed, and
  # @__stop is the StopIteration once it has ended. What is yielded is always kept as an array of all values.
  def __setup(o, m, args, kw, size)
    @__o = o
    @__m = m
    @__args = args
    @__kw = kw
    @__size = size
    self
  end
  def initialize_copy(o)
    return self if equal?(o)
    __check_copy(o)
    @__f = @__buf = @__fed = @__stop = nil
    __setup(*o.__parts)
  end
  private :initialize_copy
  def __check_copy(o)
    Primitive.check_frozen(self)
    raise TypeError, "initialize_copy should take same class object" unless self.class.equal?(o.class)
  end
  def __parts
    raise ArgumentError, "uninitialized enumerator" unless @__m
    raise TypeError, "can't copy execution context" if @__f
    [@__o, @__m, @__args, @__kw, @__size]
  end
  def __with(more); @__args += more; @__size = nil; self; end
  Primitive.for_caller self, def each(*a, &b)
    raise ArgumentError, "uninitialized enumerator" unless @__m
    e = a.empty? ? self : dup.__with(a)
    b ? e.__run(&b) : e
  end
  # each, whatever a subclass has made of it
  Primitive.for_caller self, def __run(&b)
    raise ArgumentError, "uninitialized enumerator" unless @__m
    @__kw.empty? ? @__o.__send__(@__m, *@__args, &b) : @__o.__send__(@__m, *@__args, **@__kw, &b)
  end
  Primitive.for_caller self, def __run1(&b); __run(&Primitive.packed(b, false)); end
  def with_index(off = (none = true; nil))
    return none ? to_enum(:with_index) { size } : to_enum(:with_index, off) { size } unless block_given?
    i = (off.nil? ? 0 : Primitive.int(off)) - 1
    __run1 { |x| yield(x, i += 1) }
  end
  def each_with_index; return to_enum(:each_with_index) { size } unless block_given?; i = -1; __run1 { |x| yield(x, i += 1) }; end
  def with_object(o); return to_enum(:with_object, o) { size } unless block_given?; __run1 { |x| yield x, o }; o; end
  def each_with_object(o); return to_enum(:each_with_object, o) { size } unless block_given?; __run1 { |x| yield x, o }; o; end
  def __advance
    __start unless @__f
    @__f.resume || (@__stop ? raise(@__stop) : [nil]) # the program can call Fiber.yield without a value
  end
  def __start
    raise ArgumentError, "uninitialized enumerator" unless @__m
    raise StopIteration.new(@__stop.message).__set(@__stop.result), cause: @__stop if @__stop
    @__f = Primitive.shares_match(Fiber.new do
      r = each do |*x|
        Fiber.yield(x)
        if f = @__fed
          @__fed = nil
          f[0]
        end
      end
      @__fed = nil
      @__stop = StopIteration.new("iteration reached an end").__set(r)
      nil
    ensure
      @__f = nil # after an error the next call starts from the beginning
    end)
  end
  def next_values
    v = @__buf
    @__buf = nil # raises if frozen
    v || __advance
  end
  def next; v = next_values; Array === v && v.size < 2 ? v[0] : v; end
  def __peek
    raise ArgumentError, "uninitialized enumerator" unless @__m
    Primitive.check_frozen(self)
    @__buf ||= __advance
  end
  def peek_values; __peek.dup; end
  def peek; v = __peek; Array === v && v.size < 2 ? v[0] : v.dup; end
  def feed(v)
    raise ArgumentError, "uninitialized enumerator" unless @__m
    Primitive.check_frozen(self)
    raise TypeError, "feed value already set" if @__fed
    @__fed = [v]
    nil
  end
  def rewind
    raise ArgumentError, "uninitialized enumerator" unless @__m
    Primitive.check_frozen(self)
    @__o.__send__(:rewind) if Primitive.answers?(@__o, :rewind)
    @__f = @__buf = @__fed = @__stop = nil
    self
  end
  def size
    raise ArgumentError, "uninitialized enumerator" unless @__m
    @__size.respond_to?(:call) ? @__size.__send__(:call, *@__args, **@__kw) : @__size
  end
  def +(o); Chain.__of([self, o]); end
  def inspect; __inspect(@__m) { __show(@__o.inspect, @__m, @__args) }; end
  # for objects that can contain themselves
  def __inspect(ready)
    return "#<#{self.class}: uninitialized>" unless ready
    return "#<#{self.class}: ...>" unless Primitive.enter_inspect(self)
    begin
      yield
    ensure
      Primitive.leave_inspect(self)
    end
  end
  def __show(source, name, args)
    args += [@__kw] unless @__kw.nil? || @__kw.empty?
    last = args[-1]
    named = Hash === last && !last.empty? && last.keys.all?(Symbol)
    args = (named ? args[0...-1] : args).map(&:inspect)
    last.each_pair { |k, v| args << "#{k}: #{v.inspect}" } if named
    "#<#{self.class}: #{source}#{":#{name}" if name}#{"(#{args.join(", ")})" unless args.empty?}>"
  end
  Primitive.hide_variables(Yielder, Generator, Producer)
  # Several enumerables, one after the other. CRuby raises TypeError for with_index and the like with a block, here they work.
  class Chain < Enumerator
    def self.__of(enums)
      c = Chain.allocate.__fill(enums)
      enums.__each_element { |e| return c.lazy if Lazy === e }
      c
    end
    def initialize(*enums)
      Primitive.check_frozen(self)
      __fill(enums)
    end
    # @__at holds the index of the last one that was begun. It is an array because it changes in a frozen Chain, too.
    def __fill(enums, at = -1); @__enums = enums.freeze; @__at = [at]; self; end
    def __enums; @__enums or raise ArgumentError, "uninitialized chain"; end
    def __at; @__at[0]; end
    def initialize_copy(o)
      return self if equal?(o)
      __check_copy(o)
      __fill(o.__enums, o.__at)
    end
    private :initialize_copy
    Primitive.for_caller self, def each(*a, &b)
      return to_enum(:each, *a) { a.empty? ? size : nil } unless b
      __run(*a, &b)
    end
    Primitive.for_caller self, def __run(*a, &b)
      enums = __enums
      i = 0
      while i < enums.size
        @__at[0] = i
        enums[i].each(*a, &b)
        i += 1
      end
      self
    end
    def size
      total = 0
      __enums.__each_element do |e|
        n = Enumerator.__size_of(e)
        return n if n.nil? || Float === n && n.infinite?
        return nil unless Integer === n
        total += n
      end
      total
    end
    def rewind
      enums = __enums
      while (i = @__at[0]) >= 0
        enums[i].__send__(:rewind) if Primitive.answers?(enums[i], :rewind)
        @__at[0] = i - 1
      end
      self
    end
    def inspect; __inspect(@__enums) { "#<#{self.class}: #{@__enums.inspect}>" }; end
    undef_method :feed, :next, :next_values, :peek, :peek_values
  end
  # All combinations of the elements of several enumerables
  class Product < Enumerator
    def initialize(*enums, **unknown)
      raise ArgumentError, "unknown keyword#{"s" if unknown.size > 1}: #{unknown.keys.map(&:inspect).join(", ")}" unless unknown.empty?
      Primitive.check_frozen(self)
      __fill(enums)
    end
    def __fill(enums); @__enums = enums.freeze; self; end
    def __enums; @__enums or raise ArgumentError, "uninitialized product"; end
    def initialize_copy(o)
      return self if equal?(o)
      __check_copy(o)
      __fill(o.__enums)
    end
    private :initialize_copy
    Primitive.for_caller self, def each(&b); b ? __run(&b) : to_enum(:each) { size }; end
    Primitive.for_caller self, def __run(&b); __nest(__enums, 0, [], b); end
    Primitive.for_caller self, def __nest(enums, i, row, b)
      if i < enums.size
        enums[i].__send__(:each_entry) { |x| row[i] = x; __nest(enums, i + 1, row, b) }
      else
        b.call(row.dup)
      end
      self
    end
    def size
      sizes = []
      __enums.__each_element do |e|
        n = Enumerator.__size_of(e)
        return 0 if 0.equal?(n)
        sizes << n
      end
      total = 1
      sizes.__each_element do |n|
        return n if n.nil? || Float === n && n.infinite?
        return nil unless Integer === n
        total *= n
      end
      total
    end
    def rewind
      __enums.__each_element { |e| e.__send__(:rewind) if Primitive.answers?(e, :rewind) }
      self
    end
    def inspect; __inspect(@__enums) { "#<#{self.class}: #{@__enums.inspect}>" }; end
    undef_method :feed, :next, :next_values, :peek, :peek_values
  end
  # Made by Enumerable#lazy, by to_enum, by new, or by adding a step to another Lazy. The last kind has @__steps, and @__base is what
  # they start from. A step is [name, arguments, size, make]: size computes the new size from the old one, or is nil if that is not
  # possible; make is called each time an iteration starts, so that every iteration counts for itself. It gets the step that
  # follows and returns a lambda that handles one element: (value, many), where many says that value holds several yielded values.
  # A step ends the iteration by setting stop[0]; what follows has then seen its last element.
  class Lazy < Enumerator
    # what to_enum(:map) and the like call: the methods that are not lazy
    %i[map collect flat_map collect_concat select find_all filter filter_map reject grep grep_v zip take take_while drop drop_while uniq
       with_index each_with_index].each do |n|
      # these two would call the lazy method
      alias_method(:"_enumerable_#{n}", { filter: :select, collect_concat: :flat_map }.fetch(n, n))
      private(:"_enumerable_#{n}")
    end
    def self.__of(source); __make(source, :each, [], {}, proc { source.__esize }).__unnamed; end
    def __unnamed; @__unnamed = true; self; end
    def initialize(source, size = nil, &b)
      raise ArgumentError, "tried to call lazy new without a block" unless b
      Primitive.check_frozen(self)
      @__source = [source]
      __setup(Generator.new { |y, *a| source.each(*a) { |*x| b.call(y, *x) }; nil }, :each, [], {}, size)
    end
    def __chain(base, steps); @__base = base; @__steps = steps; __setup(nil, :each, [], {}, nil); end
    def __add(name, args, size, &make)
      step = [name, args, size, make]
      Lazy.allocate.__chain(@__steps ? @__base : self, @__steps ? @__steps + [step] : [step])
    end
    # the caller, whose $~ grep sets, is the one that wants the elements
    Primitive.for_caller self, def __run(&b)
      return super unless @__steps
      # take(0) does not even start
      @__steps.__each_element { |s| return if s[0] == :take && s[1][0] == 0 }
      stop = [false]
      down = ->(v, many) { b.call(v) }
      match = lambda do |pattern, v, f|
        found = pattern === v
        Primitive.match_for(f, $~) if f && pattern.is_a?(Regexp)
        found
      end
      @__steps.reverse_each { |s| down = s[3].call(down, stop, match) }
      @__base.__each_many do |x, many|
        down.call(x, many)
        break if stop[0]
      end
      nil
    end
    def size
      return super unless @__steps
      n = @__base.size
      @__steps.__each_element { |s| return nil unless s[2]; n = s[2].call(n) }
      n
    end
    def inspect; __inspect(@__m) { __describe }; end
    def __describe
      return __show(@__source[0].inspect, :each, @__args) if @__source
      return __show(@__o.inspect, @__unnamed ? nil : @__m, @__args) unless @__steps
      s = @__base.instance_of?(Lazy) ? @__base.inspect : "#<#{self.class}: #{@__base.inspect}>"
      @__steps.__each_element { |x| s = __show(s, x[0], x[1]) }
      s
    end
    def to_enum(m = :each, *args, **kw, &size)
      m = Primitive.name(m)
      m = :"_enumerable_#{m}" if Lazy.private_method_defined?(:"_enumerable_#{m}")
      Lazy.__make(self, m, args, kw, size)
    end
    def enum_for(m = :each, *args, **kw, &size); to_enum(m, *args, **kw, &size); end
    def lazy; self; end
    def eager; Enumerator.__make(self, :each, [], {}, proc { __esize }); end
    Primitive.for_caller self, def force(*a, **kw); to_a(*a, **kw); end

    def __map(name, f)
      raise ArgumentError, "tried to call lazy map without a block" unless f
      __add(name, [], :itself.to_proc) { |down| ->(v, many) { down.call(many ? f.call(*v) : f.call(v), false) } }
    end
    def map(&f); __map(:map, f); end
    def collect(&f); __map(:collect, f); end
    def __flat_map(name, f)
      raise ArgumentError, "tried to call lazy flat_map without a block" unless f
      __add(name, [], nil) do |down, stop|
        lambda do |v, many|
          v = many ? f.call(*v) : f.call(v)
          if !v.is_a?(Array) && v.respond_to?(:force) && v.respond_to?(:each)
            v.each do |*x|
              x.size > 1 ? down.call(x, true) : down.call(x[0], false)
              break if stop[0]
            end
          elsif a = Primitive.try_ary(v)
            i = 0
            while i < a.size
              x = a[i]
              break if !x && (x = a.__at(i)) && Primitive.absent?(x)
              down.call(x, false)
              break if stop[0]
              i += 1
            end
          else
            down.call(v, false)
          end
        end
      end
    end
    def flat_map(&f); __flat_map(:flat_map, f); end
    def collect_concat(&f); __flat_map(:collect_concat, f); end
    def __select(name, f)
      raise ArgumentError, "tried to call lazy select without a block" unless f
      __add(name, [], nil) { |down| ->(v, many) { down.call(v, many) if f.call(v) } }
    end
    def select(&f); __select(:select, f); end
    def filter(&f); __select(:filter, f); end
    def find_all(&f); __select(:find_all, f); end
    def filter_map(&f)
      raise ArgumentError, "tried to call lazy filter_map without a block" unless f
      __add(:filter_map, [], nil) { |down| ->(v, many) { v = many ? f.call(*v) : f.call(v); down.call(v, false) if v } }
    end
    def reject(&f)
      raise ArgumentError, "tried to call lazy reject without a block" unless f
      __add(:reject, [], nil) { |down| ->(v, many) { down.call(v, many) unless f.call(v) } }
    end
    def grep(pattern, &f)
      __add(:grep, [pattern], nil) { |down, _, match| ->(v, many) { (f ? down.call(f.call(v), false) : down.call(v, many)) if match.call(pattern, v, f) } }
    end
    def grep_v(pattern, &f)
      __add(:grep_v, [pattern], nil) { |down, _, match| ->(v, many) { (f ? down.call(f.call(v), false) : down.call(v, many)) unless match.call(pattern, v, f) } }
    end
    def zip(*others, &b)
      return super if b
      arrays = others.map { |x| Primitive.try_ary(x) || break }
      return __zip_arrays(arrays) if arrays
      others.__each_element { |x| raise TypeError, "wrong argument type #{x.class} (must respond to :each)" unless x.respond_to?(:each) || Primitive.try_ary(x) }
      __add(:zip, others, :itself.to_proc) do |down|
        nexts = nil
        lambda do |v, many|
          nexts ||= others.map { |x| x.__send__(:to_enum) }
          down.call([v] + nexts.map { |e| begin; e.__send__(:next); rescue StopIteration; nil; end }, many)
        end
      end
    end
    def __zip_arrays(arrays)
      __add(:zip, arrays, :itself.to_proc) do |down|
        i = -1
        ->(v, many) { i += 1; down.call([v] + arrays.map { |a| a[i] }, many) }
      end
    end
    def take(n)
      n = Primitive.long(n)
      raise ArgumentError, "attempt to take negative size" if n < 0
      __add(:take, [n], ->(size) { size.nil? || size.is_a?(Integer) && size < n ? size : n }) do |down, stop|
        left = n
        ->(v, many) { left -= 1; down.call(v, many); stop[0] = true if left == 0 }
      end
    end
    def take_while(&f)
      raise ArgumentError, "tried to call lazy take_while without a block" unless f
      __add(:take_while, [], nil) { |down, stop| ->(v, many) { (many ? f.call(*v) : f.call(v)) ? down.call(v, many) : stop[0] = true } }
    end
    def drop(given)
      n = Primitive.long(given)
      raise ArgumentError, "attempt to drop negative size" if n < 0
      __add(:drop, [given], ->(size) { size && (size.is_a?(Integer) && size < n ? 0 : size - n) }) do |down|
        left = n
        ->(v, many) { left > 0 ? left -= 1 : down.call(v, many) }
      end
    end
    def drop_while(&f)
      raise ArgumentError, "tried to call lazy drop_while without a block" unless f
      __add(:drop_while, [], nil) do |down|
        dropping = true
        ->(v, many) { down.call(v, many) unless dropping &&= many ? f.call(*v) : f.call(v) }
      end
    end
    def uniq(&f)
      __add(:uniq, [], nil) do |down|
        seen = {}
        lambda do |v, many|
          k = f ? f.call(v) : v
          next if seen.key?(k)
          seen[k] = true
          down.call(v, many)
        end
      end
    end
    def compact; __add(:compact, [], nil) { |down| ->(v, many) { down.call(v, many) unless nil.equal?(v) } }; end
    def __with_index(name, from, f)
      __add(name, [from], :itself.to_proc) do |down|
        i = from
        lambda do |v, many|
          at = i
          f&.call(v, at)
          i = Primitive.long(at) + 1
          f ? down.call(v, false) : down.call([v, at], true)
        end
      end
    end
    def with_index(from = 0, &f); __with_index(:with_index, from.nil? ? 0 : from, f); end
    def each_with_index(&f); f ? super : __with_index(:each_with_index, 0, nil); end
    def chunk(*a, &b); Lazy.__of(super); end
    def chunk_while(*a, &b); super; end # lazy because slice_when is
    def slice_when(*a, &b); Lazy.__of(super); end
    def slice_before(*a, &b); Lazy.__of(super); end
    def slice_after(*a, &b); Lazy.__of(super); end
  end
end
# What step and % of numbers and of ranges of numbers return without a block
class Enumerator::ArithmeticSequence < Enumerator
  Primitive.no_allocator(self)
  class << self
    undef_method :new
    def __of(source, name, args, options, from, to, step, without_end)
      Primitive.allocate(self).__setup(source, name, args, options, nil).__set(source, name, args, options, from, to, step, without_end)
    end
  end
  def __set(source, name, args, options, from, to, step, without_end)
    @__source = source
    @__name = name
    @__given = args
    @__options = options
    @__begin = from
    @__end = to
    @__step = step
    @__without_end = without_end
    self
  end
  def begin; @__begin; end
  def end; @__end; end
  def step; @__step; end
  def exclude_end?; @__without_end; end
  def __float?; @__begin.is_a?(Float) || @__end.is_a?(Float) || @__step.is_a?(Float); end
  def ==(o)
    Enumerator::ArithmeticSequence === o && [@__begin, @__end, @__step, @__without_end] == [o.begin, o.end, o.step, o.exclude_end?]
  end
  def hash; [@__without_end, @__begin, @__end, @__step].hash; end
  def inspect
    args = @__given.map(&:inspect)
    @__options.each_pair { |k, v| args << "#{k}: #{v}" }
    source = Range === @__source ? "(#{@__source})" : @__source
    "(#{source}.#{@__name}#{"(#{args.join(", ")})" unless args.empty?})"
  end
  alias === ==
  alias eql? ==
  # the last element that is not beyond the end, and how many steps lead there. The number is negative if there are no elements
  def __last
    n = (@__end - @__begin).div(@__step).floor
    last = @__begin + @__step * n
    return [last, n] unless @__without_end && last == @__end
    [last - @__step, n - 1]
  end
  def each(&b)
    return self unless b
    x = @__begin
    step = @__step
    if __float?
      # a Float among the three makes all elements Floats
      Primitive.double(x)
      x.__float_steps(@__end, step, @__without_end, &b)
    elsif @__end.nil?
      if x.is_a?(Rational) && step.is_a?(Integer)
        yield x
        x = x.to_f + step # as in last
      end
      while true; yield x; x += step; end
    elsif step == 0
      while true; yield x; end
    else
      last = __last[0]
      if step < 0
        while x >= last; yield x; x += step; end
      else
        while x <= last; yield x; x += step; end
      end
    end
    self
  end
  def size
    if __float?
      to = @__end.nil? ? (@__step < 0 ? -Float::INFINITY : Float::INFINITY) : @__end
      return Numeric.__whole(Primitive.float_steps(@__begin, to, @__step, @__without_end))
    end
    return Float::INFINITY if @__end.nil? || @__step == 0
    n = __last[1]
    n < 0 ? 0 : n + 1
  end
  def first(n = (none = true; nil))
    return __take(n) unless none
    return nil if @__begin.nil?
    return @__begin if @__end.nil?
    c = Primitive.cmp(@__step <=> 0, @__step, 0)
    c > 0 && @__begin > @__end || c < 0 && @__begin < @__end ? nil : @__begin
  end
  def __take(n)
    return take(n) unless __float?
    n = Primitive.long(n)
    raise ArgumentError, "attempt to take negative size" if n < 0
    return [] if n == 0
    step = Primitive.double(@__step)
    from = Primitive.double(@__begin)
    to = @__end.nil? ? (step < 0 ? -Float::INFINITY : Float::INFINITY) : Primitive.double(@__end)
    size = Primitive.float_steps(from, to, step, @__without_end)
    n = size if n > size
    return n > 0 ? [from] : [] if step.infinite?
    Array.new(n) do |i|
      x = i * step + from
      (step >= 0 ? to < x : x < to) ? to : x
    end
  end
  def last(n = (none = true; nil))
    raise RangeError, "cannot get the last element of endless arithmetic sequence" if @__end.nil?
    return none ? nil : [] if (@__end - @__begin).div(@__step) < 0
    last, steps = __last
    return last if none
    n = Primitive.long(n)
    n = steps + 1 if n > steps + 1
    raise ArgumentError, "negative array size" if n < 0
    x = last - @__step * n
    # CRuby computes these with a function for Integers, which turns a Rational into a Float
    x = last.to_f - (@__step * n).to_f if last.is_a?(Rational) || @__step.is_a?(Rational)
    Array.new(n) { x += @__step }
  end
end
module Boule::Interop
  module EnumerableLike
    include Enumerable
    def each; return to_enum(:each) unless block_given?; e = __items; begin; while __next?(e); yield __item_of(e); end; ensure; __done(e); end; self; end
    def size; count; end
    def length; size; end
    def empty?; none? { true }; end
  end
  # What .NET lists and dictionaries do differently from Array and Hash. NetContainers.cs adds all the other methods.
  module ArrayLike
    # nothing changes before the end, so that a list that cannot shrink stays as it is
    def __keep
      Primitive.check_frozen(self)
      kept = __kept
      i = 0
      done = changed = false
      begin
        while i < size
          raw = __raw(i)
          keep = yield(self[i])
          i += 1
          __hold(kept, raw) if keep
        end
        done = true
      ensure
        changed = __settle(kept, i, done)
      end
      changed ? self : nil
    end
    # reads one element at a time, because the block may change the list
    def sort_by!
      return to_enum(:sort_by!) { size } unless block_given?
      Primitive.check_frozen(self)
      all = []
      keys = []
      i = 0
      while i < size
        all << (x = self[i])
        keys << yield(x)
        i += 1
      end
      replace(all.__sort_keys(keys))
    end
    def shuffle!(random: nil); Primitive.check_frozen(self); replace(to_a.shuffle!(random: random)); end
    def dup; to_a; end
    def clone(freeze: nil); c = to_a.clone(freeze: freeze); freeze.nil? && frozen? ? c.freeze : c; end
    def inspect; "#<#{self.class} #{to_a.inspect}>"; end
  end
  module HashLike
    def dup; to_h; end
    def clone(freeze: nil); c = to_h.clone(freeze: freeze); freeze.nil? && frozen? ? c.freeze : c; end
    def each(&b); b ? each_pair(&b) : to_enum(:each) { size }; end
    # one entry at a time, so that find or first need not read them all
    def each_pair(&b)
      return to_enum(:each_pair) { size } unless b
      two = b.arity > 1 && !b.lambda?
      w = __walk
      begin
        while x = __walk_next(w)
          two ? yield(x[0], x[1]) : yield(x)
        end
      ensure
        __walk_end(w)
      end
      self
    end
    def each_key; return to_enum(:each_key) { size } unless block_given?; each_pair { |x| yield x[0] }; end
    def each_value; return to_enum(:each_value) { size } unless block_given?; each_pair { |x| yield x[1] }; end
    def find(ifnone = nil, &b)
      return to_enum(:find, ifnone) unless b
      two = b.arity > 1
      each_pair { |x| return x if two ? yield(x[0], x[1]) : yield(x) }
      ifnone&.call
    end
    def detect(ifnone = nil, &b); b ? find(ifnone, &b) : to_enum(:detect, ifnone); end
    Primitive.for_caller self, def any?(p = (none = true; nil), &b)
      return size > 0 if none && !b
      two = b && b.arity > 1 && !b.lambda?
      each_pair { |x| return true if !none ? p === x : two ? yield(x[0], x[1]) : yield(x) }
      false
    end
    def fetch_values(*ks, &b); ks.map { |k| fetch(k, &b) }; end
    def merge!(*os)
      Primitive.check_frozen(self)
      os.__each_element do |o|
        new = []
        done = false
        begin
          Primitive.hash(o).each { |x| k, v = x; v = yield(k, self[k], v) if block_given? && key?(k); new << k << v }
          done = true
        ensure
          __put_all(new, done)
        end
      end
      self
    end
    def update(*os, &b); merge!(*os, &b); end
    def inspect; "#<#{self.class} #{to_h.inspect}>"; end
  end
end
class Struct
  def each
    return to_enum(:each) { __size } unless block_given?
    i = 0
    while i < __size
      yield __at(i)
      i += 1
    end
    self
  end
  def each_pair(&b)
    return to_enum(:each_pair) { __size } unless b
    names = __members
    two = b.arity > 1 && !b.lambda?
    i = 0
    while i < __size
      two ? yield(names[i], __at(i)) : yield([names[i], __at(i)])
      i += 1
    end
    self
  end
  def select(&b); b ? __select(&b) : to_enum(:select) { __size }; end
  def filter(&b); b ? __select(&b) : to_enum(:filter) { __size }; end
  def __select
    r = []
    i = 0
    while i < __size
      r << __at(i) if yield(__at(i))
      i += 1
    end
    r
  end
  def to_h
    return __to_h unless block_given?
    names = __members
    h = {}
    i = 0
    while i < __size
      x = yield(names[i], __at(i))
      a = Primitive.try_ary(x) or raise TypeError, "wrong element type #{x.class} (expected array)"
      raise ArgumentError, "element has wrong array length (expected 2, was #{a.size})" unless a.size == 2
      h[a[0]] = a[1]
      i += 1
    end
    h
  end
  Primitive.same_methods(self, :select, :filter)
end
class Data
  def to_h
    return __to_h unless block_given?
    names = __members
    h = {}
    i = 0
    while i < __size
      x = yield(names[i], __at(i))
      a = Primitive.try_ary(x) or raise TypeError, "wrong element type #{x.class} (expected array)"
      raise ArgumentError, "element has wrong array length (expected 2, was #{a.size})" unless a.size == 2
      h[a[0]] = a[1]
      i += 1
    end
    h
  end
end
class Process::Tms < Struct.new(:utime, :stime, :cutime, :cstime); end
class Process::Waiter < Thread
  class << self; undef_method :new; end
  def pid; self[:pid]; end
end
module Process::UID
  class << self
    def rid; Process.uid; end
    def eid; Process.euid; end
    def eid=(id); Process.euid = id; end
    alias grant_privilege eid=
    def from_name(name); Process.__user(name); end
    def sid_available?; true; end
    def re_exchangeable?; Process::Sys.respond_to?(:setresuid); end
    def change_privilege(id) = Process.__change_uid(id)
    def re_exchange
      raise NotImplementedError, "re_exchange() function is unimplemented on this machine" unless re_exchangeable?
      real, effective = rid, eid
      Process::Sys.setresuid(effective, real, real)
      real
    end
    def switch
      effective = eid
      other = rid == effective ? Process.__saved_uid : rid
      raise Errno::EPERM if other == effective
      Process.euid = other
      return effective unless block_given?
      begin
        yield
      ensure
        Process.euid = effective
      end
    end
  end
end
module Process::GID
  class << self
    def rid; Process.gid; end
    def eid; Process.egid; end
    def eid=(id); Process.egid = id; end
    alias grant_privilege eid=
    def from_name(name); Process.__group(name); end
    def sid_available?; true; end
    def re_exchangeable?; Process::Sys.respond_to?(:setresuid); end
    def change_privilege(id) = Process.__change_gid(id)
    def re_exchange
      raise NotImplementedError, "re_exchange() function is unimplemented on this machine" unless re_exchangeable?
      real, effective = rid, eid
      Process::Sys.setresgid(effective, real, real)
      real
    end
    def switch
      effective = eid
      other = rid == effective ? Process.__saved_gid : rid
      raise Errno::EPERM if other == effective
      Process.egid = other
      return effective unless block_given?
      begin
        yield
      ensure
        Process.egid = effective
      end
    end
  end
end
class << Process
  def times; Process::Tms.new(*__times); end
  def detach(pid)
    pid = Primitive.int(pid)
    waiter = Process::Waiter.start do
      begin
        Process.wait(pid)
      rescue Errno::ECHILD
      end
      $?
    end
    waiter[:pid] = pid
    waiter
  end
end
module ObjectSpace
  def self.each_object(*c, &b)
    ::Kernel.raise ArgumentError, "wrong number of arguments (given #{c.size}, expected 0..1)" if c.size > 1
    return to_enum(:each_object, *c) unless b
    found = __objects(c.empty? ? Object : c[0])
    found.each(&b)
    found.size
  end
  private def each_object(...) = ObjectSpace.each_object(...)
  class WeakMap
    # without a block, an empty one raises no error
    def __check(block) = block || size == 0 || raise(LocalJumpError, "no block given")
    private :__check
    def each(&b); __check(b); __pairs.each { |k, v| yield k, v }; self; end
    alias each_pair each
    def each_key(&b); __check(b); keys.each { |k| yield k }; self; end
    def each_value(&b); __check(b); values.each { |v| yield v }; self; end
    def delete(k)
      return block_given? ? yield(k) : nil unless key?(k)
      v = self[k]
      __delete(k)
      v
    end
  end
  class WeakKeyMap
    def delete(k)
      return block_given? ? yield(k) : nil unless key?(k)
      v = self[k]
      __delete(k)
      v
    end
  end
end
class Set
  # yields every element of an enumerable, whose class the program may have written
  def __elements(enum, &b)
    if Array === enum
      enum.__each_element(&b)
    elsif enum.respond_to?(:each_entry)
      enum.each_entry(&b)
    elsif enum.respond_to?(:each)
      enum.each(&b)
    else
      raise ArgumentError, "value must be enumerable"
    end
  end
  def __add_from(enum)
    __add_all(enum) || __elements(enum) { |x| add(x) }
    self
  end
  def initialize(enum = nil, &b)
    __start
    return if enum.nil?
    b ? __elements(enum) { |x| add(yield(x)) } : __add_from(enum)
  end
  def each
    return to_enum(:each) { size } unless block_given?
    __lock
    begin
      i = -1
      while i = __next(i)
        yield __k(i)
      end
    ensure
      __unlock
    end
    self
  end
  def __reject; Primitive.check_frozen(self); n = size; each { |x| delete(x) if yield(x) }; n != size; end
  def __select; Primitive.check_frozen(self); n = size; each { |x| delete(x) unless yield(x) }; n != size; end
  def delete_if(&b); return to_enum(:delete_if) { size } unless b; __reject(&b); self; end
  def reject!(&b); return to_enum(:reject!) { size } unless b; __reject(&b) ? self : nil; end
  def keep_if(&b); return to_enum(:keep_if) { size } unless b; __select(&b); self; end
  def select!(&b); return to_enum(:select!) { size } unless b; __select(&b) ? self : nil; end
  def filter!(&b); return to_enum(:filter!) { size } unless b; __select(&b) ? self : nil; end
  Primitive.same_methods(self, :select!, :filter!)
  def __collect; Primitive.check_frozen(self); r = __like; each { |x| r.add(yield(x)) }; initialize_copy(r); end
  def collect!(&b); b ? __collect(&b) : to_enum(:collect!) { size }; end
  def map!(&b); b ? __collect(&b) : to_enum(:map!) { size }; end
  Primitive.same_methods(self, :collect!, :map!)
  def classify
    return to_enum(:classify) { size } unless block_given?
    h = {}
    each { |x| (h[yield(x)] ||= __like).add(x) }
    h
  end
  def divide(&b)
    return to_enum(:divide) { size } unless b
    return Set.new(classify(&b).values) unless b.arity == 2
    # elements belong together if the block says so in both directions, or by way of other elements
    items = to_a
    group = Array.new(items.size) { |i| i }
    items.each_index do |i|
      (i + 1...items.size).each do |j|
        next unless yield(items[i], items[j]) && yield(items[j], items[i])
        from, to = group[j], group[i]
        group.map! { |g| g == from ? to : g } if from != to
      end
    end
    sets = {}
    items.each_with_index { |x, i| (sets[group[i]] ||= __like).add(x) }
    Set.new(sets.values)
  end
  def merge(*enums, **options)
    raise ArgumentError, "no keywords accepted" unless options.empty?
    raise RuntimeError, "cannot add to set during iteration" if __locked?
    Primitive.check_frozen(self)
    enums.each { |e| __add_from(e) }
    self
  end
  def subtract(enum)
    Primitive.check_frozen(self)
    __delete_all(enum) || __elements(enum) { |x| delete(x) }
    self
  end
  def replace(enum)
    Primitive.check_frozen(self)
    return initialize_copy(enum) if Set === enum
    raise RuntimeError, "cannot replace set during iteration" if __locked?
    raise ArgumentError, "value must be enumerable" unless enum.respond_to?(:each_entry) || enum.respond_to?(:each)
    clear
    __add_from(enum)
  end
  def |(o); dup.__add_from(o); end
  alias + |
  alias union |
  def -(o); dup.subtract(o); end
  alias difference -
  def &(o)
    return __intersection(o) if Set === o
    r = __like
    __elements(o) { |x| r.add(x) if include?(x) }
    r
  end
  alias intersection &
  def ^(o); dup.__xor(Set === o ? o : __like.__add_from(o)); end
  def flatten!; any? { |x| Set === x } ? replace(flatten) : nil; end
  def intersect?(o)
    return __intersect?(o) if Set === o
    raise ArgumentError, "value must be enumerable" unless Enumerable === o
    o.any?(self)
  end
  def disjoint?(o); !intersect?(o); end
  def join(separator = nil); to_a.join(separator); end
  def to_set(*a, &b)
    warn("passing arguments to Set#to_set is deprecated", uplevel: 0, category: :deprecated) unless a.empty?
    c = a.empty? ? Set : a.shift
    return self if c == Set && instance_of?(Set) && a.empty? && !b
    c.new(self, *a, &b)
  end
  class CoreSet < Set; end
  # Like CRuby: a class that inherits from Set directly works like the Set of Ruby 3, whose methods called each other
  def self.inherited(c)
    return unless equal?(Set)
    require "set/subclass_compatible"
    c.include(SubclassCompatible)
    c.extend(SubclassCompatible::ClassMethods)
  end
  private_class_method :inherited
end
# Enough of Rational and Complex for the literals 3r and 2i and arithmetic with them
class Rational < Numeric
  class << self; undef_method :new, :allocate; end
  def self.__make(n, d)
    raise ZeroDivisionError, "divided by 0" if d == 0
    n, d = -n, -d if d < 0
    g = n.gcd(d)
    Primitive.allocate(self).__set(n / g, d / g)
  end
  def __set(n, d); @__n = n; @__d = d; freeze; end
  private def marshal_dump; [@__n, @__d]; end
  def numerator; @__n; end
  def denominator; @__d; end
  def +(o)
    case o
    when Rational then Rational.__make(@__n * o.denominator + o.numerator * @__d, @__d * o.denominator)
    when Integer then Rational.__make(@__n + o * @__d, @__d)
    when Float then to_f + o
    else Primitive.with_other(:+, self, o)
    end
  end
  def -(o)
    case o
    when Rational then Rational.__make(@__n * o.denominator - o.numerator * @__d, @__d * o.denominator)
    when Integer then Rational.__make(@__n - o * @__d, @__d)
    when Float then to_f - o
    else Primitive.with_other(:-, self, o)
    end
  end
  def *(o)
    case o
    when Rational then Rational.__make(@__n * o.numerator, @__d * o.denominator)
    when Integer then Rational.__make(@__n * o, @__d)
    when Float then to_f * o
    else Primitive.with_other(:*, self, o)
    end
  end
  def /(o)
    case o
    when Rational then Rational.__make(@__n * o.denominator, @__d * o.numerator)
    when Integer then Rational.__make(@__n, @__d * o)
    when Float then to_f / o
    else Primitive.with_other(:/, self, o)
    end
  end
  def quo(o); self / o; end
  def **(o)
    o = o.numerator if Rational === o && o.denominator == 1
    if Numeric === o && !(Float === o)
      return Rational.__make(1, 1) if o == 0
      if @__d == 1
        return self if @__n == 1
        return Rational.__make(o.odd? ? -1 : 1, 1) if @__n == -1 && Integer === o
        if @__n == 0
          raise ZeroDivisionError, "divided by 0" if o < 0
          return self
        end
      end
    end
    case o
    when Integer
      raise ArgumentError, "exponent is too large" unless Primitive.fixnum?(o)
      o > 0 ? Rational.__make(@__n**o, @__d**o) : Rational.__make(@__d**-o, @__n**-o)
    when Float, Rational then to_f**o
    else Primitive.with_other(:**, self, o)
    end
  end
  def fdiv(o); o == 0 ? to_f / 0.0 : (self / o).to_f; end
  def -@; Rational.__make(-@__n, @__d); end
  def <=>(o)
    case o
    when Rational then @__n * o.denominator <=> o.numerator * @__d
    when Integer then @__n <=> o * @__d
    when Float then to_f <=> o
    else Primitive.compare_coerced(self, o)
    end
  end
  def ==(o)
    case o
    when Rational then @__n == o.numerator && @__d == o.denominator
    when Integer then @__d == 1 && @__n == o
    when Float then to_f == o
    else o == self
    end
  end
  def eql?(o); Rational === o && self == o; end
  def hash; [Rational, @__n, @__d].hash; end
  def coerce(o)
    case o
    when Integer then [Rational.__make(o, 1), self]
    when Float then [o, to_f]
    when Rational then [o, self]
    when Complex then !(Float === o.imaginary) && o.imaginary == 0 ? [o.real.to_r, self] : [o, Complex(self)]
    else raise TypeError, "#{Primitive.class_of(o)} can't be coerced into #{self.class}"
    end
  end
  def zero?; @__n == 0; end
  def positive?; @__n > 0; end
  def negative?; @__n < 0; end
  def abs; @__n < 0 ? -self : self; end
  alias magnitude abs
  def floor(n = 0); __round(n) { |x| x.numerator / x.denominator }; end
  def ceil(n = 0); __round(n) { |x| -(-x.numerator / x.denominator) }; end
  def truncate(n = 0); __round(n) { |x| x.numerator < 0 ? -(-x.numerator / x.denominator) : x.numerator / x.denominator }; end
  def round(n = 0, half: nil)
    half = Primitive.half_mode(half) if half
    __round(n) do |x|
      a = x.numerator.abs * 2 + x.denominator
      q, r = a.divmod(x.denominator * 2)
      q -= 1 if r == 0 && (half == :down || half == :even && q.odd?)
      x.numerator < 0 ? -q : q
    end
  end
  def __round(n)
    raise TypeError, "not an integer" unless Integer === n
    return yield(self) if n == 0
    r = Rational.__make(yield(self * 10**n), 1) / 10**n
    n > 0 ? r : r.to_i
  end
  def to_i; truncate; end
  def to_r; self; end
  def rationalize(e = (none = true; nil))
    return self if none
    e = e.abs
    low, high = self - e, self + e
    return self if low == high
    @__n < 0 ? -Rational.__simplest(-high, -low) : Rational.__simplest(low, high)
  end
  # the fraction with the smallest denominator between a and b
  def self.__simplest(a, b)
    a, b = a.to_r, b.to_r
    return a if a == b
    return __make(0, 1) if a <= 0 && b >= 0
    return -__simplest(-b, -a) if b < 0
    n = a.ceil
    return __make(n, 1) if n <= b
    n = a.floor
    r = __simplest(__make(1, 1) / (b - n), __make(1, 1) / (a - n))
    __make(n, 1) + __make(1, 1) / r
  end
  def to_c; Complex.rect(self, 0); end
  def to_f; @__n.fdiv(@__d); end
  def to_s; "#{@__n}/#{@__d}"; end
  def inspect; "(#{self})"; end
end
class Numeric
  def real?; true; end
  def real; self; end
  def imaginary; 0; end
  alias imag imaginary
  def i; Complex.rect(0, self); end
  def to_c; Complex.rect(self, 0); end
  def to_int; to_i; end
  def rect; [self, 0]; end
  alias rectangular rect
  def conjugate; self; end
  alias conj conjugate
  def abs2; self * self; end
  def integer?; false; end
  def finite?; true; end
  def infinite?; nil; end
  def arg; negative? ? Math::PI : 0; end
  alias angle arg
  alias phase arg
  def polar; [abs, arg]; end
  def quo(o)
    return fdiv(o) if Float === o
    raise TypeError, "can't convert #{self.class} into Rational" unless respond_to?(:to_r)
    r = to_r
    raise TypeError, "can't convert #{self.class} to Rational (#{self.class}#to_r gives #{r.class})" unless r.is_a?(Rational)
    r / o
  end
end
class Complex < Numeric
  class << self
    undef_method :new, :allocate
    def rect(r, i = 0); __make(__real(r), __real(i)); end
    alias rectangular rect
    def polar(r, a = 0); __polar(__real(r), __real(a)); end
    def __make(r, i); Primitive.allocate(self).__set(r, i); end
    def __real(x)
      return x if Integer === x || Float === x || Rational === x
      return x.real if Complex === x && x.imaginary == 0
      raise TypeError, "not a real" unless Numeric === x && x.real?
      x
    end
    # quarters of a turn are exact
    def __polar(r, a)
      return __make(r, 0.0) if r == 0 || a == 0
      return __make(r * Math.cos(a), r * Math.sin(a)) unless Float === a
      case a
      when Math::PI then __make(-r, 0.0)
      when Math::PI / 2 then __make(0.0, r)
      when Math::PI / 2 + Math::PI then __make(0.0, -r)
      else __make(r * Math.cos(a), r * Math.sin(a))
      end
    end
    # the Integer 0 changes nothing, not even -0.0
    def __add(x, y); Integer === x && x == 0 ? y : Integer === y && y == 0 ? x : x + y; end
    # For products with an infinite number: one that is multiplied with zero counts as 1 or -1, so that this is not NaN
    def __times(x, y)
      if Float === x && !x.nan? && x != 0 && y == 0
        x = x < 0 ? -1.0 : 1.0
      elsif Float === y && !y.nan? && y != 0 && x == 0
        y = y < 0 ? -1.0 : 1.0
      end
      Integer === y && y == 0 && Integer === x ? 0 : x * y
    end
    def __quotient(x, y, by); (Rational === x && Float === y ? x.fdiv(y) : x.__send__(by, y)); end
    def __whole(x); Rational === x && x.denominator == 1 ? x.numerator : x; end
  end
  undef_method :%, :<, :<=, :>, :>=, :between?, :clamp, :div, :divmod, :floor, :ceil, :modulo, :remainder, :round, :step, :truncate, :i, :positive?, :negative?
  def __set(r, i); @__r = r; @__i = i; freeze; end
  private def marshal_dump; [@__r, @__i]; end
  def real; @__r; end
  def imaginary; @__i; end
  alias imag imaginary
  def rect; [@__r, @__i]; end
  alias rectangular rect
  def real?; false; end
  def denominator; @__r.denominator.lcm(@__i.denominator); end
  def numerator; d = denominator; Complex.__make(@__r.numerator * (d / @__r.denominator), @__i.numerator * (d / @__i.denominator)); end
  def __sqrt
    d = abs
    i = Math.sqrt((d - @__r) / 2.0)
    Complex.rect(Math.sqrt((d + @__r) / 2.0), @__i < 0 || 1.0 / @__i < 0 ? -i : i)
  end
  def __real_number?(o); Numeric === o && o.real?; end
  def +(o)
    if Complex === o
      a, b, c, d = @__r, @__i, o.real, o.imaginary
      if Integer === a ? Integer === b && Integer === c && Integer === d : Float === a && Float === b && Float === c && Float === d
        return Complex.__make(a + c, b + d)
      end
      Complex.__make(Complex.__add(a, c), Complex.__add(b, d))
    elsif __real_number?(o)
      Complex.__make(Complex.__add(@__r, o), @__i)
    else
      Primitive.with_other(:+, self, o)
    end
  end
  def -(o)
    if Complex === o
      Complex.__make(@__r - o.real, @__i - o.imaginary)
    elsif __real_number?(o)
      Complex.__make(@__r - o, @__i)
    else
      Primitive.with_other(:-, self, o)
    end
  end
  def *(o)
    if Complex === o
      a, b, c, d = @__r, @__i, o.real, o.imaginary
      r = a * c - b * d
      x, y = a * d, b * c
      i = Float === x && Float === y || Integer === x && Integer === y ? x + y : Complex.__add(x, y)
      if r != r || i != i # NaN
        r = Complex.__times(a, c) - Complex.__times(b, d)
        i = Complex.__add(Complex.__times(a, d), Complex.__times(b, c))
      end
      Complex.__make(r, i)
    elsif __real_number?(o)
      Complex.__make(@__r * o, @__i * o)
    else
      Primitive.with_other(:*, self, o)
    end
  end
  def /(o); __divide(o, :quo); end
  def quo(o); __divide(o, :quo); end
  def fdiv(o); __divide(o, :fdiv); end
  # divides by the larger part of o first, so that the squares do not become too large
  def __divide(o, by)
    if Complex === o
      a, b, c, d = @__r, @__i, o.real, o.imaginary
      if by == :quo && Integer === a && Integer === b && Integer === c && Integer === d
        n = c * c + d * d
        return Complex.__make(Complex.__whole((a * c + b * d).quo(n)), Complex.__whole((b * c - a * d).quo(n)))
      end
      if c.abs > d.abs
        r = Complex.__quotient(d, c, by)
        n = c * Complex.__add(1, r * r)
        x = Complex.__quotient(Complex.__add(a, b * r), n, by)
        y = Complex.__quotient(b - a * r, n, by)
      else
        r = Complex.__quotient(c, d, by)
        n = d * Complex.__add(1, r * r)
        x = Complex.__quotient(Complex.__add(a * r, b), n, by)
        y = Complex.__quotient(b * r - a, n, by)
      end
      Complex.__make(Complex.__whole(x), Complex.__whole(y))
    elsif __real_number?(o)
      Complex.__make(Complex.__whole(Complex.__quotient(@__r, o, by)), Complex.__whole(Complex.__quotient(@__i, o, by)))
    else
      Primitive.with_other(by, self, o)
    end
  end
  def **(o)
    return Complex.__make(1, 0) if Numeric === o && !(Float === o) && o == 0
    o = o.numerator if Rational === o && o.denominator == 1
    o = o.real if Complex === o && !(Float === o.imaginary) && o.imaginary == 0
    return Complex.__make(@__r, @__i) if Integer === o && o == 1
    z = __power_of_eighth_turn(o) if Integer === o
    if z
      z
    elsif Integer === o && o.bit_length <= 62
      o < 0 ? 1.quo(self).__power(-o) : __power(o)
    elsif Complex === o
      l = Math.log(abs)
      Complex.polar(Math.exp(o.real * l - o.imaginary * arg), arg * o.real + o.imaginary * l)
    elsif __real_number?(o)
      Complex.polar(abs**o, arg * o)
    else
      Primitive.with_other(:**, self, o)
    end
  end
  # The angle is a multiple of 45 degrees, so that the result has the power of one number in both parts, or 0. Else nil.
  def __power_of_eighth_turn(n)
    if @__i == 0
      x, turn = @__r, 0
    elsif @__r == 0
      x, turn = @__i, 2
    elsif __same?(@__r, @__i)
      x, turn = @__r, 1
    elsif __same?(@__r, -@__i)
      x, turn = @__i, 3
    else
      return
    end
    x, turn = -x, turn + 4 if x < 0
    if turn.even?
      z = x**n
    else
      z = (2 * x * x)**(n / 2)
      z *= x if n.odd?
    end
    zero = Float === z ? 0.0 : Rational === z ? Rational.__make(0, 1) : 0
    case turn * n % 8
    when 0 then Complex.__make(z, zero)
    when 1 then Complex.__make(z, z)
    when 2 then Complex.__make(zero, z)
    when 3 then Complex.__make(-z, z)
    when 4 then Complex.__make(-z, zero)
    when 5 then Complex.__make(-z, -z)
    when 6 then Complex.__make(zero, -z)
    else Complex.__make(z, -z)
    end
  end
  def __power(n)
    z = x = self
    n -= 1
    while n > 0
      while n.even?
        r, i = x.rect
        x = Complex.__make(r * r - i * i, 2 * r * i)
        n >>= 1
      end
      z *= x
      n -= 1
    end
    z
  end
  def -@; Complex.__make(-@__r, -@__i); end
  def ==(o)
    if Complex === o
      __same?(@__r, o.real) && __same?(@__i, o.imaginary)
    elsif __real_number?(o)
      __same?(@__r, o) && @__i == 0
    else
      o == self
    end
  end
  # an Integer and a Float are compared as Floats here, though not in <=>
  def __same?(x, y)
    return x.to_f == y if x.is_a?(Integer) && y.is_a?(Float)
    return x == y.to_f if x.is_a?(Float) && y.is_a?(Integer)
    x == y
  end
  def <=>(o)
    return Primitive.compare_coerced(self, o) unless Numeric === o
    return unless @__i == 0
    return o.imaginary == 0 ? @__r <=> o.real : nil if Complex === o
    o.real? ? @__r <=> o : Primitive.compare_coerced(@__r, o)
  end
  def eql?(o); equal?(o) || Complex === o && @__r.class == o.real.class && @__i.class == o.imaginary.class && self == o; end
  def hash; [Complex, @__r, @__i].hash; end
  def coerce(o)
    return [o, self] if Complex === o
    return [Complex.__make(o, 0), self] if __real_number?(o)
    raise TypeError, "#{Primitive.class_of(o)} can't be coerced into #{self.class}"
  end
  def abs
    if @__r == 0
      Float === @__r ? @__i.abs.to_f : @__i.abs
    elsif @__i == 0
      Float === @__i ? @__r.abs.to_f : @__r.abs
    else
      Math.hypot(@__r, @__i)
    end
  end
  alias magnitude abs
  def abs2; @__r * @__r + @__i * @__i; end
  def arg; Math.atan2(@__i, @__r); end
  alias angle arg
  alias phase arg
  def polar; [abs, arg]; end
  def conjugate; Complex.__make(@__r, -@__i); end
  alias conj conjugate
  def finite?; @__r.finite? && @__i.finite?; end
  def infinite?; @__r.infinite? || @__i.infinite? ? 1 : nil; end
  def __no_exact_real?; Float === @__i || @__i != 0; end
  def to_i
    raise RangeError, "can't convert #{self} into Integer" if __no_exact_real?
    @__r.to_i
  end
  def to_f
    raise RangeError, "can't convert #{self} into Float" if __no_exact_real?
    @__r.to_f
  end
  def to_r
    raise RangeError, "can't convert #{self} into Rational" unless @__i == 0 || @__i.to_r == 0
    @__r.to_r
  end
  def rationalize(*a)
    raise ArgumentError, "wrong number of arguments (given #{a.size}, expected 0..1)" if a.size > 1
    raise RangeError, "can't convert #{self} into Rational" if __no_exact_real?
    @__r.rationalize(*a)
  end
  def to_c; self; end
  def to_s; __format(:to_s); end
  def inspect; "(#{__format(:inspect)})"; end
  def __format(m)
    i = @__i
    negative = i.is_a?(Float) ? (i < 0 || i == 0 && 1 / i < 0) : i < 0
    s = i.abs.__send__(m)
    "#{@__r.__send__(m)}#{negative ? "-" : "+"}#{s}#{"*" unless s.match?(/\d\z/)}i"
  end
  I = __make(0, 1)
end
class Integer
  def remainder(o)
    if Integer === o
      r = abs % o.abs
      return self < 0 ? -r : r
    end
    return super if bit_length <= 62
    Float === o ? to_f.remainder(o) : Primitive.with_other(:remainder, self, o) # CRuby has another function for these
  end
  def numerator; self; end
  def denominator; 1; end
  def to_r; Rational.__make(self, 1); end
  def rationalize(_ = nil); to_r; end
end
class Float
  def to_r
    raise FloatDomainError, to_s unless finite?
    f, e = Math.frexp(self)
    n = Math.ldexp(f, 53).to_i
    e -= 53
    e >= 0 ? Rational.__make(n << e, 1) : Rational.__make(n, 1 << -e)
  end
  def rationalize(e = (none = true; nil))
    unless none
      return -(-self).rationalize(e) if self < 0
      e = e.abs
      a, b = self - e, self + e
      return a == b ? to_r : Rational.__simplest(a, b)
    end
    raise FloatDomainError, abs.to_s unless finite?
    return Rational.__make(to_i, 1) if self == to_i
    f, x = Math.frexp(self)
    n = Math.ldexp(f, 53).to_i
    Rational.__simplest(Rational.__make(2 * n - 1, 1 << (54 - x)), Rational.__make(2 * n + 1, 1 << (54 - x)))
  end
  def numerator; finite? ? to_r.numerator : self; end
  def denominator; finite? ? to_r.denominator : 1; end
  def arg; nan? ? self : self < 0 || self == 0 && 1 / self < 0 ? Math::PI : 0; end
  alias angle arg
  alias phase arg
end
class NilClass
  def to_r; Rational.__make(0, 1); end
  def rationalize(_eps = nil); to_r; end
  def to_c; Complex.rect(0, 0); end
end
class String
  def to_r
    Primitive.need_ascii(self)
    number = '(?=[\d.])(\d+(?:_\d+)*)?(?:\.(?!\d)|(?:\.(\d+(?:_\d+)*))?(?:[eE](?:([-+]?\d+(?:_\d+)*)|[-+]?(?=.)))?)'
    m = /\A\s*([-+])?#{number}(\/#{number})?/mno.__match_at(b, 0, 0)
    return Rational.__make(0, 1) unless m
    r = __scaled(m[2], m[3], m[4]).to_r
    r /= __scaled(m[6], m[7], m[8]) if m[5]
    m[1] == "-" ? -r : r
  end
end
module Kernel
  def Rational(a, b = (alone = true; nil), exception: true)
    unless exception == true
      Primitive.check_exception_option(exception)
    else
      return Rational.__make(a, alone ? 1 : b) if Integer === a && (alone || Integer === b)
    end
    return __rational_of(a, b, alone, true) if exception
    before = Primitive.hide_raises(a, b)
    begin
      __rational_of(a, b, alone, false)
    ensure
      Primitive.show_raises(before)
    end
  end
  def __rational_of(a, b, alone, exception)
    if NilClass === a || NilClass === b && !alone
      return unless exception
      raise TypeError, "can't convert nil into Rational"
    end
    return if NilClass === (a = __rational_part(a, exception)) || !alone && NilClass === (b = __rational_part(b, exception))
    if alone
      return a if Rational === a
      return Rational.__make(a, 1) if Integer === a
      begin
        return Primitive.convert(a, "to_r", Rational)
      rescue StandardError
        exception ? raise : return
      end
    end
    return a if Rational === a && !(Float === b) && b == 1
    begin
      a = Primitive.convert(a, "to_r", Rational, !exception) unless Numeric === a
      b = Primitive.convert(b, "to_r", Rational, !exception) unless Numeric === b
    rescue StandardError
      exception ? raise : return
    end
    raise TypeError, "not an integer" if NilClass === a || NilClass === b
    unless a.integer? && b.integer?
      a = begin
        Primitive.convert(a, "to_r", Rational)
      rescue StandardError
        a
      end unless Rational === a
      return a if Integer === b && b == 1
      return a / b
    end
    return unless exception || Integer === b
    Rational.__make(a.to_i, b.to_i)
  end
  def __rational_part(x, exception)
    case x
    when Integer, Rational then x
    when Float then x.to_r
    when String then __string_to_r(x, exception)
    when Complex then Integer === x.imaginary && x.imaginary == 0 ? __rational_part(x.real, exception) : x
    else Primitive.integer_unless(x, "to_r")
    end
  end
  def __string_to_r(s, exception)
    Primitive.need_ascii(s)
    number = '(?=[\d.])(\d+(?:_\d+)*)?(?:\.(?!\d)|(?:\.(\d+(?:_\d+)*))?(?:[eE](?!\z)(?:([-+]?\d+(?:_\d+)*)|[-+]?))?)'
    unless m = /\A\s*([-+])?#{number}(\/#{number})?\s*\z/o.__match_at(s, 0, 0)
      return unless exception
      raise ArgumentError, "invalid value for convert(): #{s.inspect}"
    end
    r = __scaled(m[2], m[3], m[4])
    if d = m[6] and !m[7] && !m[8] && (d = d.to_i) > 0 && Integer === r
      return Rational.__make(m[1] == "-" ? -r : r, d)
    end
    r = Rational.__make(r, 1) if Integer === r
    if m[5]
      d = __scaled(m[6], m[7], m[8])
      return if d == 0 && !exception
      r /= d
    end
    m[1] == "-" ? -r : r
  end
  def __scaled(whole, part, exponent)
    return whole.to_i unless part || exponent
    part = part ? part.delete("_") : ""
    n = (whole.to_s.delete("_") + part).to_i
    e = exponent.to_i - part.size
    e < 0 ? Rational.__make(n, 10**-e) : Rational.__make(n * 10**e, 1)
  end
  def Complex(a, b = (alone = true; nil), exception: true)
    Primitive.check_exception_option(exception)
    return a if alone && Complex === a
    if NilClass === a || NilClass === b && !alone
      return unless exception
      raise TypeError, "can't convert nil into Complex"
    end
    a = __complex_from(a, exception) || return if String === a
    b = __complex_from(b, exception) || return if String === b
    a = a.real if Complex === a && Integer === a.imaginary && a.imaginary == 0
    b = b.real if Complex === b && Integer === b.imaginary && b.imaginary == 0
    return a if Complex === a && (alone || Integer === b && b == 0)
    if alone
      return a.real? ? Complex.rect(a, 0) : a if Numeric === a
      begin
        return Primitive.convert(a, "to_c", Complex)
      rescue StandardError
        exception ? raise : return
      end
    end
    return a + b * Complex::I if Numeric === a && Numeric === b && !(a.real? && b.real?)
    return unless exception || Integer === b || Float === b || Rational === b
    Complex.rect(a, b)
  end
  def __complex_from(s, exception)
    s.__to_c || exception && raise(ArgumentError, "invalid value for convert(): #{s.inspect}")
  rescue ArgumentError
    raise if exception
  end
  private :Rational, :Complex, :__rational_of, :__rational_part, :__string_to_r, :__scaled, :__complex_from
end

ENV = Object.new
Primitive.all_may_use(ENV)
class << ENV
  include Enumerable
  def [](name); Primitive.env(name); end
  def []=(name, value); Primitive.set_env(name, value); end
  def keys; Primitive.env_names; end
  def __pairs; keys.filter_map { |k| (v = self[k]) && [k, v] }; end
  def fetch(name, default = (none = true; nil))
    Primitive.warn("block supersedes default value argument") if !none && block_given?
    v = self[name]
    return v unless v.nil?
    return yield(name) if block_given?
    raise KeyError.new("key not found: \"#{name}\"", receiver: self, key: name) if none
    default
  end
  def delete(name)
    name = Primitive.str(name)
    v = self[name]
    return block_given? ? yield(name) : nil if v.nil?
    self[name] = nil
    v
  end
  def key?(name); !self[name].nil?; end
  def value?(value); value = Primitive.try_str(value); value && !Primitive.env_name_of(value).nil?; end
  def key(value); Primitive.env_name_of(Primitive.str(value)); end
  def values; __pairs.map { |_, v| v }; end
  def size; keys.size; end
  def empty?; keys.empty?; end
  def each_pair; return to_enum(:each_pair) { size } unless block_given?; __pairs.__each_element { |k| yield k }; self; end
  def each_key; return to_enum(:each_key) { size } unless block_given?; keys.__each_element { |k| yield k }; self; end
  def each_value; return to_enum(:each_value) { size } unless block_given?; values.__each_element { |v| yield v }; self; end
  def to_a; __pairs; end
  def to_hash; __pairs.to_h; end
  def to_h(&b); b ? to_hash.to_h(&b) : to_hash; end
  def to_s; "ENV"; end
  def inspect; to_hash.inspect; end
  def assoc(name); name = Primitive.str(name); v = self[name]; v && [name, v]; end
  def rassoc(value); value = Primitive.try_str(value); name = value && Primitive.env_name_of(value); name && [name, value]; end
  def values_at(*names); names.map { |n| self[n] }; end
  def slice(*names); names.each_with_object({}) { |n, h| v = self[n]; h[n] = v unless v.nil? }; end
  def except(*names); to_hash.except(*names); end
  def invert; to_hash.invert; end
  def shift; k = keys.first; k && [k, delete(k)]; end
  def clear; keys.__each_element { |k| self[k] = nil }; self; end
  def rehash; nil; end
  def freeze; raise TypeError, "cannot freeze ENV"; end
  def dup; raise TypeError, "Cannot dup ENV, use ENV.to_h to get a copy of ENV as a hash"; end
  def clone(freeze: nil)
    raise ArgumentError, "unexpected value for freeze: #{freeze.class}" unless freeze.nil? || freeze == true || freeze == false
    raise TypeError, "Cannot clone ENV, use ENV.to_h to get a copy of ENV as a hash"
  end
  def replace(hash)
    hash = Primitive.hash(hash)
    old = keys
    hash.each do |k, v|
      self[k] = Primitive.str(v)
      k = Primitive.str(k).b # only its bytes count
      old.reject! { |name| name.b == k }
    end
    old.__each_element { |k| self[k] = nil }
    self
  end
  def update(*hashes)
    hashes.__each_element do |h|
      Primitive.hash(h).each do |k, v|
        old = self[k] if block_given?
        self[k] = old.nil? ? v : yield(k, old, v)
      end
    end
    self
  end
  def select; return to_enum(:select) { size } unless block_given?; to_hash.select { |k, v| yield k, v }; end
  def filter(&b); b ? select(&b) : to_enum(:filter) { size }; end
  def reject; return to_enum(:reject) { size } unless block_given?; to_hash.reject { |k, v| yield k, v }; end
  def delete_if; return to_enum(:delete_if) { size } unless block_given?; each { |k, v| self[k] = nil if yield(k, v) }; self; end
  def keep_if; return to_enum(:keep_if) { size } unless block_given?; each { |k, v| self[k] = nil unless yield(k, v) }; self; end
  def reject!; return to_enum(:reject!) { size } unless block_given?; n = size; each { |k, v| self[k] = nil if yield(k, v) }; size == n ? nil : self; end
  def select!; return to_enum(:select!) { size } unless block_given?; n = size; each { |k, v| self[k] = nil unless yield(k, v) }; size == n ? nil : self; end
  def filter!(&b); b ? select!(&b) : to_enum(:filter!) { size }; end
  alias include? key?
  alias has_key? key?
  alias member? key?
  alias has_value? value?
  alias length size
  alias merge! update
  alias store []=
  alias each each_pair
  Primitive.same_methods(self, :select, :filter)
  Primitive.same_methods(self, :select!, :filter!)
end
class Dir
  include Enumerable
  def self.open(path, encoding: nil)
    dir = new(path, encoding: encoding)
    return dir unless block_given?
    begin
      yield dir
    ensure
      dir.close
    end
  end
  def self.each_child(path, encoding: nil)
    return encoding ? to_enum(:each_child, path, encoding: encoding) : to_enum(:each_child, path) unless block_given?
    children(path, encoding: encoding).__each_element { |name| yield name }
    nil
  end
  def self.foreach(path, encoding: nil)
    return encoding ? to_enum(:foreach, path, encoding: encoding) : to_enum(:foreach, path) unless block_given?
    entries(path, encoding: encoding).__each_element { |name| yield name }
    nil
  end
  def self.[](*patterns, base: nil, sort: true); __glob(patterns.flatten, 0, base, sort); end
  def self.glob(pattern, flags_given = 0, flags: flags_given, base: nil, sort: true)
    found = __glob(Primitive.try_ary(pattern) || [pattern], flags, base, sort)
    return found unless block_given?
    found.__each_element { |path| yield path }
    nil
  end
  def self.chdir(path = (none = true; nil))
    path = ENV["HOME"] || ENV["LOGDIR"] || raise(ArgumentError, "HOME/LOGDIR not set") if none
    return __chdir(path, false) unless block_given?
    before = pwd
    __chdir(path, true)
    begin
      yield path
    ensure
      __leave_chdir(before)
    end
  end
  def self.fchdir(number)
    return __fchdir(number, false) unless block_given?
    before = new(".")
    begin
      __fchdir(number, true)
      begin
        yield
      ensure
        __leave_fchdir(before.fileno)
      end
    ensure
      before.close
    end
  end
  def chdir
    if File::ALT_SEPARATOR # Windows has no descriptors for directories
      return Dir.chdir(path) unless block_given?
      return Dir.chdir(path) { yield }
    end
    return Dir.fchdir(fileno) unless block_given?
    Dir.fchdir(fileno) { yield }
  end
  def each
    return to_enum(:each) unless block_given?
    rewind
    while name = read
      yield name
    end
    self
  end
  def each_child
    return to_enum(:each_child) unless block_given?
    rewind
    while name = read
      yield name unless name == "." || name == ".."
    end
    self
  end
  def children; names = []; each_child { |name| names << name }; names; end
end
# The class of ARGF. ArgumentFiles.cs has the rest, and renames it.
class ArgumentFiles
  include Enumerable
  def to_s; "ARGF"; end
  alias inspect to_s
  def filename; __next; __name; end
  alias path filename
  def file; __next; __current; end
  def to_io; __next; __current.public_send(:to_io); end
  def fileno; __opened("no stream").public_send(:fileno); end
  alias to_i fileno
  def pos; __opened("no stream to tell").public_send(:pos); end
  alias tell pos
  def pos=(position); __opened("no stream to set position").public_send(:pos=, position); end
  def seek(*args); __opened("no stream to seek").public_send(:seek, *args); end
  def rewind
    file = __opened("no stream to rewind")
    lines = file.public_send(:lineno)
    result = file.public_send(:rewind)
    self.lineno -= lines
    result
  end
  def __opened(message); __next ? __current : raise(ArgumentError, message); end

  def eof?; __next; raise IOError, "ARGF is not opened for reading" unless __current; __current.public_send(:eof?); end
  alias eof eof?
  def closed?; __next; __current.public_send(:closed?); end
  def close
    __next
    input = __input?
    __leave
    __restart if input
    self.lineno = 0
    self
  end
  def skip; __leave if __file?; self; end

  def binmode; __binary; __next; __current.public_send(:binmode); self; end
  def external_encoding; __next ? __current.public_send(:external_encoding) : @external || Encoding.default_external; end
  def internal_encoding; __next ? __current.public_send(:internal_encoding) : @external ? @internal : Encoding.default_internal; end
  def set_encoding(*args, **options)
    __opened("no stream to set encoding").public_send(:set_encoding, *args, **options)
    __encodings(options.empty? ? args : [*args, options])
    @external = __current.public_send(:external_encoding)
    @internal = __current.public_send(:internal_encoding)
    self
  end

  # What the block gives for the current file, or for the next one that gives anything
  def __first
    while __next
      result = yield __current
      return result unless result.nil? && __file?
      __leave
    end
  end
  def getc; __first { |file| file.public_send(:getc) }; end
  def getbyte; __first { |file| file.public_send(:getbyte) }; end
  def readchar; getc || raise(EOFError, "end of file reached"); end
  def readbyte; getbyte || raise(EOFError, "end of file reached"); end
  def read(length = nil, buffer = nil)
    raise ArgumentError, "negative length #{length} given" if length && length < 0
    buffer&.clear
    result = buffer
    while __next
      part = length ? __current.public_send(:read, length) : __current.public_send(:read)
      if part && result
        result << part
      elsif part
        result = part
      end
      if part.nil? || length.nil?
        break if __input?
        __leave
      else
        length -= part.bytesize
        break if length <= 0
      end
    end
    result
  end
  def readpartial(length, buffer = nil); __part(buffer, true) { |file| file.public_send(:readpartial, length) }; end
  def read_nonblock(length, buffer = nil, exception: true)
    raise ArgumentError, "expected true or false as exception: #{exception.inspect}" unless true == exception || false == exception
    __part(buffer, exception) { |file| file.public_send(:read_nonblock, length, exception: exception) || raise(EOFError) }
  end
  def __part(buffer, exception)
    if ended = !__next
      exception = true # as in CRuby
    else
      begin
        part = yield __current
        return buffer && part != :wait_readable ? buffer.clear << part : part
      rescue EOFError
        ended = __input?
        __leave unless ended
        ended ||= argv.empty?
      end
    end
    buffer&.clear
    return buffer || +"" unless ended
    exception ? raise(EOFError, "end of file reached") : nil
  end
  def readlines(*args, **options)
    before = lineno
    all = []
    while __next
      all.concat(__current.public_send(:readlines, *args, **options))
      __input? ? __used : __leave
      self.lineno = before + all.size
    end
    __restart
    all
  end
  alias to_a readlines

  # Not if the block went on to the next file
  def __reads?(file); file.equal?(__current) && !(file.respond_to?(:closed?) && file.public_send(:closed?)); end
  def __each_file
    while __next
      file = __current
      yield file
      __input? ? __used : __file? && file.equal?(__current) && __leave
    end
    self
  end
  def each_line(*args, **options)
    return to_enum(:each_line, *args, **options) unless block_given?
    __each_file do |file|
      file.public_send(:each_line, *args, **options) do |line|
        self.lineno += 1
        yield line
        break unless __reads?(file)
      end
    end
  end
  alias each each_line
  def each_byte
    return to_enum(:each_byte) unless block_given?
    __each_file { |file| file.public_send(:each_byte) { |byte| yield byte; break unless __reads?(file) } }
  end
  def each_char
    return to_enum(:each_char) unless block_given?
    __each_file { |file| file.public_send(:each_char) { |char| yield char; break unless __reads?(file) } }
  end
  def each_codepoint
    return to_enum(:each_codepoint) unless block_given?
    __each_file { |file| file.public_send(:each_codepoint) { |code| yield code; break unless __reads?(file) } }
  end

  def to_write_io
    __writer || raise(IOError, IO === __current && __current.closed? ? "closed stream" : "not opened for writing")
  end
  def write(*texts); to_write_io.public_send(:write, *texts); end
  def print(*values); to_write_io.public_send(:print, *values); nil; end
  def puts(*values); to_write_io.public_send(:puts, *values); nil; end
  def printf(*values); to_write_io.public_send(:printf, *values); nil; end
  def putc(char); to_write_io.public_send(:putc, char); char; end
end
class IO
  def self.new(*args, **options)
    Primitive.warn "#{self}::new() does not take block; use #{self}::open() instead" if block_given?
    super(*args, **options)
  end
  def self.for_fd(number, mode = nil, **options); new(number, mode, **options); end
  def self.open(*args, **options)
    io = new(*args, **options)
    return io unless block_given?
    begin
      yield io
    ensure
      begin
        io.__send__(:close)
      rescue IOError => e
        raise unless e.message == "closed stream"
      end
    end
  end
  def self.copy_stream(from, to, length = nil, offset = nil)
    # source and target are nil for objects that only have methods like an IO
    source, target, length, offset, ours, ours_too = __copy_ends(from, to, length, offset)
    total = 0
    begin
      raise ArgumentError, "cannot specify src_offset for non-IO" if offset && !source
      partial = source || from.respond_to?(:readpartial)
      size = source && target ? 65536 : 16384
      until length == 0
        size = length if length && length < size
        if !source
          part = "".b
          break if (partial ? from.readpartial(size, part) : from.read(size, part)).nil? && !partial
        elsif offset
          part = source.pread(size, offset)
          offset += part.bytesize
        else
          part = source.__read_bytes(size)
        end
        written = target ? target.__write_bytes(part) : to.write(part)
        total += written
        length -= written if length
        break if !partial && part.empty?
      end
    rescue EOFError
      # the end of the source
    ensure
      source.close if ours
      target.close if ours_too
    end
    total
  end
  def self.popen(*command)
    io = __popen(*command)
    return io unless block_given?
    begin
      yield io
    ensure
      io.__abandon || io.close
    end
  end
  def self.pipe(*encodings, **options)
    raise ArgumentError, "wrong number of arguments (given #{encodings.size}, expected 0..2)" if encodings.size > 2
    reads, writes = __pipe
    source = new(reads, File::BINARY == 0 ? "r" : "rt") # on Windows, \r\n always becomes \n here
    target = new(writes, "w")
    source.set_encoding(*encodings, **options.except(:binmode, :textmode)) if encodings[0]
    if options[:binmode]
      source.binmode unless encodings[0]
      target.binmode
    end
    target.sync = true
    both = [source, target]
    return both unless block_given?
    begin
      yield both
    ensure
      source.close
      target.close
    end
  end
  Primitive.for_caller singleton_class, def self.foreach(*args, **options)
    raise ArgumentError, "wrong number of arguments (given 0, expected 1..3)" if args.empty?
    return to_enum(:foreach, *args, **options) unless block_given?
    io, rule = __open_lines(args, options)
    begin
      while $_ = line = io.__next_line(rule)
        yield line
      end
    ensure
      io.close
    end
    nil
  end
  def each_line(*args, **options)
    return to_enum(:each_line, *args, **options) unless block_given?
    rule = __line_rule(*args, **options)
    while line = __next_line(rule)
      yield line
    end
    self
  end
  def each_byte
    return to_enum(:each_byte) unless block_given?
    while byte = getbyte
      yield byte
    end
    self
  end
  def each_char
    return to_enum(:each_char) unless block_given?
    while char = getc
      yield char
    end
    self
  end
  def each_codepoint
    return to_enum(:each_codepoint) unless block_given?
    while char = getc
      yield char.ord
    end
    self
  end
  alias each each_line
end
class IO::Buffer
  def self.for(string)
    buffer, locked = __for(string, block_given?)
    return buffer unless block_given?
    begin
      yield buffer
    ensure
      __unlock(locked)
      buffer.free
    end
  end
  def self.string(length)
    string = __string(length)
    raise LocalJumpError, "no block given" unless block_given?
    self.for(string) { |buffer| yield buffer }
    string
  end
  def locked
    __lock
    begin
      raise LocalJumpError, "no block given" unless block_given?
      yield self
    ensure
      __unlock
    end
  end
  def each(*types)
    return to_enum(:each, *types) unless block_given?
    type, offset, count, size = __elements(*types)
    while count > 0
      yield offset, __get_value(type, offset)
      offset += size
      count -= 1
    end
    self
  end
  def each_byte(*range)
    return to_enum(:each_byte, *range) unless block_given?
    offset, count = __bytes(*range)
    while count > 0
      yield __get_value(:U8, offset)
      offset += 1
      count -= 1
    end
    self
  end
end
module Kernel
  def open(*args, **options)
    raise ArgumentError, "wrong number of arguments (given 0, expected 1..3)" if args.empty?
    unless args[0].respond_to?(:to_open)
      args[0] = File.path(args[0]) # an Integer is no descriptor here
      return File.open(*args, **options) unless block_given?
      return File.open(*args, **options) { |io| yield io }
    end
    io = args[0].__send__(:to_open, *args.drop(1), **options)
    return io unless block_given?
    begin
      yield io
    ensure
      io.close if io.respond_to?(:close)
    end
  end
end
[Integer, Float, TrueClass, FalseClass].each { |c| c.alias_method(:inspect, :to_s) }
[Integer, Float, Symbol, NilClass, TrueClass, FalseClass].each { |c| c.singleton_class.undef_method(:new) }
# CRuby has one function for each of these groups, so their Method objects are equal
[
  [BasicObject, %i[== equal?]],
  [Kernel, %i[enum_for to_enum]],
  [Enumerable, %i[collect map], %i[collect_concat flat_map], %i[detect find], %i[entries to_a], %i[filter find_all select], %i[include? member?],
    %i[inject reduce]],
  [Array, %i[collect map], %i[collect! map!], %i[detect find], %i[filter select], %i[filter! select!], %i[find_index index]],
  [String, %i[next succ], %i[next! succ!], %i[to_s to_str]],
  [Symbol, %i[== ===], %i[[] slice], %i[length size], %i[next succ]],
  [Integer, %i[% modulo], %i[== ===], %i[next succ]],
  [Float, %i[% modulo], %i[== ===]],
  [Rational, %i[/ quo], %i[abs magnitude]],
  [Complex, %i[/ quo], %i[abs magnitude], %i[angle arg phase], %i[conj conjugate], %i[imag imaginary], %i[rect rectangular]],
  [Complex.singleton_class, %i[rect rectangular]],
  [Numeric, %i[angle arg phase], %i[rect rectangular]],
  [Module, %i[class_eval module_eval], %i[class_exec module_exec]],
  [FalseClass, %i[^ |]],
  [Range, %i[entries to_a]],
  [Enumerator::ArithmeticSequence, %i[== === eql?]],
  [Set, %i[<< add], %i[=== include?], %i[inspect to_s]],
  [Encoding, %i[name to_s]],
  [Thread::Queue, %i[deq pop shift]],
  [Thread::SizedQueue, %i[<< enq push]],
  [Enumerator, %i[each_with_object with_object]],
  [Enumerator::Lazy, %i[_enumerable_collect _enumerable_map], %i[_enumerable_filter _enumerable_find_all _enumerable_select],
    %i[chunk chunk_while slice_after slice_before slice_when], %i[collect map], %i[collect_concat flat_map], %i[enum_for to_enum],
    %i[filter find_all select]],
].each { |c, *groups| groups.each { |names| Primitive.same_methods(c, *names) } }
