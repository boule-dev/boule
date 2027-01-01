using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>Which objects several Ractors may use at the same time: those that never change, and neither does anything that they hold.</summary>
static class Sharing
{
    internal static HashSet<object> Seen() => new(ReferenceEqualityComparer.Instance);

    internal static bool IsShareable(Value v)
    {
        if (v.O is not { } o || o.KnownShareable || IsAlways(o))
            return true;
        if (!o.Frozen)
            return false;
        if (o is RString && !side.TryGetValue(o, out _))
        {
            o.KnowShareable();
            return true;
        }
        var seen = Seen();
        if (!IsShareable(v, seen))
            return false;
        foreach (RBasic x in seen)
            x.KnowShareable();
        return true;
    }

    static bool IsAlways(RBasic o) =>
        o is RClass or RSymbol or RBig or RactorObj or PortObj or REnc || o == NilO || o == TrueO || o == FalseO || o == FloatTag || CMovedObject is { } moved && o.Class == moved;

    static bool IsShareable(Value v, HashSet<object> seen)
    {
        if (v.O is not { } o || o.KnownShareable || IsAlways(o))
            return true;
        // a Proc and a Method are only when make_shareable has looked at them
        return o.Frozen && o is not MethodObj && MayBe(o) && (!seen.Add(o) || Parts(v).All(x => IsShareable(x, seen)));
    }

    /// <summary>Whether freezing makes it safe. Not for what has a state outside of its variables that a frozen one can change, too.</summary>
    internal static bool MayBe(RBasic o) =>
        o is RArray or RHash or RString or RRange or RRegexp or RMatch or RStruct or TimeObj or SetObj or IoObj or MethodObj
        || o is RObject { SharesWhenFrozen: true } && !IsEnumerator(o);

    /// <summary>It has the place where it is in its variables, but they are not all.</summary>
    internal static bool IsEnumerator(RBasic o)
    {
        for (var c = o.Class; c != null; c = c.Super)
            if (c.Name != null && c.Name.StartsWith("Enumerator") && (c.Name.Length == 10 || c.Name[10] == ':'))
                return true;
        return false;
    }

    /// <summary>The variables of an object that has no place for them itself.</summary>
    static Value[] Own(Value v)
    {
        if (!side.TryGetValue(v.O, out var vars))
            return [];
        lock (vars)
            return [.. vars.Values];
    }

    internal static IEnumerable<Value> Parts(Value v) =>
        v.O switch
        {
            RArray a => a.ToArray().Concat(Own(v)),
            RHash h => h.Items().ToArray().SelectMany(x => new[] { x.Item1, x.Item2 }).Append(h.Def).Append(h.DefP is { } p ? p : Nil).Concat(Own(v)),
            SetObj s => s.Items.Items().ToArray().Select(x => x.Item1).Concat(Slots(s)),
            RRange r => [r.A, r.B, .. Own(v)],
            MethodObj m => [m.Receiver, .. Slots(m)],
            RObject o => Slots(o).Concat(o.Refers),
            _ => Own(v),
        };

    /// <summary>
    /// For objects whose state C or C# knows alone. CRuby counts the table with their instance variables as something that Ractors cannot share, so any
    /// variable is too much, even with nil. That matters: a class in C without initialize_copy makes copies without what the struct had.
    /// </summary>
    internal static bool RefersOnlyShareables(Value v) => v.O is not RObject { Shape.Names.Length: > 0 } && Parts(v).All(IsShareable);

    static Value[] Slots(RObject o)
    {
        var all = new Value[o.Shape.Slots];
        for (int i = 0; i < all.Length; i++)
            all[i] = o.Slot(i).Get();
        return all;
    }

    /// <summary>Freezes it and everything that it holds.</summary>
    internal static Value MakeShareable(Value v)
    {
        MakeShareable(v, Seen());
        return v;
    }

    static void MakeShareable(Value v, HashSet<object> seen)
    {
        if (IsShareable(v) || !seen.Add(v.O))
            return;
        if (v.O is Proc p)
        {
            Isolation.MakeShareable(p);
            return;
        }
        bool alone = v.O is MethodObj or RObject { SharesAlone: true };
        // that of .NET is up to the program, which says with this that threads can share it
        if (v.O is not NetObject && !alone && !MayBe(v.O))
            throw Err(RactorError("Error"), $"can not make shareable object for {(v.O is Trace ? $"#<Thread::Backtrace:{AddressOf(v.O)}>" : Inspect(v))}");
        if (alone && !RefersOnlyShareables(v))
            throw Err(RactorError("Error"), $"can not make shareable object for {Inspect(v)} because it refers unshareable objects");
        if (!v.O.Frozen)
        {
            if (v.O is NetObject vouched)
                NetSharing.StillChanges(vouched);
            Send(v, "freeze");
            if (!v.O.Frozen)
                throw Err(RactorError("Error"), "#freeze does not freeze object correctly");
        }
        foreach (var x in Parts(v))
            MakeShareable(x, seen);
        if (alone || v.O is NetObject)
            v.O.KnowShareable();
    }
}

/// <summary>What another Ractor gets for an object of .NET.</summary>
enum NetPassing : byte
{
    /// <summary>An error, unless Ractor.make_shareable has got it.</summary>
    Refused,

    /// <summary>A struct that can change, with no references to objects that can.</summary>
    Copied,

    /// <summary>The same, but it cannot change: a readonly struct or an enum. To Ruby it is a value like an Integer, and frozen.</summary>
    Shared,
}

static class NetSharing
{
    internal static NetPassing Of(Type t) =>
        !t.IsValueType || !IsAlone(t) ? NetPassing.Refused
        : t.IsEnum || t.IsDefined(typeof(IsReadOnlyAttribute), false) ? NetPassing.Shared
        : NetPassing.Copied;

    /// <summary>
    /// Whether it refers to nothing but strings. An address is no reference to .NET, but what is there can change.
    /// </summary>
    static bool IsAlone(Type t) =>
        t == typeof(string)
        || t.IsPrimitive && t != typeof(nint) && t != typeof(nuint)
        || t.IsEnum
        || t.IsValueType
            && !t.IsPrimitive
            && t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).All(f => IsAlone(f.FieldType));

    internal static NetPassing Of(NetObject o) => o.Class.Real() is NetClass c ? c.Passing : NetPassing.Refused;

    static readonly ConditionalWeakTable<NetObject, object> changing = new();

    /// <summary>
    /// make_shareable freezes the object as Ruby sees it, with its instance variables. What it is in .NET, such as a ConcurrentDictionary, can still
    /// change: that is why the program shares it.
    /// </summary>
    internal static void StillChanges(NetObject o) => changing.AddOrUpdate(o, o.Target);

    internal static bool CanChange(NetObject o) => !o.Frozen || changing.TryGetValue(o, out _);
}

/// <summary>Cuts a block off from the variables around it.</summary>
static class Isolation
{
    static readonly ConcurrentDictionary<Type, (FieldInfo Env, Variable[] Outer, bool Tells)> known = new();

    readonly record struct Variable(char Use, string Name);

    /// <summary>Tells is false for a block of Boule's own Ruby code, such as the one of Proc#>>, which has no Signature.</summary>
    static (FieldInfo Env, Variable[] Outer, bool Tells) Of(Proc p) =>
        known.GetOrAdd(p.GetType(), static (type, p) => (
            type.GetField("e"),
            [.. (SignatureOf(p)?.Parameters ?? "").Split(' ').Where(x => x.Length > 0 && Signature.IsOuter(x[0])).Select(x => new Variable(x[0], x[1..]))],
            SignatureOf(p) != null
        ), p);

    static void Refuse(IEnumerable<Variable> outer, string what)
    {
        var names = outer.Where(v => v.Name != "yield").Select(v => v.Name).ToArray();
        bool yields = outer.Any(v => v.Name == "yield");
        if (names.Length > 0)
            throw Err(
                CArgumentError,
                $"can not {what} because it accesses outer variables ({string.Join(", ", names)}){(yields ? " and uses 'yield'" : "")}."
            );
        if (yields)
            throw Err(CArgumentError, $"can not {what} because it uses 'yield'.");
    }

    /// <summary>The block of a new Ractor.</summary>
    internal static Proc Isolate(Proc p)
    {
        if (p is CodeProc)
            return p;
        p = p.Compiled;
        var (env, outer, tells) = Of(p);
        if (!tells)
            return p; // CRuby has a function of C there, which keeps what it uses, too
        if (outer.Length > 0)
            Refuse(outer, "isolate a Proc");
        var copy = CopyProc(p, p.Class);
        env?.SetValue(copy, Without((Env)env.GetValue(p), []));
        copy.OuterBlk = null;
        return copy;
    }

    internal static Proc MakeShareable(Proc p, Value? self = null, bool dup = false)
    {
        if (dup)
            p = CopyProc(p, p.Class);
        if (p.Compiled is var compiled && compiled != p)
        {
            MakeShareable(compiled, self);
            p.Self = compiled.Self;
            p.Frozen = true;
            p.KnowShareable();
            return p;
        }
        if (p is not CodeProc && Of(p) is { Tells: false, Env: not null })
            throw Err((RClass)CObject.K["RuntimeError"].O, "not supported yet"); // as in CRuby, where it is a function of C
        if (self is { } s)
            p.Self = s;
        if (!Sharing.IsShareable(p is CodeProc { FromMethod: true } m ? m.Recv : p.Self))
            throw Err(RactorError("IsolationError"), $"Proc's self is not shareable: {Inspect(p)}");
        if (p is not CodeProc)
        {
            var (env, outer, _) = Of(p);
            if (outer.Length > 0)
                Refuse(outer.Where(v => v.Use == Signature.Assigns || v.Name == "yield"), "make a Proc shareable");
            env?.SetValue(p, Without((Env)env.GetValue(p), outer));
        }
        p.Frozen = true;
        p.KnowShareable();
        return p;
    }

    static readonly ConcurrentDictionary<Type, (FieldInfo Next, (string Name, FieldInfo Slot)[] Slots)> layouts = new();

    /// <summary>The variables that an Env with Cut has kept, if any.</summary>
    static readonly ConditionalWeakTable<Env, string[]> keeps = new();

    /// <summary>The same kind of variables, with only those that the block reads. Nobody can change them.</summary>
    static Env Without(Env from, Variable[] kept)
    {
        if (from == null)
            return null;
        var (next, slots) = layouts.GetOrAdd(from.GetType(), static t => (
            t.GetField("p"),
            [.. t.GetFields().Where(f => f.FieldType == typeof(Slot)).Select(f => (f.Name[2..], f))]
        ));
        var copy = (Env)Activator.CreateInstance(from.GetType());
        copy.Cut = true;
        List<string> names = null;
        if (kept.Length > 0)
            foreach (var (name, field) in slots)
            {
                int at = Array.FindIndex(kept, v => v.Name == name);
                if (at < 0)
                    continue;
                var v = ((Slot)field.GetValue(from)).Get();
                if (kept[at].Use == Signature.ReadsChanging)
                    throw Err(RactorError("IsolationError"), $"cannot make a shareable Proc because the outer variable '{name}' may be reassigned.");
                if (!Sharing.IsShareable(v))
                    throw Err(
                        RactorError("IsolationError"),
                        $"cannot make a shareable Proc because it can refer unshareable object {Inspect(v)} from variable '{name}'"
                    );
                var slot = new Slot();
                slot.Set(v);
                field.SetValue(copy, slot);
                (names ??= []).Add(name);
                kept = [.. kept[..at], .. kept[(at + 1)..]]; // one further out has the same name, but is not it
            }
        if (names != null)
            keeps.Add(copy, [.. names]);
        next?.SetValue(copy, Without((Env)next.GetValue(from), kept));
        return copy;
    }

    /// <summary>Whether Hides is true for any variable.</summary>
    internal static bool IsCut(BindObj b)
    {
        var (e, s) = b.Variables;
        if (s.Env == null)
            s = s.NextEnv();
        for (; s != null && e != null; s = s.NextEnv())
        {
            if (e.Cut)
                return true;
            e = s.NextEnv() == null ? null : (Env)s.EnvP.GetValue(e);
        }
        return false;
    }

    /// <summary>Whether code given to eval must not see this variable, because the block around it does not mention it.</summary>
    /// <param name="e">Where the variable is.</param>
    internal static bool Hides(Env e, string name) => e is { Cut: true } && !(keeps.TryGetValue(e, out var kept) && kept.Contains(name));

    /// <param name="of">One of the scopes of the binding, with the variable.</param>
    internal static bool Hides(BindObj b, Scope of, string name)
    {
        var (e, s) = b.Variables;
        if (s.Env == null)
            s = s.NextEnv();
        while (s != null && e != null)
        {
            if (s == of)
                return Hides(e, name);
            if (s.NextEnv() is not { } next)
                break;
            e = (Env)s.EnvP.GetValue(e);
            s = next;
        }
        return false;
    }
}

public static partial class RT
{
    /// <summary>For the compiler of code for eval, see Isolation.</summary>
    public static bool IsCut(BindObj b) => Isolation.IsCut(b);

    public static bool IsHidden(BindObj b, Scope of, string name) => Isolation.Hides(b, of, name);

    /// <summary>The errors are classes in Ractor.</summary>
    internal static RClass RactorError(string name) => (RClass)CRactor.K[name].O;
}
