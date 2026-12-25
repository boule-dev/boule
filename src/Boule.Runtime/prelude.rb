module Kernel
  def loop
    return to_enum(:loop) unless block_given?
    begin
      while true
        yield
      end
    rescue StopIteration => e
      e.result
    end
  end
  def tap; yield self; self; end
  def then; yield self; end
  def catch(tag = Object.new)
    r = nil
    begin
      r = yield tag
    rescue UncaughtThrowError => e
      raise unless e.tag.equal?(tag)
      r = e.value
    end
    r
  end
  def throw(tag, value = nil); raise UncaughtThrowError.new(tag, value); end
  def to_enum(m = :each, *args); Enumerator.new(self, m, args); end
  def enum_for(m = :each, *args); Enumerator.new(self, m, args); end
end
class StopIteration; def result; @result; end; def __set(r); @result = r; self; end; end
class UncaughtThrowError
  attr_reader :tag, :value
  def initialize(tag, value); super("uncaught throw #{tag.inspect}"); @tag = tag; @value = value; end
end
class KeyError; attr_accessor :key, :receiver; end
module Comparable
  def ==(o); r = (self <=> o); !r.nil? && r == 0; end
  def <(o); __c(o) < 0; end
  def >(o); __c(o) > 0; end
  def <=(o); __c(o) <= 0; end
  def >=(o); __c(o) >= 0; end
  def __c(o); (self <=> o) || raise(ArgumentError, "comparison of #{self.class} with #{o.nil? || o.is_a?(Numeric) ? o.inspect : o.class} failed"); end
  def between?(a, b); self >= a && self <= b; end
  def clamp(a, b = nil); a, b = a.begin, a.end if b.nil?; return a if a && self < a; return b if b && self > b; self; end
end
class Integer
  def times
    return to_enum(:times) unless block_given?
    i = 0
    while i < self
      yield i
      i += 1
    end
    self
  end
  def upto(n)
    return to_enum(:upto, n) unless block_given?
    i = self
    while i <= n
      yield i
      i += 1
    end
    self
  end
  def downto(n)
    return to_enum(:downto, n) unless block_given?
    i = self
    while i >= n
      yield i
      i -= 1
    end
    self
  end
  def allbits?(m); self & m == m; end
  def anybits?(m); self & m != 0; end
end
class Numeric
  def step(limit = nil, step = 1, by: nil, to: nil)
    return to_enum(:step, limit || to, by || step) unless block_given?
    step = by if by
    limit = to if to
    i = self
    if step > 0
      while limit.nil? || i <= limit
        yield i
        i += step
      end
    else
      while limit.nil? || i >= limit
        yield i
        i += step
      end
    end
    self
  end
  def nonzero?; zero? ? nil : self; end
end
module Enumerable
  def to_a; r = []; each { |*x| r << (x.size > 1 ? x : x[0]) }; r; end
  def entries; to_a; end
  def map; return to_enum(:map) unless block_given?; r = []; each { |*x| r << yield(*x) }; r; end
  def collect(&b); map(&b); end
  def flat_map; r = []; each { |x| v = yield(x); v.is_a?(Array) ? r.concat(v) : r << v }; r; end
  def select; return to_enum(:select) unless block_given?; r = []; each { |x| r << x if yield(x) }; r; end
  def filter(&b); select(&b); end
  def filter_map; r = []; each { |x| v = yield(x); r << v if v }; r; end
  def reject; r = []; each { |x| r << x unless yield(x) }; r; end
  def find; each { |x| return x if yield(x) }; nil; end
  def detect(&b); find(&b); end
  def find_index(v = nil); i = 0; each { |x| return i if block_given? ? yield(x) : x == v; i += 1 }; nil; end
  def each_with_index; return to_enum(:each_with_index) unless block_given?; i = 0; each { |x| yield x, i; i += 1 }; self; end
  def each_with_object(o); each { |x| yield x, o }; o; end
  def inject(init = (no = true; nil), op = nil, &b)
    if init.is_a?(Symbol) && op.nil? && b.nil? then op = init; no = true end
    acc = no ? nil : init
    first = no
    if op
      each { |x| if first then acc = x; first = false else acc = acc.__send__(op, x) end }
    else
      each { |x| if first then acc = x; first = false else acc = b.call(acc, x) end }
    end
    acc
  end
  def reduce(*a, &b); inject(*a, &b); end
  def sum(init = 0); if block_given? then each { |x| init += yield(x) } else each { |x| init += x } end; init; end
  def count(*a); n = 0; if a.size > 0 then each { |x| n += 1 if x == a[0] } elsif block_given? then each { |x| n += 1 if yield(x) } else each { n += 1 } end; n; end
  def all?(*a); each { |x| return false unless a.size > 0 ? a[0] === x : block_given? ? yield(x) : x }; true; end
  def any?(*a); each { |x| return true if a.size > 0 ? a[0] === x : block_given? ? yield(x) : x }; false; end
  def none?(*a); each { |x| return false if a.size > 0 ? a[0] === x : block_given? ? yield(x) : x }; true; end
  def one?; count { |x| block_given? ? yield(x) : x } == 1; end
  def include?(v); each { |x| return true if x == v }; false; end
  def first(n = nil); if n then r = []; return r if n == 0; each { |x| r << x; break if r.size >= n }; r else each { |x| return x }; nil end; end
  def take(n); first(n); end
  def take_while; r = []; each { |x| return r unless yield(x); r << x }; r; end
  def drop_while; r = []; d = true; each { |x| d = false if d && !yield(x); r << x unless d }; r; end
  def drop(n); to_a.drop(n); end
  def reverse_each; return to_a.reverse_each unless block_given?; to_a.reverse_each { |x| yield x }; self; end
  def group_by; h = {}; each { |x| (h[yield(x)] ||= []) << x }; h; end
  def partition; a = []; b = []; each { |x| yield(x) ? a << x : b << x }; [a, b]; end
  def min(n = nil); return sort.first(n) if n; r = nil; f = true; each { |x| if f || (block_given? ? yield(x, r) : x <=> r) < 0 then r = x; f = false end }; r; end
  def max(n = nil); return sort.reverse.first(n) if n; r = nil; f = true; each { |x| if f || (block_given? ? yield(x, r) : x <=> r) > 0 then r = x; f = false end }; r; end
  def minmax; [min, max]; end
  def min_by; r = nil; k = nil; f = true; each { |x| v = yield(x); if f || (v <=> k) < 0 then r = x; k = v; f = false end }; r; end
  def max_by; r = nil; k = nil; f = true; each { |x| v = yield(x); if f || (v <=> k) > 0 then r = x; k = v; f = false end }; r; end
  def sort(&b); b ? to_a.__sortb(&b) : to_a.__sort; end
  def sort_by; map { |x| [yield(x), x] }.__sortb { |a, b| a[0] <=> b[0] }.map { |x| x[1] }; end
  def uniq; return to_a.__uniq unless block_given?; h = {}; each { |x| k = yield(x); h[k] = x unless h.key?(k) }; h.values; end
  def tally; h = {}; each { |x| h[x] = (h[x] || 0) + 1 }; h; end
  def zip(*o); o = o.map(&:to_a); i = -1; map { |x| i += 1; [x, *o.map { |y| y[i] }] }; end
  def each_slice(n); return to_enum(:each_slice, n) unless block_given?; b = []; each { |x| b << x; if b.size == n then yield b; b = [] end }; yield b unless b.empty?; self; end
  def each_cons(n); return to_enum(:each_cons, n) unless block_given?; b = []; each { |x| b = b.size == n ? b.drop(1) << x : b + [x]; yield b if b.size == n }; self; end
  def to_h(&b); h = {}; each { |*x| x = x[0] if x.size == 1; x = b.call(*x) if b; h[x[0]] = x[1] }; h; end
  def to_set; Set.new(to_a); end
  def chunk_while; r = []; c = []; each { |x| if c.empty? || yield(c.last, x) then c << x else r << c; c = [x] end }; r << c unless c.empty?; r; end
  def cycle; return to_enum(:cycle) unless block_given?; a = to_a; loop { a.each { |x| yield x } }; end
  def lazy; Enumerator::Lazy.new(self); end
end
class Array
  def each
    return to_enum(:each) unless block_given?
    i = 0
    while i < size
      yield self[i]
      i += 1
    end
    self
  end
  def cycle; return to_enum(:cycle) unless block_given?; loop { i = 0; while i < size; yield self[i]; i += 1; end }; end
  def each_index; i = 0; while i < size; yield i; i += 1; end; self; end
  def reverse_each; return to_enum(:reverse_each) unless block_given?; i = size - 1; while i >= 0; yield self[i]; i -= 1; end; self; end
  def map
    return to_enum(:map) unless block_given?
    r = []
    i = 0
    while i < size
      r << yield(self[i])
      i += 1
    end
    r
  end
  def map!; i = 0; while i < size; self[i] = yield(self[i]); i += 1; end; self; end
  def select!; replace(select { |x| yield x }); end
  def reject!; n = size; replace(reject { |x| yield x }); n == size ? nil : self; end
  def delete_if; replace(reject { |x| yield x }); end
  def keep_if; replace(select { |x| yield x }); end
  def sort!(&b); replace(sort(&b)); end
  def sort_by!(&b); replace(sort_by(&b)); end
  def uniq!; n = size; replace(uniq); n == size ? nil : self; end
  def compact!; n = size; replace(compact); n == size ? nil : self; end
  def shuffle; dup; end
  def sample; self[rand(size)]; end
  def index(v = nil, &b); find_index(v, &b); end
  def delete(v); n = size; replace(reject { |x| x == v }); n == size ? nil : v; end
  def fill(v); i = 0; while i < size; self[i] = v; i += 1; end; self; end
  def values_at(*i); i.map { |x| self[x] }; end
  def fetch(i, *d); return self[i] if i < size && i >= -size; return yield(i) if block_given?; return d[0] if d.size > 0; raise IndexError, "index #{i} outside of array bounds: #{-size}...#{size}"; end
  def combination(n, &b); r = __comb(n); b ? r.each(&b) : r.each; end
  def permutation(n = size, &b); r = __perm(n); b ? r.each(&b) : r.each; end
  def assoc(k); find { |x| x[0] == k }; end
  def bsearch; l = 0; h = size; while l < h; m = (l + h) / 2; if yield(self[m]) then h = m else l = m + 1 end; end; self[l]; end
  def none?(*a, &b); super; end
end
class Hash
  include Enumerable
  def each
    return to_enum(:each) unless block_given?
    i = 0
    while i < __n
      yield [__k(i), __v(i)] if __live(i)
      i += 1
    end
    self
  end
  def each_pair(&b); each(&b); end
  def each_key; each { |k, v| yield k }; self; end
  def each_value; each { |k, v| yield v }; self; end
  def map; r = []; each { |k, v| r << yield(k, v) }; r; end
  def any?; return !empty? unless block_given?; each { |k, v| return true if yield(k, v) }; false; end
  def all?; each { |k, v| return false unless yield(k, v) }; true; end
  def count; return size unless block_given?; n = 0; each { |k, v| n += 1 if yield(k, v) }; n; end
  def find; each { |k, v| return [k, v] if yield(k, v) }; nil; end
  def select; h = {}; each { |k, v| h[k] = v if yield(k, v) }; h; end
  def filter(&b); select(&b); end
  def reject; h = {}; each { |k, v| h[k] = v unless yield(k, v) }; h; end
  def partition; a = []; b = []; each { |k, v| yield(k, v) ? a << [k, v] : b << [k, v] }; [a, b]; end
  def min_by; super { |x| yield x[0], x[1] }; end
  def max_by; super { |x| yield x[0], x[1] }; end
  def sort_by; to_a.sort_by { |x| yield x[0], x[1] }; end
  def sum(i = 0); each { |k, v| i += yield(k, v) }; i; end
  def transform_values; h = {}; each { |k, v| h[k] = yield v }; h; end
  def transform_keys; h = {}; each { |k, v| h[yield k] = v }; h; end
  def merge(*os); h = dup; os.each { |o| o.each { |k, v| h[k] = block_given? && h.key?(k) ? yield(k, h[k], v) : v } }; h; end
  def merge!(*os); os.each { |o| o.each { |k, v| self[k] = block_given? && key?(k) ? yield(k, self[k], v) : v } }; self; end
  def update(o); merge!(o); end
  def fetch(k, *d)
    return self[k] if key?(k)
    return yield(k) if block_given?
    return d[0] if d.size > 0
    raise KeyError, "key not found: #{k.inspect}"
  end
  def delete(k); return yield(k) if block_given? && !key?(k); __del(k); end
  def delete_if; keys.each { |k| __del(k) if yield(k, self[k]) }; self; end
  def value?(v); values.include?(v); end
  def key(v); each { |k, x| return k if x == v }; nil; end
  def invert; h = {}; each { |k, v| h[v] = k }; h; end
  def slice(*ks); h = {}; ks.each { |k| h[k] = self[k] if key?(k) }; h; end
  def except(*ks); reject { |k, v| ks.include?(k) }; end
  def values_at(*ks); ks.map { |k| self[k] }; end
  def to_h; return super if block_given?; self; end
  def sort(&b); to_a.sort(&b); end
  def compact; reject { |k, v| v.nil? }; end
  def group_by; h = {}; each { |k, v| (h[yield(k, v)] ||= []) << [k, v] }; h; end
end
class Range
  def each
    return to_enum(:each) unless block_given?
    i = self.begin
    e = self.end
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
    else
      return self if (i <=> e) > 0 && i.size >= e.size
      while true
        break if exclude_end? && i == e
        yield i
        break if i == e || i.size > e.size
        i = i.succ
      end
    end
    self
  end
  def first(n = nil); n ? super(n) : self.begin; end
  def last(n = nil); n ? to_a.last(n) : self.end; end
  def size; return Float::INFINITY if self.end.nil?; n = self.end - self.begin; n += 1 unless exclude_end?; n < 0 ? 0 : n; end
  def count(*a, &b); a.empty? && !b && self.begin.is_a?(Integer) ? size : super; end
  def min(*a, &b); a.empty? && !b ? (size == 0 ? nil : self.begin) : super; end
  def max(*a, &b); a.empty? && !b ? (size == 0 ? nil : exclude_end? ? self.end - 1 : self.end) : super; end
  def sum(i = 0); return super unless !block_given? && self.begin.is_a?(Integer); n = size; i + n * (self.begin + max.to_i) / 2; end
  def step(n); return to_enum(:step, n) unless block_given?; i = self.begin; while self.end.nil? || (exclude_end? ? i < self.end : i <= self.end); yield i; i += n; end; self; end
  def %(n); step(n); end
end
class Regexp
  def match(s, pos = 0); m = __match(s, pos); return m unless m && block_given?; yield m; end
  def ~; self =~ $_; end
end
class MatchData; def deconstruct; captures; end; def deconstruct_keys(k); h = {}; named_captures.each { |a, b| h[a.to_sym] = b }; h; end; end
class String
  def match(r, pos = 0, &b); (r.is_a?(String) ? Regexp.new(r) : r).match(self, pos, &b); end
  def __each_match(r)
    r = __rx(r)
    p = 0
    n = bytesize
    while p <= n
      m = __at(r, p)
      break unless m
      yield m
      p = m.__e > m.__b ? m.__e : m.__e + __clen(m.__e)
    end
  end
  def gsub(r, t = (nt = true; nil), &b)
    return to_enum(:gsub, r) if nt && !b
    return(__gs(__rx(r), t, true) || dup) if t.is_a?(String)
    __subb(r, t, false, &b)
  end
  def sub(r, t = nil, &b)
    return(__gs(__rx(r), t, false) || dup) if t.is_a?(String)
    __subb(r, t, true, &b)
  end
  def __subb(r, h, once)
    o = +""
    l = 0
    lm = nil
    __each_match(r) { |m| lm = m; o << __bs(l, m.__b) << (h ? h[m[0]] : yield(m[0])).to_s; l = m.__e; break if once }
    __setlast(lm)
    o << __bs(l, bytesize)
  end
  def gsub!(*a, &b); o = gsub(*a, &b); return nil if o == self && !$~; replace(o); end
  def sub!(*a, &b); o = sub(*a, &b); return nil unless $~; replace(o); end
  def scan(r)
    return __scan(__rx(r)) unless block_given?
    lm = nil
    __each_match(r) { |m| lm = m; m.size == 1 ? yield(m[0]) : yield(m.captures) }
    __setlast(lm)
    self
  end
  alias __split split
  def split(r = nil, lim = 0)
    return __split(r, lim) unless r.is_a?(Regexp)
    return __split("", lim) if r.source == "" && lim == 0
    a = []; l = 0; p = 0; n = bytesize
    return a if n == 0
    return [self] if lim == 1
    while p <= n && (lim <= 0 || a.size < lim - 1)
      m = __at(r, p)
      break unless m
      if m.__e == m.__b
        break if m.__b >= n
        if m.__b == l then p = l + __clen(l); m2 = __at(r, p); break if !m2; if m2.__b >= n && m2.__e == m2.__b then break end; m = m2 end
      end
      a << __bs(l, m.__b); a.concat(m.captures.compact) if m.size > 1; l = m.__e; p = m.__e == m.__b ? m.__e : m.__e
    end
    a << __bs(l, n)
    a.pop while lim == 0 && a.size > 0 && a.last.empty?
    a
  end
  alias __aref []
  def [](i, *r); return __aref(i, *r) unless i.is_a?(Regexp); m = i.match(self); m && m[r.size > 0 ? r[0] : 0]; end
  def slice(*a); self[*a]; end
  def slice!(*a); r = self[*a]; return nil if r.nil?; if a[0].is_a?(Regexp) then m = $~; replace(m.pre_match + m.post_match) else self[*a] = "" end; r; end
  alias __index index
  def index(r, pos = 0); pos += size if pos < 0; return nil if pos < 0; return __index(r, pos) unless r.is_a?(Regexp); m = r.match(self, pos); m && m.begin(0); end
  alias __sw start_with?
  def start_with?(*a); a.any? { |x| x.is_a?(Regexp) ? (m = x.match(self)) && m.begin(0) == 0 : __sw(x) }; end
  def partition(r); m = match(__rx(r)); m ? [m.pre_match, m[0], m.post_match] : [dup, "", ""]; end
  def rpartition(r); i = rindex(r); i ? [self[0, i], self[i, r.size], self[(i + r.size)..]] : ["", "", dup]; end
  def each_char; return to_enum(:each_char) unless block_given?; chars.each { |c| yield c }; self; end
  def each_byte; bytes.each { |c| yield c }; self; end
  def each_line; lines.each { |c| yield c }; self; end
  def upto(e); i = self; while true; yield i; break if i == e || i.size > e.size; i = i.succ; end; self; end
  def eql?(o); o.is_a?(String) && self == o; end
end
class Enumerator
  include Enumerable
  class Yielder
    def initialize(&b); @b = b; end
    def <<(x); @b.call(x); self; end
    def yield(*x); @b.call(*x); end
    def call(*x); @b.call(*x); end
  end
  def initialize(o = nil, m = nil, args = [], &b); @o = o; @m = m; @args = args; @b = b; end
  def each(&b)
    return self unless b
    @b ? @b.call(Yielder.new(&b)) : @o.__send__(@m, *@args, &b)
  end
  def with_index(off = 0); return to_enum(:with_index, off) unless block_given?; i = off - 1; each { |x| yield(x, i += 1) }; end
  def each_with_index(&b); return to_enum(:with_index, 0) unless b; with_index(0, &b); end
  def with_object(o); each { |x| yield x, o }; o; end
  def __fill
    return if @buf
    @f ||= Fiber.new { r = each { |*x| Fiber.yield([x.size > 1 ? x : x[0]]) }; @done = [r]; nil }
    v = @done ? nil : @f.resume
    raise StopIteration.new("iteration reached an end").__set(@done[0]) if @done
    @buf = v
  end
  def next; __fill; v = @buf[0]; @buf = nil; v; end
  def peek; __fill; @buf[0]; end
  def rewind; @f = @buf = @done = nil; self; end
  def size; nil; end
  def inspect; @b ? "#<Enumerator: #<Enumerator::Generator>:each>" : "#<Enumerator: #{@o.inspect}:#{@m}#{@args.empty? ? "" : "(" + @args.map(&:inspect).join(", ") + ")"}>"; end
  class Lazy
    include Enumerable
    def initialize(src, &step); @src = src; @step = step; end
    def each(&b); s = @step; s ? @src.each { |x| s.call(b, x) } : @src.each(&b); self; end
    def map(&f); Lazy.new(self) { |y, x| y.call(f.call(x)) }; end
    def select(&f); Lazy.new(self) { |y, x| y.call(x) if f.call(x) }; end
    def reject(&f); Lazy.new(self) { |y, x| y.call(x) unless f.call(x) }; end
    def take_while(&f); s = self; Lazy.new(Enumerator.new { |y| s.each { |x| break unless f.call(x); y << x } }); end
    def first(n = nil); return super() unless n; r = []; return r if n == 0; each { |x| r << x; break if r.size >= n }; r; end
    def take(n); s = self; Lazy.new(Enumerator.new { |y| i = 0; s.each { |x| break if i >= n; y << x; i += 1; break if i >= n } }); end
    def force; to_a; end
    def lazy; self; end
  end
end
class Struct
  include Enumerable
  def self.new(*names, keyword_init: false, &b)
    c = Class.new(self)
    c.define_singleton_method(:members) { names }
    c.define_singleton_method(:new) { |*a, **kw, &blk| o = allocate; o.__send__(:initialize, *a, **kw, &blk); o }
    names.each { |n| c.attr_accessor n }
    c.class_eval(&b) if b
    c
  end
  def initialize(*a, **kw)
    ms = self.class.members
    raise ArgumentError, "struct size differs" if a.size > ms.size
    if a.empty? && !kw.empty? then ms.each { |m| instance_variable_set("@#{m}", kw[m]) } else i = 0; ms.each { |m| instance_variable_set("@#{m}", a[i]); i += 1 } end
  end
  def members; self.class.members; end
  def to_a; members.map { |m| instance_variable_get("@#{m}") }; end
  def deconstruct; to_a; end
  def each(&b); to_a.each(&b); end
  def to_h; h = {}; members.each { |m| h[m] = __send__(m) }; h; end
  def ==(o); o.class == self.class && to_a == o.to_a; end
  def eql?(o); self == o; end
  def hash; to_a.hash; end
  def [](k); k.is_a?(Integer) ? to_a[k] : __send__(k); end
  def []=(k, v); __send__("#{k}=", v); end
  def inspect; "#<struct #{self.class.name ? self.class.name + " " : ""}#{members.map { |m| "#{m}=#{__send__(m).inspect}" }.join(", ")}>"; end
  def to_s; inspect; end
end
class Set
  include Enumerable
  def initialize(a = nil); @h = {}; a.each { |x| @h[x] = true } if a; end
  def self.[](*a); new(a); end
  def add(x); @h[x] = true; self; end
  def <<(x); add(x); end
  def add?(x); include?(x) ? nil : add(x); end
  def delete(x); @h.delete(x); self; end
  def include?(x); @h.key?(x); end
  def ===(x); include?(x); end
  def each(&b); @h.each_key(&b); self; end
  def size; @h.size; end
  def empty?; @h.empty?; end
  def |(o); Set.new(to_a + o.to_a); end
  def &(o); Set.new(to_a.select { |x| o.include?(x) }); end
  def -(o); Set.new(to_a.reject { |x| o.include?(x) }); end
  def ==(o); o.is_a?(Set) && size == o.size && all? { |x| o.include?(x) }; end
  def inspect; "#<Set: {#{to_a.map(&:inspect).join(", ")}}>"; end
  def to_s; inspect; end
  def subset?(o); all? { |x| o.include?(x) }; end
end
