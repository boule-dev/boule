class Stack; include Enumerable; def initialize; @a = []; end; def push(x); @a << x; self; end; def each(&b) = @a.each(&b); end
s = Stack.new; 10.times { |i| s.push(i * 2) }
puts s.map { |x| x + 1 }.select(&:odd?).sum, s.sort_by { |x| -x }.first(3).inspect
h = Hash.new { |hh, k| hh[k] = [] }; %w[apple bob cat axe].each { |w| h[w[0]] << w }; p h
puts "%05.2f %s" % [3.14159, "x".center(5, "*")]; p "a1b22".scan(/\d+/), [3, 1, 2].sort { |a, b| b <=> a }
begin; raise ArgumentError, "x"; rescue => e; puts e.message; end
