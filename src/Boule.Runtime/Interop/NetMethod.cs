using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Boule.Runtime;

/// <summary>
/// The .NET members behind one Ruby method name. A Task comes back as an ordinary object and is never waited for here, so
/// that awaiting one from a Fiber can be added through ACallN.
/// </summary>
[StackTraceHidden]
sealed class NetMethod(MemberInfo[] candidates, Type constructs = null, bool extension = false) : Code
{
    /// <summary>Its members are static and take the object as their first argument.</summary>
    public bool IsExtension => extension;

    /// <summary>Extension methods of the same name, as overloads of one.</summary>
    public static NetMethod Merge(List<NetMethod> all) =>
        all.Count == 1
            ? all[0]
            : new([.. all.SelectMany(m => m.Candidates).Distinct()], extension: true)
            {
                Name = all[0].Name,
                Owner = all[0].Owner,
            };

    MemberInfo[] Candidates => candidates;

    /// <summary>A member with its parameters. Reflection copies the parameter array on every request.</summary>
    sealed record Overload(MethodBase Member, ParameterInfo[] Params, bool Variadic)
    {
        public Overload(MethodBase m)
            : this(m, m.GetParameters(), false)
        {
            Variadic = Params.Length > 0 && Params[^1].IsDefined(typeof(ParamArrayAttribute));
        }

        /// <summary>Its type arguments have to be found for each call.</summary>
        public readonly bool Open = Member.ContainsGenericParameters;

        public bool Generic => Member.IsGenericMethod;

        /// <summary>The parameter that takes the block: the last one that is a delegate.</summary>
        public readonly int Block = Array.FindLastIndex(Params, p => BlockDelegates.IsDelegate(p.ParameterType));

        public Type For(int arg, bool expand) =>
            expand && arg >= Params.Length - 1 ? Params[^1].ParameterType.GetElementType() : Params[arg].ParameterType;

        // as reflection makes a method anew each time, and with it the code that calls it
        readonly ConcurrentDictionary<TypeList, Overload> closed = new();

        /// <summary>With type arguments that fit the arguments, or null.</summary>
        public Overload Close(Value[] args, bool expand)
        {
            if (args.Length > Params.Length && !expand || expand && !Params[^1].ParameterType.IsArray)
                return null;
            var ps = Array.ConvertAll(Enumerable.Range(0, args.Length).ToArray(), i => For(i, expand));
            return TypeInference.Find((MethodInfo)Member, ps, args) is { } types
                ? closed.GetOrAdd(new(types), Make)
                : null;
        }

        Overload Make(TypeList types)
        {
            try
            {
                return new(((MethodInfo)Member).MakeGenericMethod(types.Types));
            }
            catch (ArgumentException)
            {
                return null; // a constraint
            }
        }
    }

    readonly struct TypeList(Type[] types) : IEquatable<TypeList>
    {
        public readonly Type[] Types = types;

        public bool Equals(TypeList other) => Types.AsSpan().SequenceEqual(other.Types);

        public override bool Equals(object other) => other is TypeList t && Equals(t);

        public override int GetHashCode() => Types.Aggregate(0, HashCode.Combine);
    }

    Overload[] overloads;

    Overload[] Overloads =>
        overloads ??= candidates
            .OfType<MethodBase>()
            .Select(m => new Overload(m))
            .Where(o =>
                !o.Params.Any(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer || p.ParameterType.IsByRefLike)
                && !(o.Member is MethodInfo { ReturnType: { IsByRefLike: true } or { IsPointer: true } })
            )
            // GetMember also lists what a derived type hides or overrides with another return type
            .GroupBy(o =>
                (o.Generic ? o.Member.GetGenericArguments().Length : 0)
                + string.Join(",", o.Params.Select(p => p.ParameterType.AssemblyQualifiedName ?? p.ParameterType.ToString()))
            )
            .Select(g =>
                g.First(o =>
                    !g.Any(x => x.Member.DeclaringType.IsSubclassOf(o.Member.DeclaringType))
                )
            )
            .ToArray();

    // Replaced as a whole. If two threads add one at the same time, one gets lost and is made again.
    NetCall[] compiled = [];
    int calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value self, Proc block) =>
        block == null && Find(0, default, default, default) is { } known ? Run(known, self, default, default, default) : RawN(self, block, []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value self, Proc block, Value x) =>
        block == null && compiled.Length > 0
        && NetCall.Kind(x) is > 0 and var a
        && Find(a, x, default, default) is { } known
            ? Run(known, self, x, default, default)
            : RawN(self, block, [x]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value self, Proc block, Value x, Value y) =>
        block == null && compiled.Length > 0
        && NetCall.Kind(x) is > 0 and var a
        && NetCall.Kind(y) is > 0 and var b
        && Find(a | NetCall.With(b, 1), x, y, default) is { } known
            ? Run(known, self, x, y, default)
            : RawN(self, block, [x, y]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value self, Proc block, Value x, Value y, Value z) =>
        block == null && compiled.Length > 0
        && NetCall.Kind(x) is > 0 and var a
        && NetCall.Kind(y) is > 0 and var b
        && NetCall.Kind(z) is > 0 and var c
        && Find(a | NetCall.With(b, 1) | NetCall.With(c, 2), x, y, z) is { } known
            ? Run(known, self, x, y, z)
            : RawN(self, block, [x, y, z]);

    NetCall Find(uint kinds, Value x, Value y, Value z)
    {
        foreach (var known in compiled)
            if (known.Takes(kinds, x, y, z))
                return known.CanRun ? known : null;
        return null;
    }

    /// <summary>The same as RawN once it has chosen.</summary>
    Value Run(NetCall known, Value self, Value x, Value y, Value z)
    {
        var target = (self.O as NetObject)?.Target;
        if (target != null)
            Walk.BeforeChange((NetObject)self.O);
        RT.Out.TryFlush();
        Exception thrown;
        try
        {
            return known.Run(self, target, x, y, z);
        }
        catch (NetCall.Changed)
        {
            thrown = null;
        }
        catch (RubyException e)
        {
            thrown = new RubyError(e.Exc);
        }
        catch (Exception e) when (e is not Unwind && Jump(e) != null)
        {
            thrown = Jump(e);
        }
        catch (Exception e) when (RT.Note(e))
        {
            throw; // never reached
        }
        if (thrown == null)
            return RawN(self, null, new[] { x, y, z }[..known.Count]);
        throw thrown;
    }

    /// <summary>Compiles this call for the next time.</summary>
    void Compile(MethodBase chosen, Value[] args)
    {
        var known = compiled;
        if (known.Length >= NetCall.Most)
            return;
        uint kinds = NetCall.Kinds(args);
        if (kinds == 0 && args.Length > 0)
            return;
        var (x, y, z) = (args.ElementAtOrDefault(0), args.ElementAtOrDefault(1), args.ElementAtOrDefault(2));
        if (!Array.Exists(known, k => k.Takes(kinds, x, y, z)))
            compiled = [.. known, NetCall.Make(kinds, args, chosen, given => Best(given, null, out _)?.Overload.Member)];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value self, Proc block, Value[] args)
    {
        if (args.Length > 0 && args[^1].O is RHash h)
            h.IsKw = false;
        var target = (self.O as NetObject)?.Target;
        if (target != null)
            Walk.BeforeChange((NetObject)self.O);
        // what Ruby has printed so far comes before anything the method prints
        RT.Out.TryFlush();
        // not through Guard: a lambda would show up in the stack traces users read
        Exception thrown;
        try
        {
            if (block != null && (candidates is [FieldInfo] || !Array.Exists(Overloads, o => o.Block >= 0)))
                throw RT.Err(RT.CArgumentError, $"{Title} does not take a block");
            if (candidates is [FieldInfo f])
                return Field(f, target, args);
            if (constructs is { IsValueType: true } && args.Length == 0)
                return RT.ToRuby(
                    Activator.CreateInstance(
                        constructs,
                        BindingFlags.Public | BindingFlags.Instance | BindingFlags.DoNotWrapExceptions,
                        null,
                        null,
                        null
                    )
                );
            if (extension)
                args = [self, .. args];
            var (method, values) = Choose(args, block);
            if (block == null && !extension && args.Length <= NetCall.MaxArgs && (calls >= NetCall.After || ++calls >= NetCall.After))
                Compile(method, args);
            return NetCall.Back(
                method is ConstructorInfo c
                    ? c.Invoke(BindingFlags.DoNotWrapExceptions, null, values, null)
                    : method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, values, null),
                self,
                target
            );
        }
        catch (RubyException e)
        {
            thrown = new RubyError(e.Exc);
        }
        catch (Exception e) when (e is not Unwind && Jump(e) != null)
        {
            thrown = Jump(e);
        }
        catch (Exception e) when (RT.Note(e))
        {
            throw; // never reached
        }
        throw thrown; // outside of the catch: one inside keeps the stack of all that the error has left
    }

    /// <summary>A break, return or throw out of a block that .NET code wrapped like an error, as List.Sort does.</summary>
    static Unwind Jump(Exception e) =>
        e is Unwind u ? u
        : e is AggregateException all ? all.InnerExceptions.Select(Jump).FirstOrDefault(x => x != null)
        : e.InnerException is { } inner ? Jump(inner)
        : null;

    Value Field(FieldInfo f, object target, Value[] args)
    {
        if (!Name.EndsWith('='))
            return args.Length == 0
                ? RT.ToRuby(f.GetValue(target))
                : throw RT.ArgErr(args.Length, 0);
        if (args.Length != 1)
            throw RT.ArgErr(args.Length, 1);
        if (RT.TryToNet(args[0], f.FieldType, out var v) < 0)
            throw NoMatch(args);
        f.SetValue(target, v);
        return args[0];
    }

    /// <summary>An overload that applies, with the converted arguments.</summary>
    sealed record Choice(Overload Overload, bool Expand, object[] Values)
    {
        /// <summary>Whether this one asks for closer types, as in C#: string[] rather than IEnumerable&lt;string&gt;.</summary>
        public bool Beats(Choice other, int args)
        {
            bool closer = false;
            for (int i = 0; i < args; i++)
            {
                Type mine = Overload.For(i, Expand),
                    theirs = other.Overload.For(i, other.Expand);
                if (!Fits(mine, theirs))
                    return false;
                closer |= !Fits(theirs, mine);
            }
            return closer
                || Overload.Params.Length > other.Overload.Params.Length
                || Overload.Params.Length == other.Overload.Params.Length && !Overload.Generic && other.Overload.Generic;
        }

        // an array is what C# would make of a list of values, so it goes before List<T>; a RubyString keeps the String itself
        static bool Fits(Type t, Type into) =>
            into.IsAssignableFrom(t)
            || IntForLong(t, into)
            || t == typeof(RubyString) && into == typeof(string)
            || t.IsArray
                && into.IsGenericType
                && into.GetGenericTypeDefinition() == typeof(List<>);
    }

    /// <summary>For C#, an Integer such as 1 is an int first.</summary>
    static bool IntForLong(Type t, Type into) =>
        t == typeof(int) ? into == typeof(long)
        : t.IsArray ? into.IsArray && IntForLong(t.GetElementType(), into.GetElementType())
        : t.IsGenericType
            && into.IsGenericType
            && t.GetGenericTypeDefinition() == into.GetGenericTypeDefinition()
            && t.GetGenericArguments().Zip(into.GetGenericArguments()).All(x => x.First == x.Second || IntForLong(x.First, x.Second));

    (MethodBase, object[]) Choose(Value[] args, Proc block) =>
        Best(args, block, out bool ambiguous) is { } one ? (one.Overload.Member, one.Values)
        : ambiguous ? throw RT.Err(RT.CArgumentError, $"ambiguous call to .NET method {Title} with ({Given(args, block)})")
        : throw NoMatch(args, block);

    /// <summary>The overload that applies best, or null if there is none or no single one.</summary>
    Choice Best(Value[] args, Proc block, out bool ambiguous)
    {
        var best = new List<Choice>();
        int bestCost = int.MaxValue;
        foreach (var o in Overloads)
        {
            if (WithBlock(o, args, block) is not { } all || Match(o, all, out var choice) is var cost && (cost < 0 || cost > bestCost))
                continue;
            if (cost < bestCost)
                best.Clear();
            best.Add(choice);
            bestCost = cost;
        }
        int count = block == null ? args.Length : args.Length + 1;
        // where the types do not decide, one that is not generic goes first
        var one = Winner(best, count) ?? Winner(best.FindAll(c => !c.Overload.Generic), count);
        ambiguous = one == null && best.Count > 0;
        return one;
    }

    static Choice Winner(List<Choice> all, int args) =>
        all.Find(c => all.TrueForAll(x => x == c || c.Beats(x, args)));

    /// <summary>In place of an optional argument before the block.</summary>
    internal static readonly Value LeftOut = new(new UnwObj());

    /// <summary>The arguments with the block where the overload takes it, or null if it does not.</summary>
    static Value[] WithBlock(Overload o, Value[] args, Proc block)
    {
        if (block == null)
            return args;
        if (o.Block < 0 || o.Block > args.Length && !o.Params[args.Length].IsOptional)
            return null;
        int given = Math.Min(o.Block, args.Length);
        return [.. args[..given], .. Enumerable.Repeat(LeftOut, o.Block - given), block, .. args[given..]];
    }

    static int Match(Overload o, Value[] args, out Choice choice)
    {
        choice = null;
        foreach (bool expand in o.Variadic ? new[] { false, true } : [false])
        {
            var closed = o.Open ? o.Close(args, expand) : o;
            if (closed == null)
                continue;
            int cost = Match(closed, args, expand, out var values);
            if (cost < 0)
                continue;
            // an overload for int comes as close as the long that an Integer was taken for, and then goes first
            if (o.Open)
                for (int i = 0; i < args.Length; i++)
                    if (
                        args[i].O is not (NetObject or Proc or MethodObj)
                        && o.For(i, expand).ContainsGenericParameters
                        && TypeInference.HasLong(closed.For(i, expand))
                    )
                        cost++;
            choice = new(closed, expand, values);
            return cost;
        }
        return -1;
    }

    /// <summary>Converts the arguments for one overload. Returns the total cost, negative when it does not apply.</summary>
    static int Match(Overload o, Value[] args, bool expand, out object[] values)
    {
        var p = o.Params;
        values = new object[p.Length];
        int plain = expand ? p.Length - 1 : p.Length;
        if (args.Length > plain && !expand)
            return -1;
        // leaving out optional parameters or packing a params array loses against an exact match
        int total = expand ? 1 : 0;
        for (int i = 0; i < plain; i++)
        {
            if (i >= args.Length || args[i].O == LeftOut.O)
            {
                if (!p[i].IsOptional)
                    return -1;
                values[i] = p[i].HasDefaultValue ? p[i].DefaultValue : Type.Missing;
                total++;
                continue;
            }
            int cost = RT.TryToNet(args[i], p[i].ParameterType, out values[i]);
            if (cost < 0)
                return -1;
            total += cost;
        }
        if (!expand)
            return total;
        var item = p[^1].ParameterType.GetElementType();
        if (item == null)
            return -1; // params Span and the like
        var rest = Array.CreateInstance(item, Math.Max(0, args.Length - plain));
        for (int i = 0; i < rest.Length; i++)
        {
            int cost = RT.TryToNet(args[plain + i], item, out var v);
            if (cost < 0)
                return -1;
            rest.SetValue(v, i);
            total += cost;
        }
        values[^1] = rest;
        return total;
    }

    string Title =>
        constructs != null
            ? constructs + ".new"
            : $"{candidates[0].DeclaringType}.{candidates[0].Name}";

    static string Given(Value[] args, Proc block) =>
        string.Join(
            ", ",
            args.Select(a => a.IsNil ? "nil" : RT.ClassOf(a).Real().Label).Concat(block == null ? [] : ["&block"])
        );

    RubyError NoMatch(Value[] args, Proc block = null) =>
        RT.Err(
            RT.CArgumentError,
            candidates is not [FieldInfo] && Overloads.Length == 0
                ? $"{Title} cannot be called yet: it has ref, out, pointer or Span parameters"
                : $"no overload of {Title} accepts ({Given(args, block)})"
                    + (Array.Exists(Overloads, o => o.Open) ? ", or its type arguments cannot be inferred from them" : "")
        );

    /// <summary>
    /// Runs .NET code for Ruby. What it throws passes the Ruby frames as it is, so its stack trace shows them, and becomes a Ruby
    /// object when Ruby rescues it. A Ruby error that crossed .NET code carries on as the original.
    /// </summary>
    internal static Value Guard(Func<Value> body)
    {
        Exception thrown;
        try
        {
            return body();
        }
        catch (RubyException e)
        {
            thrown = new RubyError(e.Exc);
        }
        catch (Exception e) when (e is not Unwind && Jump(e) != null)
        {
            thrown = Jump(e);
        }
        catch (Exception e) when (RT.Note(e))
        {
            throw; // never reached
        }
        throw thrown; // outside of the catch: one inside keeps the stack of all that the error has left
    }
}

public static partial class RT
{
    // Exceptions thrown by .NET code that Ruby called, as opposed to failures of the runtime itself.
    static readonly ConditionalWeakTable<Exception, NetObject> netErrors = new();

    /// <summary>The Ruby object for an exception that Ruby raised or that came from .NET code it called, otherwise null.</summary>
    public static RObject ErrorOf(Exception e) =>
        e is RubyError r ? r.Exc
        : netErrors.TryGetValue(e, out var o) ? o
        : null;

    /// <summary>An exception filter: registers the exception and never catches it.</summary>
    internal static bool Note(Exception e)
    {
        if (e is not (RubyError or Unwind))
            Note(e, netErrors.GetValue(e, static x => new NetObject(NetClass.For(x.GetType()), x)));
        return false;
    }

    static void Note(Exception e, NetObject o)
    {
        // an exception object may be thrown again, and then its place is the new one
        var known = IvAt(o, TraceVar);
        if (o.Frozen || !known.IsNil && known.O is not Trace { Over: true })
            return;
        var t = new Trace { Captured = Backtrace.Wanted ? CallStack.Now() : null };
        t.Add(e);
        IvPut(o, TraceVar, t);
    }

    /// <summary>Called when an exception is caught, and with false when it travels on after all.</summary>
    internal static void EndThrow(Exception e, bool over = true)
    {
        if (netErrors.TryGetValue(e, out var o) && IvAt(o, TraceVar).O is Trace t)
            t.Over = over;
    }

    /// <summary>What to throw to raise a Ruby exception object. For a .NET exception, that is the exception itself.</summary>
    [StackTraceHidden]
    static Exception Raise(RObject o)
    {
        if (o is not NetObject { Target: Exception e } n)
            return new RubyError(o);
        netErrors.AddOrUpdate(e, n);
        EndThrow(e, false);
        Note(e, n);
        if (e.StackTrace != null)
            ExceptionDispatchInfo.Throw(e); // keeps where it came from
        return e;
    }
}
