"""Prints a random program (argument: seed) that asks for its stack at many places, runs that until .NET has optimised it and says
when a stack differs from the first one. See run.py."""
import random, sys

r = random.Random(int(sys.argv[1]))
out = []
names = []


def var(vs):
    return r.choice(vs)


def expr(vs, d, ind):
    """An expression, possibly over several lines."""
    p = "\n" + "  " * (ind + 1)
    k = r.randrange(24 if d > 0 else 6)
    e = lambda: expr(vs, d - 1, ind + 1)
    if k == 0: return str(r.randrange(9))
    if k == 1: return var(vs)
    if k == 2: return "probe"
    if k == 3: return f"probe1({var(vs)})"
    if k == 4: return f"fail0({var(vs)})"
    if k == 5: return f"K.new({r.randrange(5)}).v"
    if k == 6: return f"probe1({e()})"
    if k == 7: return f"({e()} {r.choice('+-*')} {e()})"
    if k == 8: return f"({e()} {r.choice(['+', '-', '&', '|'])}{p}{e()})"
    if k == 9: return f"[{e()},{p}{e()}].sum"
    if k == 10: return f"[{e()}, {e()}]{r.choice(['.max', '.min', '.first', '.last', '.size'])}"
    if k == 11 and names:
        n, a, b = r.choice(names)
        args = ", ".join(e() for _ in range(r.randint(a, b)))
        return f"{n}({args})"
    if k == 12 and names:
        n, a, b = r.choice(names)
        args = (","+p).join(e() for _ in range(r.randint(a, b)))
        return f"{n}({args})"
    if k == 13: return f"(probe1({e()}) > {e()} ? {e()} : {e()})"
    if k == 14: return f"(probe1({e()}) == 3 ?{p}{e()} :{p}{e()})"
    if k == 15: return f"O.opt({e()})"
    if k == 16: return f"O.send(:opt, {e()}, {e()})"
    if k == 17: return f"PR.call({e()})"
    if k == 18: return f"LA.({e()})"
    if k == 19: return f"(O + {e()})"
    if k == 20: return f'"#{{{e()}}}{p}#{{probe}}".size'
    if k == 21: return f"{{ a: {e()},{p}b: {e()} }}[:{r.choice('ab')}]"
    if k == 22: return f"O.rest({', '.join(e() for _ in range(r.randrange(6)))})"
    return f"O.dm({e()})"


def body(vs, d, ind, last):
    vs = list(vs)
    s = "  " * ind
    for _ in range(r.randint(1, 3)):
        stmt(vs, d, ind)
    if last:
        out.append(s + r.choice([var(vs), expr(vs, 1, ind), "probe", "return " + expr(vs, 1, ind) if last == "m" else var(vs)]))


def stmt(vs, d, ind):
    s = "  " * ind
    k = r.randrange(17 if d > 0 else 4)
    if k == 0: out.append(s + expr(vs, 2, ind))
    elif k <= 3:
        n = f"v{len(vs)}_{ind}"
        out.append(f"{s}{n} = {expr(vs, 2, ind)}")
        vs.append(n)
    elif k == 4:
        n = f"a{ind}"
        out.append(f"{s}{r.choice(['', 'x = '])}[1, 2].{r.choice(['each', 'map', 'sum', 'select', 'each_with_index', 'reverse_each', 'flat_map', 'any?'])} {{ |{n}|")
        body(vs + [n], d - 1, ind + 1, True)
        out.append(s + "}")
    elif k == 5:
        n = f"t{ind}"
        out.append(f"{s}2.times do |{n}|")
        body(vs + [n], d - 1, ind + 1, True)
        out.append(s + "end")
    elif k == 6:
        n = f"y{ind}"
        out.append(f"{s}{r.choice(['', 'x = '])}{r.choice(['O.yo', 'O.yo2', 'O.bl', 'O.nest', 'O.ens'])} {{ |{r.choice([n, n + ' = 1', n + ', *z' + str(ind)])}|")
        body(vs + [n], d - 1, ind + 1, True)
        out.append(s + "}")
    elif k == 7:
        out.append(f"{s}if {expr(vs, 1, ind)} {r.choice(['>', '==', '<'])} {expr(vs, 1, ind)}")
        body(vs, d - 1, ind + 1, False)
        out.append(s + "else")
        body(vs, d - 1, ind + 1, False)
        out.append(s + "end")
    elif k == 8:
        n = f"w{ind}_{len(out)}"
        out.append(f"{s}{n} = 0")
        out.append(f"{s}while {n} < 2")
        body(vs, d - 1, ind + 1, False)
        out.append(f"{s}  {n} += 1")
        out.append(s + "end")
    elif k == 9:
        out.append(s + "begin")
        body(vs, d - 1, ind + 1, False)
        out.append(f"{s}  {r.choice(['nil + 1', 'nil.zork', 'nil.zork(1, 2)', 'raise %q(x)', '1 + nil', 'O.opt', 'O.zork(1, 2, 3, 4)', '[1].fetch(9)', 'Integer(%q(z))'])}")
        out.append(s + "rescue => e" + str(ind))
        out.append(f"{s}  note(e{ind}.backtrace)")
        out.append(s + "ensure")
        out.append(f"{s}  probe")
        out.append(s + "end")
    elif k == 10:
        n = f"h{ind}"
        out.append(f"{s}{{ 1 => 2, 3 => 4 }}.{r.choice(['each', 'map', 'select', 'each_pair', 'any?'])} {{ |k{ind}, {n}|")
        body(vs + [f"k{ind}", n], d - 1, ind + 1, True)
        out.append(s + "}")
    elif k == 11: out.append(f"{s}@i{r.randrange(2)} = {expr(vs, 2, ind)}")
    elif k == 12: out.append(f"{s}g{ind}, i{ind} = {expr(vs, 1, ind)}, {expr(vs, 1, ind)}")
    elif k == 13: out.append(f"{s}case {expr(vs, 1, ind)}\n{s}when 1 then {expr(vs, 1, ind)}\n{s}else\n{s}  {expr(vs, 1, ind)}\n{s}end")
    elif k == 14: out.append(f"{s}{r.choice(vs)}.then {{ |q{ind}| {expr(vs, 1, ind)} }}")
    elif k == 15: out.append(f"{s}[3, 1].sort_by {{ |q{ind}|\n{s}  {expr(vs + [f'q{ind}'], 1, ind)} }}")
    else: out.append(f"{s}1.step(3, 2) {{ |q{ind}|\n{s}  {expr(vs + [f'q{ind}'], 1, ind)} }}")


print("""NOTES = []
# The number of the node that a call is. Only code of the library knows Primitive, so this has a name as if it were there
NODE_ID = Object.class_eval("proc { |location| Primitive.node_id(location) }", "#{$LOAD_PATH.last}/node_id")
# with the number of the node that each call is, which tells the calls of a line apart
def note(t) = NOTES << t.take_while { |l| !l.to_s.include?("run_all") }.map { |l| l.to_s.sub(/^.*:(?=\\d+:)/, "") + " @#{NODE_ID.(l)}" }.join(" < ")
def probe = (note(caller_locations(0)); 3)
def probe1(x) = (note(caller_locations(1)); x.is_a?(Integer) ? x % 50 : 1)
def fail0(x) = (begin; x.zork; rescue => e; note(e.backtrace_locations); end; 2)
class K; attr_reader :v; def initialize(v)
  probe
  @v = v; end; end
class Obj
  def opt(a, b = probe) = probe1(a)
  def rest(*a) = probe1(a.size)
  def +(o) = probe1(o)
  def yo; yield 1; end
  def yo2
    a = yield probe
    a
  end
  def bl(&b) = b.call(probe)
  def nest = yo { |x| yield x }
  def ens
    yield 2
  ensure
    probe
  end
  define_method(:dm) { |x| probe1(x) }
end
O = Obj.new
PR = proc { |x = 1| probe1(x) }
LA = ->(x) { probe1(x) }""")
for i in range(r.randint(2, 4)):
    a = r.randint(0, 2)
    b = a + r.choice([0, 0, 1])
    ps = [f"p{j}" + (" = probe" if j >= a else "") for j in range(b)]
    out.append(f"def m{i}({', '.join(ps)})")
    out.append("  x = 1")
    body([f"p{j}" for j in range(b)] + ["x"], 2, 1, "m")
    out.append("end")
    names.append((f"m{i}", a, b))
print("\n".join(out))
calls = "; ".join(f"{n}({', '.join('1' * a)})" for n, a, b in names)
print(f"def run_all\n  {calls}\nrescue => e # such as an Array where only numbers go\n  note(e.backtrace_locations)\nend")
print("""def go
  NOTES.clear
  if ENV["HOT_FIBER"] then Fiber.new { run_all }.resume else run_all end
  NOTES.dup
end
first = go
bad = Hash.new(0)
rounds = (ENV["ROUNDS"] || 60).to_i
t = Process.clock_gettime(Process::CLOCK_MONOTONIC)
rounds.times {
  t2 = Process.clock_gettime(Process::CLOCK_MONOTONIC)
  40.times { |i| now = go; now.each_with_index { |l, k| bad["#{first[k]}\\n  -> #{l}"] += 1 if l != first[k] } if now != first; break if Process.clock_gettime(Process::CLOCK_MONOTONIC) - t2 > 0.1 }
  sleep 0.01
  break if Process.clock_gettime(Process::CLOCK_MONOTONIC) - t > 4
}
bad.first(5).each { |l, n| puts "#{n} times: #{l}" }
puts "#{bad.size} of #{first.size} differ" """)
