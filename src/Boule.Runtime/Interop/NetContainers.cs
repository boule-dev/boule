using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

// .NET lists are Arrays to Ruby and .NET dictionaries are Hashes: they have all their methods and stay the same .NET object.
//
// What is used most is written here, on the collection itself. The Array methods written in Ruby go through these. Everything
// else runs on a copy, and what it changed there is then changed in the collection (see Borrowed).

/// <summary>Lets a type that only implements IList&lt;T&gt; be used as an IList.</summary>
sealed class UntypedList<T>(IList<T> list) : IList
{
    public object this[int i]
    {
        get => list[i];
        set => list[i] = (T)value;
    }
    public int Count => list.Count;
    public bool IsReadOnly => list.IsReadOnly;
    public bool IsFixedSize => list.IsReadOnly;
    public bool IsSynchronized => false;
    public object SyncRoot => list;

    public int Add(object x)
    {
        list.Add((T)x);
        return list.Count - 1;
    }

    public void Insert(int i, object x) => list.Insert(i, (T)x);

    public void RemoveAt(int i) => list.RemoveAt(i);

    public void Remove(object x) => list.Remove((T)x);

    public void Clear() => list.Clear();

    public bool Contains(object x) => list.Contains((T)x);

    public int IndexOf(object x) => list.IndexOf((T)x);

    public void CopyTo(Array to, int at)
    {
        foreach (var x in list)
            to.SetValue(x, at++);
    }

    public IEnumerator GetEnumerator() => list.GetEnumerator();
}

/// <summary>The entries of a generic dictionary for one of the adapters below.</summary>
sealed class DictionaryEntries<K, V>(IEnumerator<KeyValuePair<K, V>> e) : IDictionaryEnumerator, IDisposable
{
    public DictionaryEntry Entry => new(Key, Value);
    public object Key => e.Current.Key;
    public object Value => e.Current.Value;
    public object Current => Entry;

    public bool MoveNext() => e.MoveNext();

    public void Reset() => e.Reset();

    public void Dispose() => e.Dispose();
}

/// <summary>Lets a type that only implements IDictionary&lt;K, V&gt; be used as an IDictionary.</summary>
sealed class UntypedDictionary<K, V>(IDictionary<K, V> all) : IDictionary
{
    public object this[object key]
    {
        get => key is K k && all.TryGetValue(k, out var v) ? v : null;
        set => all[(K)key] = (V)value;
    }
    public int Count => all.Count;
    public bool IsReadOnly => all.IsReadOnly;
    public bool IsFixedSize => all.IsReadOnly;
    public bool IsSynchronized => false;
    public object SyncRoot => all;
    public ICollection Keys => all.Keys.ToArray();
    public ICollection Values => all.Values.ToArray();

    public void Add(object key, object value) => all.Add((K)key, (V)value);

    public bool Contains(object key) => key is K k && all.ContainsKey(k);

    public void Remove(object key) => all.Remove((K)key);

    public void Clear() => all.Clear();

    public void CopyTo(Array to, int at)
    {
        foreach (var x in all)
            to.SetValue(x, at++);
    }

    public IDictionaryEnumerator GetEnumerator() => new DictionaryEntries<K, V>(all.GetEnumerator());

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Lets a type that only implements IReadOnlyList&lt;T&gt; be used as an IList.</summary>
sealed class ReadOnlyListView<T>(IReadOnlyList<T> list) : IList
{
    static Exception No => new NotSupportedException("The list is read-only.");
    public object this[int i]
    {
        get => list[i];
        set => throw No;
    }
    public int Count => list.Count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => list;

    public int Add(object x) => throw No;

    public void Insert(int i, object x) => throw No;

    public void RemoveAt(int i) => throw No;

    public void Remove(object x) => throw No;

    public void Clear() => throw No;

    public bool Contains(object x) => IndexOf(x) >= 0;

    public int IndexOf(object x)
    {
        for (int i = 0; i < list.Count; i++)
            if (Equals(list[i], x))
                return i;
        return -1;
    }

    public void CopyTo(Array to, int at)
    {
        foreach (var x in list)
            to.SetValue(x, at++);
    }

    public IEnumerator GetEnumerator() => list.GetEnumerator();
}

/// <summary>Lets a type that only implements IReadOnlyDictionary&lt;K, V&gt; be used as an IDictionary.</summary>
sealed class ReadOnlyDictionaryView<K, V>(IReadOnlyDictionary<K, V> all) : IDictionary
{
    static Exception No => new NotSupportedException("The dictionary is read-only.");
    public object this[object key]
    {
        get => key is K k && all.TryGetValue(k, out var v) ? v : null;
        set => throw No;
    }
    public int Count => all.Count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => all;
    public ICollection Keys => all.Keys.ToArray();
    public ICollection Values => all.Values.ToArray();

    public void Add(object key, object value) => throw No;

    public bool Contains(object key) => key is K k && all.ContainsKey(k);

    public void Remove(object key) => throw No;

    public void Clear() => throw No;

    public void CopyTo(Array to, int at)
    {
        foreach (var x in all)
            to.SetValue(x, at++);
    }

    public IDictionaryEnumerator GetEnumerator() => new DictionaryEntries<K, V>(all.GetEnumerator());

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>What IDictionary cannot do: look up in one step, and tell which keys the dictionary takes for equal.</summary>
abstract class NetLookup
{
    public abstract bool Try(object dictionary, object key, out object value);

    public abstract bool SameKey(object dictionary, object a, object b);
}

sealed class NetLookup<K, V> : NetLookup
{
    public override bool Try(object dictionary, object key, out object value)
    {
        V v = default;
        bool found = key is K k && ((IDictionary<K, V>)dictionary).TryGetValue(k, out v);
        value = v;
        return found;
    }

    public override bool SameKey(object dictionary, object a, object b) =>
        a is K x
        && b is K y
        && dictionary switch
        {
            Dictionary<K, V> d => d.Comparer.Equals(x, y),
            ConcurrentDictionary<K, V> d => d.Comparer.Equals(x, y),
            SortedDictionary<K, V> d => d.Comparer.Compare(x, y) == 0,
            SortedList<K, V> d => d.Comparer.Compare(x, y) == 0,
            ImmutableDictionary<K, V> d => d.KeyComparer.Equals(x, y),
            _ => EqualityComparer<K>.Default.Equals(x, y),
        };
}

/// <summary>The same for an IReadOnlyDictionary, whose way of comparing keys is unknown.</summary>
sealed class ReadOnlyLookup<K, V> : NetLookup
{
    public override bool Try(object dictionary, object key, out object value)
    {
        V v = default;
        bool found = key is K k && ((IReadOnlyDictionary<K, V>)dictionary).TryGetValue(k, out v);
        value = v;
        return found;
    }

    public override bool SameKey(object dictionary, object a, object b) =>
        a is K x && b is K y && EqualityComparer<K>.Default.Equals(x, y);
}

/// <summary>
/// An iteration over a dictionary by Ruby. It reads one entry at a time, so that it can stop early. Before Ruby changes the
/// dictionary it notes the keys that are left, because .NET's own enumerators do not allow changes.
/// </summary>
sealed class Walk
{
    readonly NetObject source;
    readonly IDictionary dictionary;
    IDictionaryEnumerator live;
    Queue<object> left;

    public Walk(NetObject source)
    {
        this.source = source;
        dictionary = ((NetClass)source.Class.Real()).Dictionary(source.Target);
        live = dictionary.GetEnumerator();
        lock (source)
            source.Walks = [.. Others(), new(this)];
    }

    public bool Next(out object key, out object value)
    {
        lock (this)
        {
            if (live != null && live.MoveNext())
            {
                (key, value) = (live.Key, live.Value);
                return true;
            }
            // as in a Hash: what was deleted does not come, and what was changed comes with the new value
            while (left != null && left.TryDequeue(out key))
                if (((NetClass)source.Class.Real()).Find(source.Target, key, out value))
                    return true;
        }
        key = value = null;
        return false;
    }

    void Note()
    {
        lock (this)
        {
            if (live == null)
                return;
            left = new();
            while (live.MoveNext())
                left.Enqueue(live.Key);
            Stop();
        }
    }

    void Stop()
    {
        (live as IDisposable)?.Dispose();
        live = null;
    }

    public void End()
    {
        lock (this)
            if (live != null)
                Stop();
        lock (source)
            source.Walks = Others() is { Length: > 0 } others ? others : null;
    }

    // weak, because an Enumerator that is not used to the end never ends its walk
    WeakReference<Walk>[] Others() =>
        [.. (source.Walks ?? []).Where(r => r.TryGetTarget(out var w) && w != this)];

    /// <summary>To be called before anything changes the dictionary.</summary>
    public static void BeforeChange(NetObject o)
    {
        if (o.Walks is { } all)
            foreach (var r in all)
                if (r.TryGetTarget(out var w))
                    w.Note();
    }
}

public static partial class RT
{
    /// <summary>The methods of Array and Hash that change the receiver.</summary>
    internal static readonly HashSet<string> Changes =
    [
        .. (
            "<< []= append clear collect! compact! concat delete delete_at delete_if fill filter! flatten! insert keep_if map! "
            + "pop prepend push reject! replace reverse! rotate! select! shift shuffle! slice! sort! sort_by! uniq! unshift "
            + "compare_by_identity default= default_proc= merge! rehash store transform_keys! transform_values! update"
        ).Split(),
    ];

    /// <summary>Also when nothing would change, like a frozen Array.</summary>
    static void CheckWritable(RBasic o)
    {
        if (o is NetObject && o.Class.Real() is NetClass { OnlyReads: true } c)
            NetMethod.Guard(() =>
                throw new NotSupportedException($"The {(c.IsList ? "list" : "dictionary")} is read-only.")
            );
    }

    /// <summary>
    /// A Ruby copy of a .NET list or dictionary for one method call. Only what the call changed is written back, so the rest
    /// keeps its exact .NET values and types. If something does not fit the element type, nothing is written.
    /// </summary>
    sealed class Borrowed
    {
        readonly NetObject source;
        readonly NetClass type;
        readonly List<object> keys = [], // of a dictionary
            items = [];
        readonly Value[] before; // the Ruby values of the items
        readonly RArray list;
        readonly RHash hash,
            hashBefore;

        public RBasic Copy => (RBasic)list ?? hash;

        public Borrowed(NetObject source)
        {
            // a list that contains itself gives a new copy on every level
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw Err(CSystemStackError, "stack level too deep");
            this.source = source;
            type = (NetClass)source.Class.Real();
            try
            {
                if (type.IsList)
                {
                    var from = type.List(source.Target);
                    if (type.OnlyReads)
                        // its indexer may take long, and its Count too
                        foreach (var x in from)
                            items.Add(x);
                    else
                    {
                        int n = from.Count;
                        for (int i = 0; i < n; i++)
                            items.Add(from[i]);
                    }
                    before = [.. items.Select(ToRuby)];
                    list = new([.. before]) { Frozen = !NetSharing.CanChange(source) };
                    return;
                }
                hash = new();
                var e = type.Dictionary(source.Target).GetEnumerator();
                using var _ = e as IDisposable;
                while (e.MoveNext())
                {
                    var (k, v) = (e.Key, e.Value);
                    hash.Set(ToRuby(k), ToRuby(v));
                    // for Ruby, the int 1 and the long 1 are the same key
                    if (hash.Count == keys.Count)
                        continue;
                    keys.Add(k);
                    items.Add(v);
                }
                hashBefore = new();
                hashBefore.CopyTable(hash);
                before = [.. hashBefore.Items().Select(x => x.V)];
                hash.Frozen = !NetSharing.CanChange(source);
            }
            catch (Exception e) when (Note(e))
            {
                throw; // never reached
            }
        }

        /// <summary>
        /// Converts back. Where a collection holds more than one type, an element that only moved is the same .NET object as before.
        /// </summary>
        Func<Value, object> Convert(Type to, bool replaced = false)
        {
            if (to == typeof(string) || to == typeof(long) || !to.IsAssignableFrom(typeof(long)))
                return v => type.Fit(v, to);
            var known = new Dictionary<(RBasic, long), object>();
            var letters = new Dictionary<string, object>();
            for (int i = 0; i < items.Count; i++)
            {
                var v = before[i];
                known.TryAdd((v.O, v.N), items[i]);
                // sort! and the like replace all elements, by strings that were read separately
                if (replaced && items[i] is char or string)
                    letters.TryAdd(items[i].ToString(), items[i]);
            }
            return v =>
                known.TryGetValue((v.O, v.N), out var x) && Matches(x, v) ? x
                : v.O is RString s && letters.TryGetValue(s.ToString(), out x) ? x
                : type.Fit(v, to);
        }

        public void WriteBack(string method)
        {
            if (list != null)
                WriteList(method == "replace");
            else
                WriteHash();
        }

        /// <summary>For when an error or a jump is on its way already, which must not be replaced by another error.</summary>
        public void TryWriteBack()
        {
            try
            {
                WriteBack(null);
            }
            catch (Exception e) when (e is not Unwind) { }
        }

        void WriteList(bool replaced)
        {
            var list = this.list.Now;
            int from = 0,
                same = 0; // at the end
            while (from < items.Count && from < list.Length && Matches(items[from], list[from]))
                from++;
            if (from == items.Count && from == list.Length)
                return;
            // the block may have changed the .NET list too, so what is there now counts
            var there = new List<object>(items.Count);
            NetMethod.Guard(() =>
            {
                foreach (var x in type.List(source.Target))
                    there.Add(x);
                return Nil;
            });
            from = 0;
            while (from < there.Count && from < list.Length && Matches(there[from], list[from]))
                from++;
            while (
                same < there.Count - from
                && same < list.Length - from
                && Matches(there[^(same + 1)], list[list.Length - same - 1])
            )
                same++;
            var now = list[from..(list.Length - same)].ToArray().Select(Convert(type.Item, replaced)).ToArray();
            var old = there[from..^same];
            NetMethod.Guard(() =>
            {
                Splice(type.List(source.Target), from, old, now);
                return Nil;
            });
        }

        void WriteHash()
        {
            if (!hash.Def.IsNil || hash.DefP != null)
                throw Err(CTypeError, "a .NET dictionary has no default value");
            if (hash.ById)
                throw Err(CTypeError, "a .NET dictionary cannot compare by identity");
            if (Unchanged())
                return;
            var gone = new List<object>();
            for (int i = 0; i < keys.Count; i++)
                if (!hash.Has(hashBefore.KeyAt(i)))
                    gone.Add(keys[i]);
            var set = new List<(object, object)>();
            var value = Convert(type.Value);
            foreach (var (k, v) in hash.Items())
            {
                int i = hashBefore.IndexOf(k);
                if (i < 0 || !Matches(items[i], v))
                    set.Add((i < 0 ? type.Key(k) : keys[i], value(v)));
            }
            NetMethod.Guard(() =>
            {
                var to = type.Dictionary(source.Target);
                Walk.BeforeChange(source);
                if (to.IsReadOnly)
                    throw new NotSupportedException("The dictionary is read-only.");
                foreach (var k in gone)
                    to.Remove(k);
                foreach (var (k, v) in set)
                    to[k] = v;
                return Nil;
            });
        }

        bool Unchanged()
        {
            var hash = this.hash.Now;
            if (hash.Count != keys.Count)
                return false;
            for (int i = hash.NextIndex(-1), j = 0; i >= 0; i = hash.NextIndex(i), j++)
                if (!Same(hash.KeyAt(i), hashBefore.KeyAt(j)) || !Matches(items[j], hash.ValueAt(i)))
                    return false;
            return true;
        }
    }

    /// <summary>Whether a Ruby value is what a .NET object was converted to.</summary>
    static bool Matches(object x, Value v)
    {
        if (v.O is RBig b)
            return x is System.Numerics.BigInteger or ulong && BI(ToRuby(x)) == b.V;
        if (v.O is not RString s)
            return Same(ToRuby(x), v) || v.O is NetObject { Target: ValueType t } && t.Equals(x);
        if (x is char c)
            return s.L <= 4 && s.ToString() == c.ToString();
        if (x is RubyString shared)
            return shared.Inner == s;
        if (x is not string text)
            return false;
        // without making a string of it, as long as it is ASCII
        for (int i = 0; i < text.Length; i++)
        {
            if (i >= s.L)
                return false;
            if (text[i] >= 0x80 || s.B[i] >= 0x80)
                return s.ToString() == text;
            if (s.B[i] != text[i])
                return false;
        }
        return s.L == text.Length;
    }

    /// <summary>Replaces a part of a list, changing as few positions as it can.</summary>
    static void Splice(IList to, int from, List<object> old, object[] now)
    {
        static bool Same(object a, object b) =>
            ReferenceEquals(a, b)
            || a is ValueType or string && a.Equals(b)
            || a is RubyString x && b is RubyString y && x.Inner == y.Inner;
        if (old.Count == now.Length && old.Zip(now).All(x => Same(x.First, x.Second)))
            return;
        if (to.IsReadOnly || to.IsFixedSize && now.Length != old.Count)
            throw new NotSupportedException(
                to.IsReadOnly ? "The list is read-only." : "The list has a fixed size."
            );
        // if elements were only taken out, nothing else moves
        var gone = new List<int>();
        int kept = 0;
        for (int i = 0; i < old.Count; i++)
            if (kept < now.Length && Same(old[i], now[kept]))
                kept++;
            else
                gone.Add(i);
        // taking them out one by one takes long for many; nobody watches these types
        bool plain = to is ArrayList || to.GetType() is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(List<>);
        if (kept == now.Length && (gone.Count < 16 || !plain))
        {
            for (int i = gone.Count - 1; i >= 0; i--)
                to.RemoveAt(from + gone[i]);
            return;
        }
        for (int i = 0; i < now.Length; i++)
            if (i >= old.Count)
                to.Insert(from + i, now[i]);
            else if (!Same(old[i], now[i]))
                to[from + i] = now[i];
        for (int i = old.Count - 1; i >= now.Length; i--)
            to.RemoveAt(from + i);
    }

    /// <summary>A method of Array or Hash, run on a copy of a .NET collection.</summary>
    [StackTraceHidden]
    sealed class Relay : MN
    {
        // these answer with the receiver, which for them has to be a real Array or Hash
        static readonly HashSet<string> converts =
        [
            "to_a",
            "to_ary",
            "deconstruct",
            "to_h",
            "to_hash",
            "__to_h",
            "deconstruct_keys",
        ];

        readonly Code m;
        readonly bool convert,
            changes;

        public Relay(Code m)
        {
            this.m = m;
            changes = Changes.Contains(m.Name);
            convert = converts.Contains(m.Name);
            (Arity, MaxArgs) = (m.Arity, m.MaxArgs);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            if (changes)
                CheckWritable(s.O);
            var on = new Borrowed((NetObject)s.O);
            var r = Nil;
            bool returned = false;
            try
            {
                r = m.CallN(on.Copy, b, a);
                returned = !IsUnw(r);
            }
            finally
            {
                // also when the block left with break or an error: what it did up to then counts
                if (!returned)
                    on.TryWriteBack();
            }
            if (returned)
                on.WriteBack(m.Name);
            return IsEnumerator(r, on) ? m.CallN(s, b, a) : Result(s, on, r);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
        {
            if (changes)
                CheckWritable(s.O);
            var on = new Borrowed((NetObject)s.O);
            var r = Nil;
            bool returned = false;
            try
            {
                r = await m.ACallN(on.Copy, b, a);
                returned = !IsUnw(r);
            }
            finally
            {
                if (!returned)
                    on.TryWriteBack();
            }
            if (returned)
                on.WriteBack(m.Name);
            return IsEnumerator(r, on) ? m.CallN(s, b, a) : Result(s, on, r);
        }

        // without a block many methods return an Enumerator for later, which must not be for the copy
        static bool IsEnumerator(Value r, Borrowed on) =>
            r.O is RObject and not NetObject
            && r.O.Class.Name == "Enumerator"
            && IvAt(r, "@__o").O == on.Copy;

        Value Result(Value s, Borrowed on, Value r)
        {
            if (r.O != on.Copy)
                return r;
            if (!convert)
                return s;
            r.O.Frozen = false;
            return r;
        }
    }

    /// <summary>A .NET list or dictionary as an Array or a Hash; other values as they are.</summary>
    static Value Plain(Value v) =>
        v.O is NetObject n && n.Class.Real() is NetClass { IsList: true } or NetClass { IsDictionary: true }
            ? new Borrowed(n).Copy
            : v;

    /// <summary>Some elements of a list. The range must be inside it.</summary>
    static Value Part(Value s, int from, int n) =>
        NetMethod.Guard(() =>
        {
            var l = NetL(s);
            var r = new Value[n];
            if (from == 0 && NetType(s).OnlyReads)
            {
                int i = 0;
                foreach (var x in l)
                {
                    if (i == n)
                        break;
                    r[i++] = ToRuby(x);
                }
                return new RArray(r[..i]);
            }
            for (int i = 0; i < n; i++)
                r[i] = ToRuby(l[from + i]);
            return new RArray(r);
        });

    /// <summary>
    /// A method that a class with only the read-only interface may need another version of. Everything is looked up when it is
    /// called, since Ruby can redefine all of it.
    /// </summary>
    [StackTraceHidden]
    abstract class ByInterfaceMethod(RClass to, string name) : MN
    {
        // the one in the module, or null if it is that of Array or Hash
        readonly Code usual = to.M.GetValueOrDefault(name);

        internal override bool PassesOn => usual == null;

        ByInterfaceMethod forPrelude;
        bool original;

        internal override Code ForPrelude
        {
            get
            {
                if (forPrelude != null || !PassesOn)
                    return forPrelude ?? this;
                var copy = (ByInterfaceMethod)MemberwiseClone();
                copy.original = true;
                copy.forPrelude = copy;
                return forPrelude = copy;
            }
        }

        protected Code Usual(Value s) =>
            usual ?? (original ? CoreMethod(s, name, to) : s.O.Class.FindAfter(to, name));

        protected abstract Code Choose(NetClass type, Value s, Proc b, int args);

        Code For(Value s, Proc b, int args) =>
            s.O.Class.Real() is NetClass { OnlyReads: true } type ? Choose(type, s, b, args) : Usual(s);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw0(Value s, Proc b) => For(s, b, 0).Call0(s, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value x) => For(s, b, 1).Call1(s, b, x);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value x, Value y) => For(s, b, 2).Call2(s, b, x, y);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => For(s, b, a.Length).CallN(s, b, a);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
            await For(s, b, a.Length).ACallN(s, b, a);

        public static void Define(RClass to, string name, RClass from, Func<ByInterfaceMethod> make)
        {
            var like = to.M.GetValueOrDefault(name) ?? from.M[name];
            var m = make();
            (m.Arity, m.MaxArgs, m.V) = (like.Arity, like.MaxArgs, like.V);
            Def(to, name, m);
        }
    }

    /// <summary>One that changes the receiver. The class may have a member of that name, while Ruby's could only raise.</summary>
    [StackTraceHidden]
    sealed class ChangeMethod(RClass to, string name) : ByInterfaceMethod(to, name)
    {
        protected override Code Choose(NetClass type, Value s, Proc b, int args) =>
            type.OwnChange(Name) ?? Usual(s);
    }

    /// <summary>
    /// One that reads all elements. Array does so by position, which may take long in a class of which nothing is known. Enumerable
    /// uses the enumerator.
    /// </summary>
    [StackTraceHidden]
    sealed class ReadMethod(RClass to, string name, Code byPosition, Code byEnumerator) : ByInterfaceMethod(to, name)
    {
        protected override Code Choose(NetClass type, Value s, Proc b, int args)
        {
            var m = Usual(s);
            // not if Ruby redefined it; without a block, count and the Enumerator of each only need the size
            return m.Origin == byPosition.Origin && !(Name is "count" or "each" && b == null && args == 0) ? byEnumerator : m;
        }
    }

    static int SizeOf(Value s) => (int)NetMethod.Guard(() => (long)NetL(s).Count).N;

    static NetClass NetType(Value s) => (NetClass)s.O.Class.Real();

    static IList NetL(Value s) => NetType(s).List(((NetObject)s.O).Target);

    static IDictionary NetD(Value s) => NetType(s).Dictionary(((NetObject)s.O).Target);

    static void Thaw(Value s)
    {
        if (!NetSharing.CanChange((NetObject)s.O))
            Fz(s.O);
        CheckWritable(s.O);
    }

    static Value AddTo(Value s, Value[] a)
    {
        Thaw(s);
        var type = NetType(s);
        var items = Array.ConvertAll(a, v => type.Fit(v, type.Item));
        return NetMethod.Guard(() =>
        {
            var l = NetL(s);
            foreach (var x in items)
                l.Add(x);
            return s;
        });
    }

    /// <summary>Removes and returns the element at a position; nil if there is none.</summary>
    static Value TakeAt(Value s, long i)
    {
        Thaw(s);
        return NetMethod.Guard(() =>
        {
            var l = NetL(s);
            if (i < 0)
                i += l.Count;
            if (i < 0 || i >= l.Count)
                return Nil;
            var v = ToRuby(l[(int)i]);
            l.RemoveAt((int)i);
            return v;
        });
    }

    static Value ItemAt(Value s, long i) =>
        NetMethod.Guard(() =>
        {
            var l = NetL(s);
            int n = l.Count;
            if (i < 0)
                i += n;
            return i >= 0 && i < n ? ToRuby(l[(int)i]) : Nil;
        });

    static Value PutAt(Value s, long i, Value v)
    {
        Thaw(s);
        var type = NetType(s);
        int n = 0;
        NetMethod.Guard(() => n = NetL(s).Count);
        long at = i < 0 ? i + n : i;
        if (at < 0)
            throw Err(CIndexError, $"index {i} too small for array; minimum: -{n}");
        if (at > n && type.Item.IsValueType && Nullable.GetUnderlyingType(type.Item) == null)
            throw Err(
                CIndexError,
                $"index {i} out of range for a .NET list of size {n}: there is no nil to put before it"
            );
        if (at > int.MaxValue / 16)
            throw Err(CIndexError, $"index {i} too big");
        var x = type.Fit(v, type.Item);
        return NetMethod.Guard(() =>
        {
            var l = NetL(s);
            while (l.Count < at)
                l.Add(null);
            if (at == l.Count)
                l.Add(x);
            else
                l[(int)at] = x;
            return v;
        });
    }

    /// <summary>list[...] and list[...] = v: positions and ranges as in Array, anything else for the type's own indexer.</summary>
    sealed class ListIndex(Code onCopy, bool set) : MN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            if (a.Length == (set ? 2 : 1))
            {
                if (a[0].O == null)
                    return set ? PutAt(s, a[0].N, a[1]) : ItemAt(s, a[0].N);
                if (a[0].O is RString or RSymbol or NetObject)
                    return Send(s, set ? "__item=" : "__item", a);
                if (a[0].O is not RRange && !(a[0].O is RObject && !Responds(a[0], "to_int")))
                    return CallN(s, b, [ToLong(a[0]), .. a[1..]]);
                if (!set && a[0].O is RRange r)
                    return RangeOf(r, SizeOf(s)) is { } q ? Part(s, q.Start, q.Length) : Nil;
            }
            else if (!set && a.Length == 2)
            {
                long i = ToLong(a[0]),
                    n = ToLong(a[1]);
                int size = SizeOf(s);
                if (i < 0)
                    i += size;
                return i < 0 || i > size || n < 0 ? Nil : Part(s, (int)i, (int)Math.Min(n, size - i));
            }
            return onCopy.CallN(s, b, a);
        }
    }

    static bool Lookup(Value s, Value k, out object key, out object value)
    {
        var type = NetType(s);
        foreach (var x in type.Keys(k))
            try
            {
                if (type.Find(((NetObject)s.O).Target, x, out value))
                {
                    key = x;
                    return true;
                }
            }
            // a sorted dictionary cannot compare it with its keys, so it is not there
            catch (Exception e) when (x is RubyString && e is (InvalidOperationException or ArgumentException)) { }
        key = value = null;
        return false;
    }

    /// <summary>The value for a key, or null when there is none.</summary>
    static Value? ValueFor(Value s, Value k)
    {
        bool found = false;
        var v = NetMethod.Guard(() => (found = Lookup(s, k, out _, out var x)) ? ToRuby(x) : Nil);
        return found ? v : default(Value?);
    }

    /// <summary>Stores keys and values that alternate. All are converted first, so either all fit or nothing changes.</summary>
    static void PutAll(Value s, ReadOnlySpan<Value> a)
    {
        Thaw(s);
        var type = NetType(s);
        var set = new List<(object, object)>();
        for (int i = 0; i < a.Length; i += 2)
        {
            var (k, value) = (a[i], type.Fit(a[i + 1], type.Value));
            object key = null;
            NetMethod.Guard(() => Lookup(s, k, out key, out _));
            set.Add((key ?? type.Key(k), value));
        }
        NetMethod.Guard(() =>
        {
            Walk.BeforeChange((NetObject)s.O);
            var d = NetD(s);
            foreach (var (k, v) in set)
                d[k] = v;
            return Nil;
        });
    }

    static KeyValuePair<string, Code>[] arrayBuiltins; // those written in C#

    /// <summary>After the prelude: the methods that Array and Hash have themselves, for .NET collections.</summary>
    public static void BootContainers()
    {
        // the Array methods in prelude.rb work on a list as they are, one element at a time
        foreach (var (n, m) in arrayBuiltins)
            if (!n.StartsWith("initialize"))
                Relayed(NetList, n, m);
        foreach (var (n, m) in CHash.M)
            if (!n.StartsWith("initialize") && n is not ("to_proc" or "freeze"))
                Relayed(NetDict, n, m);
        static void Relayed(RClass to, string n, Code m)
        {
            // what prelude.rb defines in ArrayLike and HashLike goes first
            if (!to.M.ContainsKey(n))
                Def(to, n, new Relay(m) { V = m.V });
        }

        // ---- lists
        var l = NetList;
        Def(l, "[]", new ListIndex(l.M["[]"], false) { Arity = -2, MaxArgs = 2 });
        Also(l, "[]", "slice");
        Def(l, "[]=", new ListIndex(l.M["[]="], true) { Arity = -3, MaxArgs = 3 });
        F0 size = s => NetMethod.Guard(() => (long)NetL(s).Count);
        D0(l, "size", size);
        D0(l, "length", size);
        D0(l, "empty?", s => NetMethod.Guard(() => NetL(s).Count == 0));
        D1(l, "at", (s, i) => ItemAt(s, ToLong(i)));
        D1(l, "<<", (s, v) =>
        {
            Thaw(s);
            var type = NetType(s);
            var x = type.Fit(v, type.Item);
            return NetMethod.Guard(() =>
            {
                NetL(s).Add(x);
                return s;
            });
        });
        foreach (var n in new[] { "first", "take" })
        {
            var negative = n == "take" ? "attempt to take negative size" : "negative array size";
            DA(l, n, n == "take" ? 1 : 0, 1, (s, b, a) =>
                a.Length == 0 ? ItemAt(s, 0) : Part(s, 0, Upto(a[0], SizeOf(s), negative))
            );
        }
        DA(l, "last", 0, 1, (s, b, a) =>
        {
            if (a.Length == 0)
                return ItemAt(s, -1);
            int size = SizeOf(s),
                n = Upto(a[0], size);
            return Part(s, size - n, n);
        });
        var valuesAt = l.M["values_at"];
        DA(l, "values_at", 0, -1, (s, b, a) =>
            a.Any(i => i.O is RRange)
                ? valuesAt.CallN(s, b, a)
                : new RArray(Array.ConvertAll(a, i => ItemAt(s, ToLong(i))))
        );
        DA(l, "dig", 1, -1, (s, b, a) => CHash.M["dig"].CallN(s, b, a));
        var includes = CEnumerable.M["include?"];
        D1(l, "include?", (s, a) =>
        {
            if (NetType(s).OnlyReads)
                return includes.Call1(s, null, a);
            for (int i = 0; i < SizeOf(s); i++)
                if (Eq(ItemAt(s, i), a))
                    return true;
            return false;
        });
        // for ArrayLike#__keep: elements as the .NET objects they are
        D0(l, "__kept", s => new Holder(new List<object>()));
        D1(l, "__raw", (s, i) => NetMethod.Guard(() => new Holder(NetL(s)[(int)i.N])));
        DA(l, "__hold", 2, 2, (s, b, a) =>
        {
            ((List<object>)((Holder)a[0].O).O2).Add(((Holder)a[1].O).O2);
            return Nil;
        });
        // the elements before i become the ones that were kept; tells if any was not
        DA(l, "__settle", 3, 3, (s, b, a) =>
        {
            var now = (List<object>)((Holder)a[0].O).O2;
            int i = (int)a[1].N;
            bool fewer = now.Count != i;
            try
            {
                NetMethod.Guard(() =>
                {
                    var to = NetL(s);
                    i = Math.Min(i, to.Count);
                    var old = new List<object>(i);
                    for (int j = 0; j < i; j++)
                        old.Add(to[j]);
                    Splice(to, 0, old, [.. now]);
                    return Nil;
                });
            }
            // an error or a jump is on its way already
            catch (Exception e) when (!Truthy(a[2]) && e is not Unwind) { }
            return fewer;
        });
        DA(l, "push", 0, -1, (s, b, a) => AddTo(s, a));
        DA(l, "append", 0, -1, (s, b, a) => AddTo(s, a));
        D1(l, "delete_at", (s, i) => TakeAt(s, ToLong(i)));
        D0(l, "clear", s =>
        {
            Thaw(s);
            return NetMethod.Guard(() =>
            {
                NetL(s).Clear();
                return s;
            });
        });
        // with a count, on a copy
        void Ends(string n, F0 one)
        {
            var more = l.M[n];
            DA(l, n, 0, 1, (s, b, a) => a.Length == 0 ? one(s) : more.CallN(s, b, a));
        }
        Ends("shift", s => TakeAt(s, 0));
        Ends("pop", s => TakeAt(s, -1));

        // ---- dictionaries
        var h = NetDict;
        D1(h, "[]", (s, k) =>
            ValueFor(s, k) ?? (NetType(s).HasOtherIndexer(k) ? Send(s, "__item", [k]) : Nil)
        );
        DA(h, "[]=", 2, 2, (s, b, a) =>
        {
            PutAll(s, a);
            return a[1];
        });
        Also(h, "[]=", "store");
        D1(h, "key?", (s, k) => ValueFor(s, k).HasValue);
        Also(h, "key?", "include?", "has_key?", "member?");
        F0 count = s => NetMethod.Guard(() => (long)NetD(s).Count);
        D0(h, "size", count);
        Also(h, "size", "length");
        D0(h, "empty?", s => NetMethod.Guard(() => NetD(s).Count == 0));
        DA(h, "fetch", 1, 2, (s, b, a) =>
            ValueFor(s, a[0])
            ?? (
                b != null ? Un(b.Call1(b.Self, null, a[0]))
                : a.Length > 1 ? a[1]
                : throw KeyErr(s, a[0])
            )
        );
        DA(h, "delete", 1, 1, (s, b, a) =>
        {
            Thaw(s);
            if (ValueFor(s, a[0]) is not { } v)
                return b == null ? Nil : Un(b.Call1(b.Self, null, a[0]));
            return NetMethod.Guard(() =>
            {
                Walk.BeforeChange((NetObject)s.O);
                if (Lookup(s, a[0], out var key, out _))
                    NetD(s).Remove(key);
                return v;
            });
        });
        D0(h, "clear", s =>
        {
            Thaw(s);
            return NetMethod.Guard(() =>
            {
                Walk.BeforeChange((NetObject)s.O);
                NetD(s).Clear();
                return s;
            });
        });
        // these compare keys as the dictionary does, like []
        DA(h, "values_at", 0, -1, (s, b, a) =>
            new RArray(Array.ConvertAll(a, k => ValueFor(s, k) ?? Nil))
        );
        D1(h, "assoc", (s, k) =>
            NetMethod.Guard(() =>
            {
                if (!Lookup(s, k, out var key, out var value))
                    return Nil;
                // the key as it is stored, which only reading the entries tells
                var (type, d) = (NetType(s), ((NetObject)s.O).Target);
                var e = NetD(s).GetEnumerator();
                using var end = e as IDisposable;
                while (e.MoveNext())
                    if (type.SameKey(d, key, e.Key))
                        return new RArray([ToRuby(e.Key), ToRuby(e.Value)]);
                return new RArray([ToRuby(key), ToRuby(value)]);
            })
        );
        DA(h, "slice", 0, -1, (s, b, a) =>
        {
            var r = new RHash();
            foreach (var k in a)
                NetMethod.Guard(() =>
                {
                    if (Lookup(s, k, out var key, out var value))
                        r.Set(ToRuby(key), ToRuby(value));
                    return Nil;
                });
            return r;
        });
        DA(h, "except", 0, -1, (s, b, a) =>
            NetMethod.Guard(() =>
            {
                var (type, d) = (NetType(s), ((NetObject)s.O).Target);
                var without = new List<object>();
                foreach (var k in a)
                    if (Lookup(s, k, out var key, out _))
                        without.Add(key);
                var r = new RHash();
                var e = NetD(s).GetEnumerator();
                using var end = e as IDisposable;
                while (e.MoveNext())
                    if (!without.Any(k => type.SameKey(d, k, e.Key)))
                        r.Set(ToRuby(e.Key), ToRuby(e.Value));
                return r;
            })
        );
        // for HashLike
        DA(h, "__put_all", 2, 2, (s, b, a) =>
        {
            try
            {
                PutAll(s, Ar(a[0]).Now);
            }
            // an error or a jump is on its way already
            catch (Exception e) when (!Truthy(a[1]) && e is not Unwind) { }
            return Nil;
        });
        D0(h, "__walk", s => NetMethod.Guard(() => new Holder(new Walk((NetObject)s.O))));
        D1(h, "__walk_next", (s, w) =>
            NetMethod.Guard(() =>
                ((Walk)((Holder)w.O).O2).Next(out var k, out var v)
                    ? new RArray([ToRuby(k), ToRuby(v)])
                    : Nil
            )
        );
        D1(h, "__walk_end", (s, w) =>
        {
            ((Walk)((Holder)w.O).O2).End();
            return Nil;
        });
        DA(h, "dig", 1, -1, (s, b, a) => CHash.M["dig"].CallN(s, b, a));

        // ---- with only the read-only interface
        foreach (var n in Changes)
        {
            if (CArray.M.ContainsKey(n))
                ByInterfaceMethod.Define(l, n, CArray, () => new ChangeMethod(l, n));
            if (CHash.M.ContainsKey(n))
                ByInterfaceMethod.Define(h, n, CHash, () => new ChangeMethod(h, n));
        }
        var reads =
            "each map collect select filter reject find detect find_index index count all? any? none? one? take_while drop_while "
            + "sort_by to_h uniq zip cycle reverse_each";
        foreach (var n in reads.Split())
            // what is written in C# works on a copy, which is read once
            if (!l.M.ContainsKey(n))
            {
                var by = n switch
                {
                    "each" => NetEnumerable.M[n],
                    "index" => CEnumerable.M["find_index"],
                    // these need all elements before they begin, or answer as Array does and not Enumerable
                    "to_h" or "reverse_each" => new Relay(CArray.M[n]),
                    _ => CEnumerable.M[n],
                };
                ByInterfaceMethod.Define(l, n, CArray, () => new ReadMethod(l, n, CArray.M[n], by));
            }
    }
}
