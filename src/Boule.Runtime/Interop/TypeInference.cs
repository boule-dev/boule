using System.Reflection;

namespace Boule.Runtime;

/// <summary>
/// Finds the type arguments of a generic method. C# goes by the types that expressions have at compile time, this by the objects
/// themselves. What a .NET object says goes before what a Ruby object looks like: an Integer added to a List&lt;int&gt; is an int.
/// </summary>
sealed class TypeInference
{
    readonly Dictionary<Type, List<Type>> known = new(),
        likely = new(); // null for nil
    readonly HashSet<Type> anything = []; // an empty Ruby collection does not say more
    bool ambiguous;

    /// <summary>The type arguments, or null if they cannot be found. The parameters are those of the arguments.</summary>
    public static Type[] Find(MethodInfo m, IReadOnlyList<Type> ps, Value[] args)
    {
        var x = new TypeInference();
        var returned = new HashSet<Type>(); // by blocks
        for (int i = 0; i < args.Length; i++)
            if (args[i].O == NetMethod.LeftOut.O)
                continue;
            else if (args[i].O is not (Proc or MethodObj))
                x.Collect(ps[i], args[i]);
            else if (BlockDelegates.IsDelegate(ps[i]))
                Parameters(BlockDelegates.Invoke(ps[i]).ReturnType, returned);
        if (x.ambiguous)
            return null;
        var exposed = new HashSet<Type>();
        Parameters(m.ReturnType, exposed);
        var found = m.GetGenericArguments();
        for (int i = 0; i < found.Length; i++)
            if ((found[i] = x.Fix(found[i], returned.Contains(found[i]), exposed.Contains(found[i]), m)) == null)
                return null;
        return found;
    }

    Type Fix(Type p, bool returned, bool exposed, MethodInfo m)
    {
        if (known.TryGetValue(p, out var all))
            return all.Find(t => all.TrueForAll(t.IsAssignableFrom)) ?? typeof(object);
        if (likely.TryGetValue(p, out all))
            return Common(all, returned);
        if (anything.Contains(p))
            return typeof(object);
        return !returned ? null
            : exposed || m.DeclaringType.Namespace != "System.Linq" ? typeof(object)
            : typeof(RubyKey);
    }

    /// <summary>A type for all these Ruby values, and for what a block returns, which may be anything.</summary>
    static Type Common(List<Type> all, bool returned)
    {
        // as an object, a Symbol would become a string
        if (all.Contains(typeof(RubyValue)))
            return typeof(RubyValue);
        var types = all.Where(t => t != null).Distinct().ToList();
        if (returned || types.Count == 0)
            return typeof(object);
        if (types.Count == 2 && types.Contains(typeof(long)) && types.Contains(typeof(System.Numerics.BigInteger)))
            types = [typeof(System.Numerics.BigInteger)];
        var one = types.Find(t => types.TrueForAll(t.IsAssignableFrom));
        return one == null || one.IsValueType && all.Contains(null) ? typeof(object) : one;
    }

    static Type Natural(Value v, bool inside) =>
        v.IsNil ? null
        : v.O is RSymbol ? typeof(RubyValue)
        // whatever is in them, now or later; but as elements they are compared like Ruby does it, as a RubyValue
        : v.O is RArray && !inside ? typeof(IList<object>)
        : v.O is RHash && !inside ? typeof(IDictionary<object, object>)
        : RT.ToNet(v).GetType();

    /// <param name="inside">It is one of several in a Ruby collection, so its type does not decide for the others.</param>
    void Collect(Type p, Value v, bool inside = false)
    {
        if (!p.ContainsGenericParameters)
            return;
        p = Nullable.GetUnderlyingType(p) ?? p;
        if (v.O is NetObject n)
            Collect(p, n.Target.GetType(), inside ? likely : known);
        else if (p.IsGenericParameter)
            Add(likely, p, Natural(v, inside));
        else if (v.O is RArray a && RT.ElementType(p) is { } item)
        {
            Parameters(item, anything);
            for (int i = 0; a.TryGet(i, out var x); i++)
                Collect(item, x, true);
        }
        else if (v.O is RHash h)
        {
            if (RT.DictionaryTypes(p) is { } of)
            {
                Parameters(p, anything);
                foreach (var (k, x) in h.Items())
                {
                    Collect(of[0], k, true);
                    Collect(of[1], x, true);
                }
            }
            else if (IsPairs(p))
                Add(
                    likely,
                    p.GetGenericArguments()[0],
                    typeof(KeyValuePair<,>).MakeGenericType(
                        Common([.. h.Items().Select(x => Natural(x.Item1, true))], false),
                        Common([.. h.Items().Select(x => Natural(x.Item2, true))], false)
                    )
                );
        }
    }

    /// <summary>IEnumerable&lt;T&gt; and the like, where a Hash gives pairs.</summary>
    public static bool IsPairs(Type p) =>
        p.IsInterface
        && p.GetGenericArguments() is [{ IsGenericParameter: true }]
        && RT.DictionaryTypes(p.GetGenericTypeDefinition().MakeGenericType(typeof(KeyValuePair<object, object>))) != null;

    void Collect(Type p, Type actual, Dictionary<Type, List<Type>> into)
    {
        if (p.IsGenericParameter)
            Add(into, p, actual);
        else if (p.IsArray)
        {
            if (actual.IsArray && actual.GetArrayRank() == p.GetArrayRank())
                Collect(p.GetElementType(), actual.GetElementType(), into);
        }
        else if (p.IsGenericType && p.ContainsGenericParameters)
        {
            var definition = p.GetGenericTypeDefinition();
            var family = definition.IsInterface ? actual.GetInterfaces().Prepend(actual) : Bases(actual);
            var same = family
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == definition)
                .Take(2)
                .ToArray();
            // as in C#, a class that is an IEnumerable<T> of two types does not say which one is meant
            ambiguous |= same.Length > 1;
            if (same.Length == 1)
                foreach (var (inner, given) in p.GetGenericArguments().Zip(same[0].GetGenericArguments()))
                    Collect(inner, given, into);
        }

        static IEnumerable<Type> Bases(Type t)
        {
            for (; t != null; t = t.BaseType)
                yield return t;
        }
    }

    static void Add(Dictionary<Type, List<Type>> to, Type p, Type t)
    {
        if (!to.TryGetValue(p, out var all))
            to[p] = all = [];
        if (!all.Contains(t))
            all.Add(t);
    }

    /// <summary>Whether a type only looks like this because Integers were taken for longs.</summary>
    public static bool HasLong(Type t) =>
        t == typeof(long)
        || t.HasElementType && HasLong(t.GetElementType())
        || t.IsGenericType && t.GetGenericArguments().Any(HasLong);

    /// <summary>The type parameters in a type.</summary>
    static void Parameters(Type t, HashSet<Type> into)
    {
        if (t.IsGenericParameter)
            into.Add(t);
        else if (t.HasElementType)
            Parameters(t.GetElementType(), into);
        else if (t.ContainsGenericParameters)
            foreach (var x in t.GetGenericArguments())
                Parameters(x, into);
    }
}
