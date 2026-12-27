using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Xunit;

namespace Boule.Tests;

/// <summary>.NET collections as Ruby's Array and Hash, and the other way round.</summary>
public class ContainerTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;

    static void Check(string expected, string code) => Assert.Equal(expected, Ruby.Eval(code).Inspect());

    static RubyException Fails(string code) => Assert.Throws<RubyException>(() => Ruby.Eval(code));

    /// <summary>Runs code on a Ruby object and on a .NET one: result, error and final content must be the same.</summary>
    static void SameAsRuby(string literal, string plain, object net, string code)
    {
        const string run = """
            def run_on(x, code)
              r = begin
                v = eval("->(x) { #{code} }").call(x)
                v = v.equal?(x) ? :receiver : v.is_a?(Enumerator) ? [:enumerator, v.size, v.to_a] : v
                v.inspect
              rescue => e
                # a frozen object is part of the message
                [e.class, e.message[/.*modify frozen/] || e.message.gsub(/DotNet::\S+/, "Array")].inspect
              end
              [r, x.PLAIN.inspect]
            end
            """;
        Ruby.Eval(run.Replace("PLAIN", plain));
        Ruby.SetGlobal("$net", net);
        Ruby.SetGlobal("$code", code);
        Assert.Equal(
            $"{code} => {Ruby.Eval($"run_on({literal}, $code)").Inspect()}",
            $"{code} => {Ruby.Eval("run_on($net, $code)").Inspect()}"
        );
    }

    const string ArrayCode = """
        x & [1, 9]
        x * 2
        x * ","
        x + [4]
        [4] + x
        x - [1]
        [1, 5] - x
        x | [7]
        x <=> [3, 1, 3]
        [3, 1, 3] <=> x
        x == [3, 1, 2, 1]
        [3, 1, 2, 1] == x
        [[3, 1, 2, 1]] == [x]
        x != [3]
        x.eql?([3, 1, 2, 1])
        [3, 1, 2, 1].eql?(x)
        x.hash == [3, 1, 2, 1].hash
        { [3, 1, 2, 1] => :found }[x]
        { x => :found }[[3, 1, 2, 1]]
        x[1]
        x[-1]
        x[9]
        x[-9]
        x[1, 2]
        x[1..]
        x[1.9]
        x[9..]
        x[(0..).step(2)]
        x[1] = 7
        x[-1] = 7
        x[4] = 7
        x[6] = 7
        x[-9] = 7
        x[1, 2] = [7, 8, 9]
        x[1..2] = []
        x[0, 0] = 5
        x << 5
        x << 5 << 6
        x.all? { |v| v > 0 }
        x.any?(2)
        x.append(5, 6)
        x.assoc(1)
        x.at(-1)
        x.sort.bsearch { |v| v >= 2 }
        x.bsearch_index { |v| v <= 1 }
        x.clear
        x.collect { |v| v + 1 }
        x.collect! { |v| v + 1 }
        x.combination(2).to_a
        x.compact
        x.compact!
        x.concat([5], [6])
        x.concat(x)
        x.count
        x.count(1)
        x.cycle(2).to_a
        x.cycle(2) { |v| v }
        x.delete(1)
        x.delete(9) { :none }
        x.delete_at(1)
        x.delete_at(-1)
        x.delete_at(9)
        x.delete_if { |v| v == 1 }
        x.delete_if
        x.detect { |v| v < 3 }
        x.difference([1])
        x.dig(0)
        x.drop(1)
        x.drop_while { |v| v > 2 }
        x.dup
        x.dup << 1
        x.freeze.dup << 1
        x.freeze.clone << 1
        x.freeze.clone(freeze: false) << 1
        x.first(9)
        x.last(9)
        x.last(-1)
        x.take(-1)
        x.dig(0, 1)
        x.values_at(1..2, 0)
        x[1, 9]
        x[4, 1]
        x[5, 1]
        x[1, -1]
        x[-2..]
        x.slice(1..)
        x.push([8]).dig(-1, 0)
        x.sort_by! { |v| x.size - v }
        x.sort_by! { |v| x << 0 if x.size < 6; 1 }
        x.sort_by! { |v| break v }
        x.sort_by!
        x.sort! { |a, b| x.shift if x.size > 2; a <=> b }
        x.sort! { |a, b| x.unshift(8) if x.size < 6; b <=> a }
        x.uniq! { |v| x.shift if x.size > 2; v }
        x.fill { |i| x.pop if x.size > 2; i }
        x.sort! { |a, b| x << 1 if x.size < 6; a <=> b }
        x.select! { |v| x << 9 if x.size < 6; v != 1 }
        x.reject! { |v| raise "mine" if v == 2; true }
        x.map! { |v| raise "mine" if v == 2; 0 }
        catch(:t) { x.delete_if { |v| throw :t, 5 if v == 2; true } }
        Regexp.union(x.map(&:to_s))
        x.push([1].each).slice!(-1).class
        x.clone
        x.clone(freeze: true).frozen?
        x.each { |v| v }
        x.each
        x.each_index.to_a
        x.each_slice(2).to_a
        x.each_with_index.to_a
        x.each { |v| x.delete(1) if v == 3 }
        x.each { |v| break v if v == 1 }
        x.empty?
        x.fetch(0)
        x.fetch(9)
        x.fetch(9, :d)
        x.fetch_values(0, 1)
        x.fill(0)
        x.fill(0, 2)
        x.fill { |i| i * i }
        x.fill(0, 3, 3)
        x.filter { |v| v > 1 }
        x.filter!
        x.filter! { |v| v > 1 }
        x.filter! { |v| v > 0 }
        x.filter_map { |v| v * 2 if v > 1 }
        x.find { |v| v == 2 }
        x.find_index(1)
        x.first
        x.first(2)
        x.first(-1)
        x.flatten
        x.flatten!
        [x, [x]].flatten
        x.freeze.frozen?
        x.include?(2)
        x.index(1)
        x.index { |v| v == 1 }
        x.inject(:+)
        x.insert(1, 7, 8)
        x.insert(-2, 7)
        x.insert(6, 7)
        x.intersect?([1])
        x.intersection([1])
        x.join("-")
        [x].join("-")
        x.keep_if { |v| v == 1 }
        x.last
        x.last(2)
        x.length
        x.map { |v| v.to_s }
        x.map!(&:succ)
        x.max
        x.max(2)
        x.min
        x.minmax
        x.none?
        x.one?(3)
        x.pack("C*")
        x.partition { |v| v > 1 }
        x.permutation(2).first(3)
        x.pop
        x.pop(2)
        x.prepend(0)
        x.product([1, 2])
        [1, 2].product(x)
        x.push
        x.push(5, 6)
        x.push(1).pop
        x.rassoc(1)
        x.reject { |v| v == 1 }
        x.reject! { |v| v == 1 }
        x.reject! { |v| v == 9 }
        x.repeated_combination(1).to_a
        x.repeated_permutation(1).to_a
        x.replace([1])
        x.replace(x)
        x.replace(5)
        x.reverse
        x.reverse!
        x.reverse_each.to_a
        x.rfind { |v| v == 1 }
        x.rindex(1)
        x.rotate
        x.rotate!(2)
        x.sample(random: Random.new(1))
        x.select { |v| v == 1 }
        x.select! { |v| v == 1 }
        x.select! { |v| break :left if v == 2; v == 1 }
        x.shift
        x.shift(2)
        x.shuffle(random: Random.new(1))
        x.shuffle!(random: Random.new(1))
        x.size
        x.slice(1, 2)
        x.slice!(1, 2)
        x.slice!(0)
        x.sort
        x.sort { |a, b| b <=> a }
        x.sort!
        x.sort! { |a, b| b <=> a }
        x.sort_by { |v| -v }
        x.sort_by! { |v| -v }
        x.sum
        x.sum(0.5)
        x.take(2)
        x.take_while { |v| v > 2 }
        x.tally
        x.to_a + [1]
        x.each_with_index.to_h
        x.to_s
        "#{x}"
        [x, x].transpose
        x.union([9])
        x.uniq
        x.uniq!
        x.unshift(8, 9)
        x.values_at(0, -1, 9)
        x.zip(x)
        [1, 2].zip(x)
        a, (b, *c) = 0, x; [a, b, c]
        [*x, 1]
        [[x, 1]].each { |(a, b), c| break [a, b, c] }
        [x].each { |a, b| break [a, b] }
        case x when Array then :array end
        case x; in [a, *] then a; end
        case x; in Array => a then a.size; end
        x.is_a?(Array)
        x.is_a?(Enumerable)
        Array.new(x)
        x.respond_to?(:to_ary)
        x.freeze << 1
        x.freeze.map!(&:succ)
        x.freeze.sort!
        x.freeze.push
        x.method(:push).arity
        x.method(:[]).arity
        (Array.instance_methods - x.methods).sort
        """;

    public static TheoryData<string> ArrayLines => [.. ArrayCode.Split('\n')];

    [Theory]
    [MemberData(nameof(ArrayLines))]
    public void ListsBehaveLikeArrays(string code)
    {
        const string same = "[3, 1, 2, 1]";
        SameAsRuby(same, "to_a", new ArrayList { 3, 1, 2, 1 }, code);
        SameAsRuby(same, "to_a", new List<object> { 3L, 1L, 2L, 1L }, code);
        SameAsRuby(same, "to_a", new OnlyGeneric<object>([3, 1, 2, 1]), code);
        SameAsRuby(same, "to_a", new ObservableCollection<object> { 3, 1, 2, 1 }, code);
    }

    const string HashCode = """
        x["a"]
        x["z"]
        x["a"] = 5
        x["z"] = 5
        x.store("z", 5)
        x == {"b" => 2, "a" => 1}
        {"b" => 2, "a" => 1} == x
        x == {"a" => 1}
        x.eql?({"b" => 2, "a" => 1})
        {"b" => 2, "a" => 1}.eql?(x)
        x.hash == {"b" => 2, "a" => 1}.hash
        { {"a" => 1, "b" => 2} => :found }[x]
        { x => :found }[{"a" => 1, "b" => 2}]
        x < {"a" => 1, "b" => 2, "c" => 3}
        x >= {"a" => 1}
        x.any? { |k, v| v > 1 }
        x.all? { |k, v| v > 1 }
        x.assoc("a")
        x.clear
        x.compact
        x.compact!
        x.count
        x.count { |k, v| v > 1 }
        x.default
        x.delete("a")
        x.delete("z")
        x.delete("z") { |k| k * 2 }
        x.delete_if { |k, v| v == 1 }
        x.dig("a")
        x.dig("z", 1)
        x.dup
        x.dup.store("z", 1)
        x.freeze.dup.store("z", 1)
        x.freeze.clone.store("z", 1)
        x.any?
        x.any?(["a", 1])
        x.any? { true }
        x.each { |k, v| x.delete("b") }
        x.each { |k, v| x["b"] = 7; v }
        x.each_with_object([]) { |(k, v), l| x["b"] = 7; l << v }
        x.each { |*a| break a }
        x.each_pair { |a| break a }
        x.find { |a| break a }
        x.find(-> { :none }) { false }
        x.find
        x.detect { |k, v| v == 2 }
        x.fetch_values("a", "z")
        x.fetch_values("z") { |k| k * 2 }
        x.values_at
        x.slice
        x.merge!
        x.merge!({"a" => 3}, {"a" => 4, "c" => 5}) { |k, a, b| a * b }
        x.merge!({"c" => 3, "a" => 3}) { |k, a, b| break :left }
        x.merge!([1])
        x.transform_values! { |v| break :b if v == 2; 9 }
        x.transform_values! { |v| raise "mine" if v == 2; 9 }
        x.each { |k, v| v }
        x.each
        x.each { |k, v| x.delete(k) }
        x.each { |k, v| x[k] = v + 1 }
        x.each { |k, v| break v }
        x.each_pair.to_a
        x.each_key { |k| k }
        x.each_value.to_a
        x.each_with_index.map { |(k, v), i| [k, v, i] }
        x.each_with_object([]) { |(k, v), a| a << k }
        x.empty?
        x.except("a")
        x.fetch("a")
        x.fetch("z")
        x.fetch("z", 0)
        x.fetch("z") { |k| k * 2 }
        x.fetch_values("a", "b")
        x.filter_map { |k, v| k if v > 1 }
        x.find { |k, v| v == 2 }
        x.first
        x.first(1)
        x.flatten
        x.group_by { |k, v| v }
        x.has_value?(1)
        x.include?("a")
        x.invert
        x.keep_if { |k, v| v == 1 }
        x.key(2)
        x.key?("z")
        x.keys
        x.length
        x.map { |k, v| [k, v] }
        x.max_by { |k, v| v }
        x.merge({"c" => 3})
        x.merge({"a" => 3}) { |k, a, b| a + b }
        {"a" => 0}.merge(x)
        x.merge!({"c" => 3})
        x.merge!({"a" => 3}) { |k, a, b| a + b }
        x.min_by { |k, v| v }
        x.partition { |k, v| v > 1 }
        x.rassoc(2)
        x.rehash
        x.reject { |k, v| v == 1 }
        x.reject! { |k, v| v == 1 }
        x.reject! { |k, v| v == 9 }
        x.reject!
        x.replace({"q" => 1})
        x.select { |k, v| v == 1 }
        x.select! { |k, v| v == 1 }
        x.select! { |k, v| raise "stop" if v == 2; false }
        x.shift
        x.size
        x.slice("a", "z")
        x.sort_by { |k, v| -v }
        x.sum { |k, v| v }
        x.to_a
        x.to_h { |k, v| [v, k] }
        x.to_proc.call("a")
        x.to_s
        x.transform_keys(&:upcase)
        x.transform_keys!(&:upcase)
        x.transform_keys({"a" => "q"})
        x.transform_values { |v| v + 1 }
        x.transform_values! { |v| v + 1 }
        x.transform_values!.with_index { |v, i| v + i }
        x.update({"c" => 3})
        x.value?(2)
        x.values
        x.values_at("a", "z")
        ["a", "z"].map(&x)
        case x when Hash then :hash end
        x.is_a?(Hash)
        Hash(x)
        Hash[x]
        {**x}
        x.transform_keys(&:to_sym) in {a: Integer => n}; n
        x.freeze["a"] = 1
        x.freeze.delete("a")
        x.freeze.clear
        x.freeze.merge!({"c" => 1})
        x.respond_to?(:to_hash)
        (Hash.instance_methods - x.methods).sort
        """;

    public static TheoryData<string> HashLines => [.. HashCode.Split('\n')];

    [Theory]
    [MemberData(nameof(HashLines))]
    public void DictionariesBehaveLikeHashes(string code)
    {
        const string same = "{\"a\" => 1, \"b\" => 2}";
        SameAsRuby(same, "to_a.sort", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }, code);
        SameAsRuby(same, "to_a.sort", new Dictionary<object, object> { ["a"] = 1, ["b"] = 2 }, code);
        SameAsRuby(same, "to_a.sort", new SortedList { ["a"] = 1, ["b"] = 2 }, code);
        IDictionary<string, object> expando = new System.Dynamic.ExpandoObject();
        (expando["a"], expando["b"]) = (1, 2);
        SameAsRuby(same, "to_a.sort", expando, code);
    }

    [Fact]
    public void ChangesKeepWhatTheyDoNotTouch()
    {
        var a = new object();
        var list = new ArrayList { 2, 1L, (byte)3, a, 1.5f };
        Ruby.SetGlobal("$l", list);
        Ruby.Eval("$l.rotate!(2); $l.insert(1, 9); $l.reject! { |x| x == 1 }; $l.unshift('s')");
        Assert.Equal(["s", (byte)3, 9L, a, 1.5f, 2], list.ToArray());
        var d = new Hashtable { [1] = 1, ["k"] = (short)2 };
        Ruby.SetGlobal("$d", d);
        Check("[1, true, nil]", "[$d[1], $d.key?(1), $d[2]]");
        Ruby.Eval("$d.merge!({1 => 5, 'n' => 6}); $d.compact!");
        Assert.Equal(3, d.Count);
        Assert.Equal((5L, (short)2, 6L), (d[1], d["k"], d["n"]));
    }

    [Fact]
    public void StringsInCollectionsAreFrozen()
    {
        var d = new Dictionary<string, string> { ["a"] = "x", ["b"] = "é" };
        Ruby.SetGlobal("$d", d);
        foreach (var code in new[] { "$d.transform_values! { |v| v << '!' }", "$d.each_value { |v| v << '?' }", "$d['a'] << '!'" })
            Assert.True(Fails(code).IsA("FrozenError"), code);
        Ruby.Eval("$d.transform_values! { |v| v + '!' }; $d['a'] += '?'");
        Assert.Equal(("x!?", "é!"), (d["a"], d["b"]));
        foreach (var list in new IList[] { new List<string> { "b", "a" }, new ArrayList { "b", "a" } })
        {
            Ruby.SetGlobal("$l", list);
            foreach (var code in new[] { "$l[0] << 'x'", "$l.sort_by! { |s| s << '!' }", "$l.select! { |s| s << '?' }", "$l.first.upcase!", "$l.to_a[0] << 'x'" })
                Assert.True(Fails(code).IsA("FrozenError"), code);
            Ruby.Eval("$l[0] += 'x'; $l.sort_by! { |s| +s << '!' }");
            Assert.Equal(["a", "bx"], list.Cast<string>());
        }
    }

    [Fact]
    public void RubyStringsInCollectionsAreShared()
    {
        RubyString a = "a", b = "b", c = "c";
        foreach (var list in new IList[] { new List<RubyString> { c, a, b }, new ArrayList { c, a, b } })
        {
            Ruby.SetGlobal("$l", list);
            Ruby.Eval("$l[1] << '1'; $l.sort!; $l.select! { |s| s << '!'; !s.start_with?('b') }");
            Assert.Same(a, list[0]);
            Assert.Same(c, list[1]);
            foreach (var code in new[] { "$l.map! { |s| s }", "$l.fill { |i| $l[i] }", "$l.push($l.shift, $l[0]).pop", "$l.reverse!", "$l[0] = $l[0]" })
            {
                Ruby.Eval(code);
                Assert.Equal([a, c], list.Cast<object>().OrderBy(x => x.ToString()), ReferenceEqualityComparer.Instance);
            }
            Ruby.Eval("$l.sort!");
            Ruby.Eval("$l.each { |s| s.replace(s[0]) }; $l.map! { |s| s }");
            Assert.Equal(["a", "c"], list.Cast<object>().Select(x => x.ToString()));
        }
        var d = new Dictionary<string, object> { ["k"] = a };
        Ruby.SetGlobal("$d", d);
        Ruby.Eval("$d['q'] = $d['k']; $d.transform_values! { |v| v }; $d['n'] = +'new'");
        Assert.Same(a, d["k"]);
        Assert.Same(a, d["q"]);
        Assert.IsType<string>(d["n"]);
        // a key is a string, however .NET passed it, but a RubyString that is there already is found
        foreach (var keys in new IDictionary[] { new Dictionary<object, int> { ["a"] = 1 }, new Hashtable { ["a"] = 1 }, new SortedList { ["a"] = 1 }, new SortedDictionary<object, int> { ["a"] = 1 } })
        {
            Ruby.SetGlobal("$d", keys);
            Ruby.SetGlobal("$key", new RubyString("a"));
            Check("[1, true]", "[$d[$key], $d.key?($key)]");
            Ruby.Eval("$d[$key] = 5; $d.merge!({ $key => 6 }); $d.store(+'n', 0)");
            Assert.Equal((2, 6), (keys.Count, (int)Convert.ToInt32(keys["a"])));
            Assert.True(keys.Contains("n"));
            Ruby.Eval("$d.delete($key)");
            Assert.False(keys.Contains("a"));
        }
        RubyString k = "k";
        foreach (var keys in new IDictionary[] { new Dictionary<RubyString, int> { [k] = 1 }, new Dictionary<object, int> { [k] = 1 } })
        {
            Ruby.SetGlobal("$d", keys);
            Check("[1, {\"k\" => 1}, 2]", "[$d['k'], $d.to_h, $d.transform_values! { |v| v + 1 }['k']]");
            Assert.Same(k, keys.Keys.Cast<object>().Single());
            Assert.False(k.IsFrozen);
        }
        // in a Ruby Array
        var words = Ruby.Eval<IList<RubyString>>("$words = [+'x']");
        words[0].Append("y");
        words.Add(a);
        a.Append("z");
        Check("[\"xy\", \"az\"]", "$words");
        Assert.Equal(1, words.IndexOf("az"));
    }

    [Fact]
    public void ErrorsAndJumpsWinOverWhatCannotBeStored()
    {
        Ruby.SetGlobal("$d", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
        Check(":b", "$d.transform_values! { |v| break :b if v == 2; 'bad' }");
        Check(":t", "catch(:c) { $d.transform_values! { |v| throw :c, :t if v == 2; 'bad' } }");
        Assert.Equal("mine", Fails("$d.transform_values! { |v| raise 'mine' if v == 2; 'bad' }").Message);
        Assert.Equal("mine", Fails("$d.merge!({'c' => 'bad', 'a' => 1}) { raise 'mine' }").Message);
        Ruby.SetGlobal("$a", new[] { 1, 2 });
        Assert.Equal("mine", Fails("$a.reject! { |x| raise 'mine' if x == 2; true }").Message);
    }

    [Fact]
    public void TakingOutElementsLeavesTheOthersAlone()
    {
        var list = new List<object> { 'c', "s", 1, (short)2, "s", 'd' };
        Ruby.SetGlobal("$l", list);
        Ruby.Eval("$l.reject! { |x| x == 1 }; $l.uniq!; $l.rotate!");
        Assert.Equal(["s", (short)2, 'd', 'c'], list);
        var keyed = new ByFirstLetter { "one", "two", "three!", "four" };
        Ruby.SetGlobal("$k", keyed);
        Ruby.Eval("$k.reject! { |x| x == 'one' }; $k.delete_if { |x| x == 'four' }");
        Assert.Equal(["two", "three!"], keyed);
        var many = Enumerable.Range(0, 1000).ToList();
        Ruby.SetGlobal("$l", many);
        Ruby.Eval("$l.select!(&:even?)");
        Assert.Equal(Enumerable.Range(0, 500).Select(x => x * 2), many);
    }

    class ByFirstLetter : KeyedCollection<string, string>
    {
        protected override string GetKeyForItem(string item) => item[..2];
    }

    [Fact]
    public void KeysAreComparedByTheDictionary()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1, ["b"] = 2 };
        Ruby.SetGlobal("$d", d);
        foreach (var k in new[] { "'A'", ":a" })
            Check(
                "[1, 1, [1], [1], [1], [\"b\"], true, 1, [\"a\", 1]]",
                $"[$d[{k}], $d.fetch({k}), $d.values_at({k}), $d.fetch_values({k}), $d.slice({k}).values, $d.except({k}).keys, $d.key?({k}), $d.dig({k}), $d.assoc({k})]"
            );
        Ruby.Eval("$d.merge!({A: 5}) { |k, a, b| a + b }; $d.delete(:B)");
        Assert.Equal(("a", 6), (Assert.Single(d).Key, d["a"]));
    }

    [Fact]
    public void FetchIsOneStepForOtherThreads()
    {
        var d = new ConcurrentDictionary<int, int>();
        Ruby.SetGlobal("$c", d);
        bool done = false;
        var other = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                d[1] = 1;
                d.TryRemove(1, out _);
            }
        });
        other.Start();
        try
        {
            Check("[]", "Array.new(100_000) { $c.fetch(1) { 0 } }.uniq - [0, 1]");
        }
        finally
        {
            Volatile.Write(ref done, true);
            other.Join();
        }
    }

    [Fact]
    public void ThreadsShareRubyContainers()
    {
        Ruby.Eval("$shared_a = []; $shared_h = {}; def add_shared(x) = ($shared_a << x; $shared_h[x] = -x)");
        var a = Ruby.Eval<IList<long>>("$shared_a");
        var h = Ruby.Eval<IDictionary<long, long>>("$shared_h");
        Parallel.For(0, 20_000, i =>
        {
            if (i % 2 == 0)
            {
                a.Add(i);
                h[i] = -i;
            }
            else
                Ruby.Call("add_shared", (long)i);
            Assert.Equal(-i, h[i]);
        });
        Assert.Equal(Enumerable.Range(0, 20_000).Select(i => (long)i), a.Order());
        Assert.Equal(Enumerable.Range(0, 20_000).Select(i => (long)i), h.Keys.Order());
        Parallel.For(0, 20_000, i => Assert.True(h.Remove(i)));
        Assert.Empty(h);
    }

    [Fact]
    public void ReadsOnlyWhatIsNeeded()
    {
        var l = new Counting();
        Ruby.SetGlobal("$l", l);
        Ruby.Eval("$l.first(2); $l.take(2); $l.last(2); $l[5, 2]; $l[7..8]; $l.values_at(0, 1); $l.dig(3); $l.include?(1)");
        Assert.InRange(l.Reads, 1, 20);
        var d = Enumerable.Range(0, 200_000).ToDictionary(x => x);
        Ruby.SetGlobal("$d", d);
        Ruby.Eval("$d.first");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Ruby.Eval("$d.first; $d.first(2); $d.any? { true }; $d.find { |k, v| v == 1 }; $d.each { break }; $d.values_at(5); $d.include?(3)");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 3_000_000);
    }

    class Counting : Collection<int>, IList
    {
        public int Reads;
        public new int Count => 1_000_000;
        int ICollection.Count => 1_000_000;
        object IList.this[int i]
        {
            get
            {
                Reads++;
                return i;
            }
            set { }
        }
    }

    // what CRuby answers for an Array; Boule's own Array does not follow changes made by the block
    [Theory]
    [InlineData("$l.unshift(8) if $l.size < 6", "[1, 1, 2, 3, 3, 3]")]
    [InlineData("$l.shift if $l.size > 2", "[2, 3]")]
    [InlineData("$l.clear", "[3]")]
    public void SortByFollowsChangesByTheBlock(string change, string sorted)
    {
        foreach (var list in new IList[] { new List<int> { 3, 1, 2, 1 }, new ArrayList { 3, 1, 2, 1 } })
        {
            Ruby.SetGlobal("$l", list);
            Check(sorted, $"$l.sort_by! {{ |v| {change}; v }}; $l.to_a");
        }
    }

    [Fact]
    public void DotNetChangingADictionaryDuringAnIteration()
    {
        var d = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        Ruby.SetGlobal("$d", d);
        Ruby.SetGlobal("$change", new Changer(d));
        Assert.Throws<InvalidOperationException>(() => Ruby.Eval("$d.each { $change.Change }"));
    }

    public class Changer(Dictionary<string, int> d)
    {
        public void Change() => d["new"] = 1;
    }

    [Fact]
    public void ChangingADictionaryWhileIteratingOverIt()
    {
        foreach (var d in new IDictionary[] { new Dictionary<string, int>(), new SortedList(), new SortedDictionary<string, int>() })
        {
            (d["a"], d["b"], d["c"]) = (1, 2, 3);
            Ruby.SetGlobal("$d", d);
            Check("[[\"a\", 1], [\"c\", 9]]", "r = []; $d.each { |k, v| r << [k, v]; $d['n'] = 1; $d.delete('b'); $d['c'] = 9; $d.delete('n') }; r");
            Check("[\"a\", \"c\"]", "r = []; $d.each { |k, v| r << k; $d.each { |x, y| $d[x] = 0 } }; r");
            Check("[\"a\", \"c\"]", "r = []; $d.each { |k, v| r << k; $d.Remove(k) }; r");
            Assert.Empty(d);
        }
    }

    [Fact]
    public void ObservableCollectionsReportOnlyTheChange()
    {
        var c = new ObservableCollection<int> { 1, 2, 3, 4 };
        var seen = new List<string>();
        c.CollectionChanged += (_, e) => seen.Add($"{e.Action} {Math.Max(e.OldStartingIndex, e.NewStartingIndex)}");
        Ruby.SetGlobal("$c", c);
        Ruby.Eval("$c.insert(1, 9); $c.slice!(2, 1); $c.sort; $c.concat([5])");
        Assert.Equal(["Add 1", "Remove 2", "Add 4"], seen);
        seen.Clear();
        var s = new ObservableCollection<string> { "a", "b", "c", "d" };
        s.CollectionChanged += (_, e) => seen.Add($"{e.Action} {Math.Max(e.OldStartingIndex, e.NewStartingIndex)}");
        Ruby.SetGlobal("$c", s);
        Ruby.Eval("$c.reject! { |x| x == 'c' }; $c.replace(%w[a b d e]); $c.sort!; $c.uniq!");
        Assert.Equal(["Remove 2", "Add 3"], seen);
    }

    [Fact]
    public void WhatDoesNotFitChangesNothing()
    {
        var list = new List<int> { 3, 1, 2 };
        Ruby.SetGlobal("$l", list);
        foreach (var code in new[] { "$l.push(4, 'x')", "$l.concat([4, 'x'])", "$l.unshift(nil)", "$l[1, 1] = ['x']", "$l.replace([1.5])" })
        {
            var e = Fails(code);
            Assert.Equal("TypeError", e.ClassName);
            Assert.Contains("into System.Int32", e.Message);
        }
        Assert.Equal([3, 1, 2], list);
        var d = new Dictionary<string, int> { ["a"] = 1 };
        Ruby.SetGlobal("$d", d);
        foreach (var code in new[] { "$d['b'] = 'x'", "$d.merge!({'b' => 2, 'c' => nil})", "$d[nil] = 1", "$d[5] = 1", "$d.default = 1", "$d.compare_by_identity" })
            Assert.Equal("TypeError", Fails(code).ClassName);
        Assert.Equal(1, Assert.Single(d).Value);
        Check("[nil, false, 1]", "[$d[5], $d.key?(nil), $d[:a]]");
    }

    [Fact]
    public void FixedAndReadOnlyLists()
    {
        var a = new[] { 3, 1, 2 };
        Ruby.SetGlobal("$a", a);
        Ruby.Eval("$a.sort!; $a.map! { |x| x * 2 }; $a.reject! { |x| x > 9 }; $a[0] = 7");
        Assert.Equal([7, 4, 6], a);
        foreach (var code in new[] { "$a << 1", "$a.pop", "$a.shift", "$a.reject! { |x| x > 4 }", "$a.concat([1])", "$a.delete(4)" })
            Assert.Throws<NotSupportedException>(() => Ruby.Eval(code));
        Assert.Equal([7, 4, 6], a);
        Ruby.SetGlobal("$r", new ReadOnlyCollection<int>([1, 2]));
        Check("[[1, 2, 3], [2, 1]]", "[$r + [3], $r.reverse]");
        Assert.Throws<NotSupportedException>(() => Ruby.Eval("$r.reverse!"));
        Ruby.SetGlobal("$i", ImmutableArray.Create(1, 2));
        Check("[true, [1, 2], 3]", "[$i.is_a?(Array), $i.to_a, $i.sum]");
        Ruby.SetGlobal("$i", ImmutableDictionary<string, int>.Empty.Add("a", 1));
        Check("[true, 1]", "[$i.is_a?(Hash), $i['a']]");
        Assert.Throws<NotSupportedException>(() => Ruby.Eval("$i['b'] = 1"));
    }

    [Fact]
    public void ReadOnlyInterfaceIsAnArray()
    {
        var tracks = new Tracks([3, 1, 2]);
        Ruby.SetGlobal("$t", tracks);
        Check("[true, true, false]", "[$t.is_a?(Array), $t.is_a?(Boule::Interop::ArrayLike), $t.frozen?]");
        foreach (
            var code in new[]
            {
                "x[-1]", "x[9]", "x[1..]", "x.first(2)", "x.last", "x.sort", "x.map { |i| i * 2 }", "x + [1]", "[0] + x", "x == [3, 1, 2]",
                "[x].flatten", "[*x]", "a, b = x; b", "case x; in [i, *]; i; end", "x.each_slice(2).to_a", "x.include?(1)", "x.dig(0)",
                "x.values_at(0, 5)", "x.dup << 4", "x.to_s", "x.pack('C*')", "x.hash == [3, 1, 2].hash", "x.each", "x.delete(9)", "x.freeze << 1",
            }
        )
            SameAsRuby("[3, 1, 2]", "to_a", new Tracks([3, 1, 2]), code);
        Check("\"#<DotNet::Boule::Tests::ContainerTests::Tracks [3, 1, 2]>\"", "$t.inspect");
        Assert.Same(tracks, Ruby.Eval<IReadOnlyList<int>>("$t"));
        // a struct, and one that inherits the interface
        Ruby.SetGlobal("$s", new Pair(4, 5));
        Check("[[4, 5], 9]", "[$s.to_a, $s.sum]");
        Ruby.SetGlobal("$s", new MoreTracks());
        Check("[[7], true, 1]", "[$s.to_a, $s.is_a?(Array), $s.class.ancestors.count(Array)]");
    }

    [Fact]
    public void ReadOnlyInterfaceIsAHash()
    {
        var prices = new Prices { All = { ["pen"] = 2, ["ink"] = 7 } };
        Ruby.SetGlobal("$p", prices);
        Check("[true, false, false]", "[$p.is_a?(Hash), $p.is_a?(Array), $p.frozen?]");
        foreach (
            var code in new[]
            {
                "x['pen']", "x['cup']", "x.fetch('pen')", "x.fetch('cup') { 0 }", "x.key?('ink')", "x.map { |k, v| [k, v] }", "x.find { |k, v| v > 2 }",
                "x.transform_values { |v| v + 1 }", "x.merge({ 'cup' => 1 })", "x.slice('ink')", "x.except('ink')", "x.assoc('ink')", "x.keys",
                "x == { 'ink' => 7, 'pen' => 2 }", "x.min_by { |k, v| v }", "x.sum { |k, v| v }", "x.to_a", "x.dup.delete('pen')", "x.freeze.clear",
            }
        )
            SameAsRuby("{ 'pen' => 2, 'ink' => 7 }", "to_h", new Prices { All = { ["pen"] = 2, ["ink"] = 7 } }, code);
        Check("[2, nil]", "[$p[:pen], $p[5]]");
        Assert.Same(prices, Ruby.Eval<IReadOnlyDictionary<string, int>>("$p"));
        // both a list and a read-only dictionary
        Ruby.SetGlobal("$g", System.Text.RegularExpressions.Regex.Match("ab", "(?<x>a)b").Groups);
        Check("[true, false, 2]", "[$g.is_a?(Array), $g.is_a?(Hash), $g.size]");
    }

    [Fact]
    public void WhatChangesAReadOnlyCollectionRaises()
    {
        // every method that a frozen Array or Hash refuses, whether it would change something or not
        Ruby.Eval(
            """
            ARGUMENTS = [[], [0], [0, 1], [[1]], [{ 1 => 1 }]]
            def refused(type, error)
              type.instance_methods(false).reject { |m| %i[cycle freeze].include?(m) || m.start_with?('__') }.select do |m|
                ARGUMENTS.any? do |a|
                  [nil, proc { true }].any? do |b|
                    yield.public_send(m, *a, &b)
                    false
                  rescue error
                    true
                  rescue StandardError
                    false
                  end
                end
              end.sort
            end
            """
        );
        Ruby.SetGlobal("$t", new Tracks([1, 2]));
        Ruby.SetGlobal("$p", new Prices { All = { ["a"] = 1 } });
        Check("true", "refused(Array, FrozenError) { [1, 2].freeze }.size > 25");
        Check("[[], []]", "a = refused(Array, FrozenError) { [1, 2].freeze }; b = refused(Array, DotNet::System::NotSupportedException) { $t }; [a - b, b - a]");
        Check("[[], []]", "a = refused(Hash, FrozenError) { { 'a' => 1 }.freeze }; b = refused(Hash, DotNet::System::NotSupportedException) { $p }; [a - b, b - a]");
        Check("[[1, 2], {\"a\" => 1}]", "[$t.to_a, $p.to_h]");
        Assert.Equal("The list is read-only.", Assert.Throws<NotSupportedException>(() => Ruby.Eval("$t << 1")).Message);
        Assert.Equal("The dictionary is read-only.", Assert.Throws<NotSupportedException>(() => Ruby.Eval("$p['b'] = 1")).Message);
    }

    [Fact]
    public void ReadOnlyCollectionsKeepTheirOwnMethodsThatChange()
    {
        Ruby.SetGlobal("$e", new EditableTracks());
        Check("[8, 3]", "$e.insert(0, 3); $e.insert(0, 8); $e.to_a");
        Check("[8, 5]", "$e[1] = 5; $e.to_a");
        Check("[]", "$e.clear; $e.to_a");
        // the others do not know how
        Assert.Throws<NotSupportedException>(() => Ruby.Eval("$e << 1"));
        // where reading is concerned Ruby's methods still win
        Check("[1, 2]", "$e.insert(0, 2); $e.insert(1, 1); $e.sort");
    }

    [Fact]
    public void WritableSubclassOfAReadOnlyList()
    {
        Ruby.SetGlobal("$w", new WritableTracks());
        Check("[1, 5, 6, 7]", "$w.push(1, 2); $w[-1] = 7; $w.insert(1, 5, 6); $w.to_a");
        Check("[1, 7]", "$w.reject! { |x| x.between?(5, 6) }; $w.to_a");
        Check("[7]", "$w.shift; $w.to_a");
        Assert.Equal("IndexError", Fails("$w[9] = 1").ClassName);
        // .NET's Insert and Ruby's insert are two methods here
        Check("[:ruby, nil]", "$w.class.class_eval { def insert(*) = :ruby }; [$w.insert(0, 1), $w.Insert(0, 1)]");
    }

    [Fact]
    public void OwnMethodsThatChangeAreLookedUpWhenCalled()
    {
        Ruby.SetGlobal("$r", new ReopenedTracks());
        Check("[\"net\", false]", "[$r.clear, $r.class.instance_methods(false).include?(:clear)]");
        Check("[:ruby, :ruby]", "DotNet::Boule::Tests::Reopened.class_eval { def clear = :ruby }; [$r.clear, $r.Clear]");
        Check("[[:ruby], [:ruby]]", "$r.class.class_eval { def clear = [super] }; [$r.clear, $r.Clear]");
        Check("[:ruby, :ruby]", "$r.class.class_eval { remove_method :clear, :Clear }; [$r.clear, $r.Clear]");
        Ruby.Eval("DotNet::Boule::Tests::Reopened.class_eval { remove_method :clear, :Clear }");
        Assert.Throws<NotSupportedException>(() => Ruby.Eval("$r.clear"));
        // its own ones
        Check("\"net\"", "$r.fill");
        Check("[\"net\"]", "$r.class.class_eval { def fill = [super] }; $r.fill");
    }

    [Fact]
    public void ReadOnlyListsAreReadByTheirEnumerator()
    {
        var slow = new Counted();
        Ruby.SetGlobal("$c", slow);
        foreach (
            var code in new[]
            {
                "x.each { |i| i }.size", "x.map { |i| i + 1 }", "x.collect { |i| i }", "x.select { |i| i > 1 }", "x.filter { |i| i > 1 }",
                "x.reject { |i| i > 1 }", "x.find { |i| i > 1 }", "x.detect { |i| i > 1 }", "x.find_index(2)", "x.index { |i| i > 1 }",
                "x.index(9)", "x.count", "x.count(1)", "x.count { |i| i > 1 }", "x.all?", "x.any? { |i| i > 2 }", "x.none?(7)", "x.one?(Integer)",
                "x.take_while { |i| i < 3 }", "x.drop_while { |i| i < 3 }", "x.sort_by { |i| -i }", "x.to_h { |i| [i, i] }", "x.uniq { |i| i % 2 }",
                "x.zip([4, 5])", "r = []; x.cycle(2) { |i| r << i }; r", "x.reverse_each.to_a", "x.include?(3)", "x.include?(9)", "x.first(2)",
                "x.take(9)", "x[0, 2]", "x.to_a.last", "x.sum", "x.inject(:+)", "x.each_with_index.to_a", "x.min", "x.partition { |i| i > 1 }",
                "x.map", "x.select", "x.sort_by", "x.reverse_each", "x.map { |i| break i }", "x.each_slice(2).to_a", "x.join('-')", "x.reverse",
            }
        )
            SameAsRuby("[1, 2, 3]", "to_a", slow, code);
        foreach (var code in new[] { "x.to_h { |p| [p, 1] }", "x.to_h { |a, b| [a, b] }", "x.to_h", "x.to_h { 5 }", "x.map { |a, b| b }", "x.reverse_each(1)" })
            SameAsRuby("[[1, 2], [3, 4]]", "to_a", new Nested(), code);
        slow.ByPosition = 0;
        Ruby.Eval("$c.each { }; $c.map { |x| x }; $c.include?(9); $c.to_a; $c.first(3); $c.sort; $c.inject { |a, b| a + b }; $c.index(9)");
        Assert.Equal(0, slow.ByPosition);
        // Array's methods can still be redefined for all lists
        Check(
            "[:mine, 2]",
            "class Array; alias __map map; def map = :mine; end; r = $c.map; class Array; alias map __map; remove_method :__map; end; [r, $c.map { |x| x }[1]]"
        );
        // but its other methods do not notice, as in CRuby
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        Check(
            "[[1, 2, 3], [[3, 4], [1, nil], [2, nil]], [1, 2, 3], [[1, 4], [2, nil], [3, nil]]]",
            "class Array; alias __map map; def map = :mine; end; "
                + "r = [$l.sort_by { |x| x }, $l.zip([4]), $c.sort_by { |x| x }, $c.zip([4])]; "
                + "class Array; alias map __map; remove_method :__map; end; r"
        );
    }

    [Fact]
    public void RefinementsOfArrayAndHashApplyToCollections()
    {
        Ruby.SetGlobal("$l", new List<int> { 1, 2 });
        Ruby.SetGlobal("$t", new Tracks([1, 2]));
        Ruby.Eval(
            """
            module RefinedLists
              refine(Array) { def map = [:refined, super { |x| x }]; def map! = :refined; def each = :refined }
              refine(Enumerable) { def select = :enumerable }
            end
            """
        );
        foreach (var x in new[] { "$l", "$t" })
            Check(
                "[[:refined, [1, 2]], :refined, :refined, [2], [2, 3]]",
                $"using RefinedLists; [{x}.map, {x}.map!, {x}.each, {x}.select {{ |i| i > 1 }}, {x}.collect {{ |i| i + 1 }}]"
            );
        Check("[1, 2]", "$l.map { |x| x }");
    }

    [Fact]
    public void OtherIndexersOfReadOnlyCollections()
    {
        Ruby.SetGlobal("$o", new Outline());
        Check("[\"at 0\", 1, 1, nil, nil]", "[$o[0], $o['a'], $o[:a], $o['b'], $o[1.5]]");
        // both a list and a dictionary
        Ruby.SetGlobal("$b", new Both());
        Check("[true, false, [7, 8], 7, 8, \"key\"]", "[$b.is_a?(Array), $b.is_a?(Hash), $b.to_a, $b[0], $b[-1], $b['k']]");
        Check("[[7, 8], [8, 7]]", "[$b.map { |x| x }, $b.rotate]");
        Ruby.SetGlobal("$b", new TracksByName());
        Check("[true, false, [2, 1], \"key\"]", "[$b.is_a?(Array), $b.is_a?(Hash), $b.rotate, $b['k']]");
    }

    sealed class WritableTracks : ReadableTracks, IList<int>
    {
        public bool IsReadOnly => false;

        public void Add(int x) => All.Add(x);

        public void Clear() => All.Clear();

        public bool Contains(int x) => All.Contains(x);

        public void CopyTo(int[] to, int at) => All.CopyTo(to, at);

        public int IndexOf(int x) => All.IndexOf(x);

        public bool Remove(int x) => All.Remove(x);

        public void RemoveAt(int i) => All.RemoveAt(i);
    }

    class ReadableTracks : IReadOnlyList<int>
    {
        protected readonly List<int> All = [];
        public int Count => All.Count;
        public int this[int i]
        {
            get => All[i];
            set => All[i] = value;
        }

        public void Insert(int i, int x) => All.Insert(i, x);

        public IEnumerator<int> GetEnumerator() => All.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Its elements are Ruby Arrays.</summary>
    sealed class Nested : IReadOnlyList<RubyValue>
    {
        readonly RubyValue[] all = [Ruby.Eval("[1, 2]"), Ruby.Eval("[3, 4]")];
        public int Count => 2;
        public RubyValue this[int i] => all[i];

        public IEnumerator<RubyValue> GetEnumerator() => ((IEnumerable<RubyValue>)all).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    sealed class Counted : IReadOnlyList<int>
    {
        public int ByPosition;
        public int Count => 3;
        public int this[int i]
        {
            get
            {
                ByPosition++;
                return i + 1;
            }
        }

        public IEnumerator<int> GetEnumerator() => Enumerable.Range(1, 3).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    sealed class Outline : IReadOnlyDictionary<string, int>
    {
        readonly Dictionary<string, int> all = new() { ["a"] = 1 };
        public string this[int i] => "at " + i;
        public int this[string key] => all[key];
        public IEnumerable<string> Keys => all.Keys;
        public IEnumerable<int> Values => all.Values;
        public int Count => all.Count;

        public bool ContainsKey(string key) => all.ContainsKey(key);

        public bool TryGetValue(string key, out int value) => all.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => all.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    class NamedTracks(int[] all) : Tracks(all)
    {
        public string this[string key] => "key";
        public IEnumerable<string> Keys => ["k"];
        public IEnumerable<string> Values => ["key"];

        public bool ContainsKey(string key) => key == "k";

        public bool TryGetValue(string key, out string value) => (value = key == "k" ? "key" : null) != null;

        protected IEnumerator<KeyValuePair<string, string>> Pairs()
        {
            yield return new("k", "key");
        }
    }

    /// <summary>A list by its base class.</summary>
    sealed class TracksByName() : NamedTracks([1, 2]), IReadOnlyDictionary<string, string>
    {
        IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator() => Pairs();
    }

    /// <summary>A list and a dictionary at once, and enumerated as a dictionary where the type is not given.</summary>
    sealed class Both : IReadOnlyDictionary<string, string>, IReadOnlyList<int>
    {
        public int Count => 2;
        public int this[int i] => i + 7;
        public string this[string key] => "key";
        public IEnumerable<string> Keys => ["k"];
        public IEnumerable<string> Values => ["key"];

        public bool ContainsKey(string key) => key == "k";

        public bool TryGetValue(string key, out string value) => (value = key == "k" ? "key" : null) != null;

        IEnumerator<int> IEnumerable<int>.GetEnumerator() => Enumerable.Range(7, 2).GetEnumerator();

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
        {
            yield return new("k", "key");
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    class Tracks(int[] all) : IReadOnlyList<int>
    {
        public int Count => all.Length;
        public int this[int i] => all[i];

        public override string ToString() => "tracks";

        public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)all).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    sealed class MoreTracks() : Tracks([7]);

    readonly record struct Pair(int A, int B) : IReadOnlyList<int>
    {
        public int Count => 2;
        public int this[int i] => i == 0 ? A : B;

        public IEnumerator<int> GetEnumerator()
        {
            yield return A;
            yield return B;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Not a collection for .NET.</summary>
    class Editable
    {
        protected readonly List<int> All = [];

        public void Clear() => All.Clear();
    }

    sealed class EditableTracks : Editable, IReadOnlyList<int>
    {
        public int Count => All.Count;
        public int this[int i]
        {
            get => All[i];
            set => All[i] = value;
        }

        public void Insert(int i, int x) => All.Insert(i, x);

        public string Sort() => "sorted";

        public IEnumerator<int> GetEnumerator() => All.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    sealed class Prices : IReadOnlyDictionary<string, int>
    {
        public readonly Dictionary<string, int> All = [];

        public int this[string key] => All[key];
        public IEnumerable<string> Keys => All.Keys;
        public IEnumerable<int> Values => All.Values;
        public int Count => All.Count;

        public bool ContainsKey(string key) => All.ContainsKey(key);

        public bool TryGetValue(string key, out int value) => All.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => All.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void ConversionsGiveCopies()
    {
        var list = new List<int> { 1 };
        Ruby.SetGlobal("$l", list);
        foreach (var code in new[] { "$l.to_a", "$l.to_ary", "$l.dup", "$l.deconstruct", "Array($l)", "Array.try_convert($l)" })
            Check("[Array, [1, 2]]", $"a = {code}; a << 2; [a.class, a]");
        Assert.Equal([1], list);
        var d = new Dictionary<string, int> { ["a"] = 1 };
        Ruby.SetGlobal("$d", d);
        foreach (var code in new[] { "$d.to_h", "$d.to_hash", "$d.dup" })
            Check("[Hash, {\"a\" => 1, \"b\" => 2}]", $"h = {code}; h['b'] = 2; [h.class, h]");
        Assert.Single(d);
    }

    [Fact]
    public void WhatIsAnArray()
    {
        foreach (var (o, array, hash) in new (object, bool, bool)[]
        {
            (new int[2], true, false),
            (new int[2, 2], false, false),
            (new HashSet<int>(), false, false),
            (new Queue<int>(), false, false),
            (new ConcurrentDictionary<int, int>(), false, true),
            (new OrderedDictionary<string, int>(), false, true),
        })
        {
            Ruby.SetGlobal("$o", o);
            Check($"[{(array ? "true" : "false")}, {(hash ? "true" : "false")}]", "[$o.is_a?(Array), Hash === $o]");
        }
        Ruby.SetGlobal("$o", new List<int>());
        Check("[false, true, true]", "[$o.instance_of?(Array), $o.class.ancestors.include?(Array), $o.is_a?(DotNet::System::Object)]");
    }

    [Fact]
    public void MethodsAddedToArrayAndHashReachThem()
    {
        Ruby.Eval("class Array; def second_of_all = self[1]; end; class Hash; def first_key = keys.first; end");
        Ruby.SetGlobal("$l", new List<int> { 1, 2 });
        Ruby.SetGlobal("$d", new Dictionary<string, int> { ["k"] = 1 });
        Check("[2, \"k\"]", "[$l.second_of_all, $d.first_key]");
    }

    [Fact]
    public void FibersCanYieldFromTheirMethods()
    {
        Ruby.SetGlobal("$l", new List<int> { 1, 2 });
        Ruby.SetGlobal("$d", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
        Check("[1, 2]", "f = Fiber.new { $l.map! { |x| Fiber.yield x; x } }; [f.resume, f.resume]");
        Check("[[\"a\", 1], [\"b\", 2]]", "e = $d.each; [e.next, e.next]");
        Check("[\"a\", \"b\"]", "f = Fiber.new { $d.select! { |k, v| Fiber.yield k; false } }; [f.resume, f.resume]");
    }

    // ---- Ruby to .NET

    [Fact]
    public void ArraysArePassedByReference()
    {
        var list = Ruby.Eval<IList<string>>("$words = %w[a b]");
        list.Add("c");
        list[0] = "A";
        list.Insert(1, "x");
        Assert.True(list.Remove("b"));
        Check("[\"A\", \"x\", \"c\"]", "$words");
        Ruby.Eval("$words << 'd'");
        Assert.Equal(["A", "x", "c", "d"], list);
        Assert.Equal((4, 2, true, false), (list.Count, list.IndexOf("c"), list.Contains("d"), list.IsReadOnly));
        list.RemoveAt(0);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.Insert(9, ""));
        // back in Ruby it is the same Array
        Ruby.SetGlobal("$again", list);
        Check("true", "$again.equal?($words)");
        Assert.Equal(list, (object)Ruby.Eval<IReadOnlyList<string>>("$words"));
        list.Clear();
        Check("[]", "$words");
        Ruby.Eval("$words << 5");
        Assert.Contains("Integer", Assert.Throws<InvalidCastException>(() => list[0]).Message);
        Assert.Throws<InvalidCastException>(() => Ruby.Eval<IList<string>>("$words"));
        Ruby.Eval("$words.freeze");
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list.Add("x"));
    }

    [Fact]
    public void HashesArePassedByReference()
    {
        var d = Ruby.Eval<IDictionary<string, long>>("$h = {'a' => 1, sym: 2}");
        Assert.Equal((1, 2, 2), (d["a"], d["sym"], d.Count));
        d["sym"] = 3;
        d["new"] = 4;
        d.Add("more", 5);
        Assert.True(d.Remove("a"));
        Assert.False(d.Remove("a"));
        Check("{sym: 3, \"new\" => 4, \"more\" => 5}", "$h");
        Assert.Equal(["sym", "new", "more"], d.Keys);
        Assert.Equal([3L, 4L, 5L], d.Values);
        Assert.False(d.TryGetValue("nope", out _));
        Assert.Throws<KeyNotFoundException>(() => d["nope"]);
        Assert.Throws<ArgumentException>(() => d.Add("new", 1));
        Ruby.SetGlobal("$again", d);
        Check("true", "$again.equal?($h)");
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var x in d)
                d["during " + x.Key] = 1;
        });
        Ruby.SetGlobal("$add", (object)new Adder(d));
        Assert.Contains("during iteration", Fails("$h.each { $add.add }").Message);
        d.Clear();
        Check("{}", "$h");
        var untyped = Ruby.Eval<IDictionary>("{'a' => 1}");
        Assert.Equal(1L, untyped["a"]);
        Assert.Null(untyped["b"]);
        foreach (DictionaryEntry e in untyped)
            Assert.Equal(("a", 1L), (e.Key, e.Value));
    }

    public class Adder(IDictionary<string, long> d)
    {
        public void Add() => d["added"] = 1;
    }

    [Fact]
    public void InterfacesInParametersGetTheOriginal()
    {
        Check("[1, 2, 100]", "a = [1, 2]; DotNet::Boule::Tests::Takes.append(a); a");
        Check("[1, 2]", "a = [1, 2]; DotNet::Boule::Tests::Takes.append_to_list(a); a");
        Check("{\"a\" => 1, \"n\" => 7}", "h = {'a' => 1}; DotNet::Boule::Tests::Takes.put(h); h");
        Check("true", "a = [[1], [2]]; DotNet::Boule::Tests::Takes.second(a).equal?(a[1])");
        Check("[1, \"x\", nil, :y]", "a = [1, 'x', nil]; DotNet::Boule::Tests::Takes.any(a) << :y");
    }

    /// <summary>Has IList&lt;T&gt; but not IList.</summary>
    sealed class OnlyGeneric<T>(List<T> l) : IList<T>
    {
        public T this[int i]
        {
            get => l[i];
            set => l[i] = value;
        }
        public int Count => l.Count;
        public bool IsReadOnly => false;

        public void Add(T x) => l.Add(x);

        public void Clear() => l.Clear();

        public bool Contains(T x) => l.Contains(x);

        public void CopyTo(T[] to, int at) => l.CopyTo(to, at);

        public IEnumerator<T> GetEnumerator() => l.GetEnumerator();

        public int IndexOf(T x) => l.IndexOf(x);

        public void Insert(int i, T x) => l.Insert(i, x);

        public bool Remove(T x) => l.Remove(x);

        public void RemoveAt(int i) => l.RemoveAt(i);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>Not a collection. Ruby changes it in a test, so nothing else uses it.</summary>
public class Reopened
{
    public string Clear() => "net";
}

public sealed class ReopenedTracks : Reopened, IReadOnlyList<int>
{
    public int Count => 1;
    public int this[int i] => 1;

    public string Fill() => "net";

    public IEnumerator<int> GetEnumerator()
    {
        yield return 1;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class Takes
{
    public static void Append(IList<int> l) => l.Add(100);

    public static void AppendToList(List<int> l) => l.Add(100);

    public static void Put(IDictionary<string, int> d) => d["n"] = 7;

    public static IList<int> Second(IReadOnlyList<IList<int>> l) => l[1];

    public static IList Any(IList l) => l;
}
