using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// A `new` whose object can stay in local variables, and all methods that the code around has in place of calls on that object. See
/// "Objects that are not made" in docs/architecture.md.
/// </summary>
/// <param name="variables">The instance variables in the order in which initialize sets them, with commas in between.</param>
[method: CompiledCode]
public sealed class TemporarySite(string variables)
{
    /// <param name="Def">The def, or the .NET type of its code if it comes from a DLL. Null for one of attr_reader, and for initialize if there is none.</param>
    /// <param name="Variable">What one of attr_reader returns.</param>
    /// <param name="Own">Whether it can be private.</param>
    readonly record struct Method(string Name, object Def, string Variable, bool Own);

    /// <summary>What was found for a class while MethodEpoch had this value.</summary>
    /// <param name="Answer">What StaysLocal returns: Epoch, or 0 if the class or one of its methods is another one.</param>
    internal sealed record Seen(RClass Class, int Epoch, int Answer);

    static readonly Seen never = new(null, 0, 0);

    readonly List<Method> methods = [];
    string names = variables;
    IvSite[] sites;
    Code[] codes;
    internal Seen Last = never;

    /// <summary>The compiler knows them only at the end.</summary>
    public string Variables
    {
        get => names;
        set => names = value;
    }

    internal IvSite[] Sites => sites ??= names == "" ? [] : [.. names.Split(',').Select(n => new IvSite(n))];

    /// <returns>Which one it is, for CodeOf.</returns>
    public int Add(string name, object def, string variable, bool own)
    {
        var method = new Method(name, def, variable, own);
        int i = methods.IndexOf(method);
        if (i >= 0)
            return i;
        methods.Add(method);
        return methods.Count - 1;
    }

    /// <summary>For a DLL: the methods in the same order.</summary>
    [CompiledCode]
    public static TemporarySite With(TemporarySite site, string name, string variable, bool own)
    {
        site.methods.Add(new(name, null, variable, own));
        return site;
    }

    /// <summary>The same for a def.</summary>
    [CompiledCode]
    public static TemporarySite WithCode(TemporarySite site, string name, RuntimeTypeHandle code, bool own)
    {
        site.methods.Add(new(name, Type.GetTypeFromHandle(code), null, own));
        return site;
    }

    public IEnumerable<(string Name, object Def, string Variable, bool Own)> All => methods.Select(m => (m.Name, m.Def, m.Variable, m.Own));

    internal Code CodeAt(int i) => codes[i];

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal int Look(Value v)
    {
        int epoch = Volatile.Read(ref RT.MethodEpoch); // before looking: a change from now on makes what is found stale again
        if (v.O is not RClass { IsMod: false } c)
            return 0;
        var found = Find(c);
        // Code that runs already may still ask for the first ones. The same defs with other code (a def that ran twice) are rare.
        if (found != null && !(Interlocked.CompareExchange(ref codes, found, null) ?? found).AsSpan().SequenceEqual(found))
            found = null;
        Last = new(c, epoch, found != null ? epoch : 0);
        return Last.Answer;
    }

    Code[] Find(RClass c)
    {
        if (RT.WantsAllObjects || !RT.IsPlainNew(c))
            return null;
        var found = new Code[methods.Count];
        for (int i = 0; i < found.Length; i++)
        {
            var (name, def, variable, own) = methods[i];
            var m = c.Find(name);
            if (m is LazyCode lazy)
                m = RT.LoadedOf(c, name, lazy);
            bool same =
                m != null
                && (own || m.V == Vis.Public)
                && (
                    def is Type t ? m.GetType() == t
                    : def != null ? m.Def == def
                    : variable != null ? m is AttrR a && a.Variable == variable
                    : m.Owner == RT.CBasic
                )
                && RT.WithTrace(m, false) == m; // a TracePoint waits for calls
            if (!same)
                return null;
            found[i] = m;
        }
        return found;
    }
}

public static partial class RT
{
    /// <summary>Set once the program wants to see all objects there are, or where they were made. Then none stays in local variables.</summary>
    internal static bool WantsAllObjects { get; private set; }

    internal static void MakeAllObjects()
    {
        if (WantsAllObjects)
            return;
        WantsAllObjects = true;
        Interlocked.Increment(ref MethodEpoch);
    }

    /// <summary>Whether `new` of a class is Ruby's own, and makes a plain RObject.</summary>
    internal static bool IsPlainNew(RClass c)
    {
        if (ClassOf(c).Find("new") is not New)
            return false;
        if (!c.MakesPlain && !c.IsSing && c.Fields == null && c.Super != null)
            Alloc(c);
        return c.MakesPlain;
    }

    internal static Code LoadedOf(RClass c, string name, LazyCode lazy)
    {
        var m = lazy.Real();
        c.Loaded(name, lazy, m);
        return m;
    }

    /// <summary>
    /// Not 0 if an object of the class can stay in local variables. That number is MethodEpoch: as long as it is the same, the methods are the ones
    /// that the code expects.
    /// </summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int StaysLocal(TemporarySite s, Value c)
    {
        var last = s.Last;
        return c.O == last.Class && last.Epoch == MethodEpoch && last.Class.MakesPlain ? last.Answer : s.Look(c);
    }

    /// <summary>Whether that number is still right.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsStillLocal(int state) => state == MethodEpoch;

    /// <summary>The code of a method, for what looks for constants in it.</summary>
    [CompiledCode]
    public static Code CodeOf(TemporarySite s, int i) => s.CodeAt(i);

    /// <summary>Makes the object after all, with the variables that it has so far.</summary>
    /// <param name="c">Its class.</param>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made0(TemporarySite s, Value c) => RObject.New((RClass)c.O);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made1(TemporarySite s, Value c, Value x) => MadeOf(s, c, [x]);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made2(TemporarySite s, Value c, Value x, Value y) => MadeOf(s, c, [x, y]);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made3(TemporarySite s, Value c, Value x, Value y, Value z) => MadeOf(s, c, [x, y, z]);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made4(TemporarySite s, Value c, Value x, Value y, Value z, Value u) => MadeOf(s, c, [x, y, z, u]);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made5(TemporarySite s, Value c, Value x, Value y, Value z, Value u, Value v) => MadeOf(s, c, [x, y, z, u, v]);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Made6(TemporarySite s, Value c, Value x, Value y, Value z, Value u, Value v, Value w) => MadeOf(s, c, [x, y, z, u, v, w]);

    /// <summary>As LookFrom, for code in which self is such an object, or has been one.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Code LookFromTemporary(Site s, Value r, Value o, int state)
    {
        var e = s.E;
        return ClassOf(r) == e.Cls ? e.T : LookFromTemporaryNow(s, r, o, state);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Code LookFromTemporaryNow(Site s, Value r, Value o, int state) => LookFrom(s, r, SelfToLook(o, state));

    /// <summary>Something with the class of self, which is all that LookFrom needs.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value SelfToLook(Value o, int state) => state == 0 ? o : RObject.New((RClass)o.O);

    // The calls if something is not as expected: each is one method that is not inlined, since the JIT inlines only so much in the code around.

    static Code CodeFor(Site s, Value r, Value self) => s.Fcall ? Look(s, r) : LookFrom(s, r, self);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value Call0(Site s, Value r, Value self) => CodeFor(s, r, self).Raw0(r, null);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value Call1(Site s, Value r, Value self, Value x) => CodeFor(s, r, self).Raw1(r, null, x);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value Call2(Site s, Value r, Value self, Value x, Value y) => CodeFor(s, r, self).Raw2(r, null, x, y);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value Call3(Site s, Value r, Value self, Value x, Value y, Value z) => CodeFor(s, r, self).Raw3(r, null, x, y, z);

    static Value MadeOf(TemporarySite s, Value c, ReadOnlySpan<Value> all)
    {
        Value o = RObject.New((RClass)c.O);
        for (int i = 0; i < all.Length; i++)
            IvSet(s.Sites[i], o, all[i]);
        return o;
    }
}
