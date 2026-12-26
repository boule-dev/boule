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
    sealed record Overload(MemberInfo Member, ParameterInfo[] Params, bool Variadic);

    Overload[] overloads;

    Overload[] Overloads =>
        overloads ??= candidates
            .OfType<MethodBase>()
            .Where(m => !m.ContainsGenericParameters)
            .Select(m =>
            {
                var p = m.GetParameters();
                return new Overload(
                    m,
                    p,
                    p.Length > 0 && p[^1].IsDefined(typeof(ParamArrayAttribute))
                );
            })
            .Where(o =>
                !o.Params.Any(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer)
                && !(o.Member is MethodInfo { ReturnType: { IsByRefLike: true } or { IsPointer: true } })
            )
            // GetMember also lists what a derived type hides or overrides with another return type
            .GroupBy(o => string.Join(",", o.Params.Select(p => p.ParameterType.AssemblyQualifiedName)))
            .Select(g =>
                g.First(o =>
                    !g.Any(x => x.Member.DeclaringType.IsSubclassOf(o.Member.DeclaringType))
                )
            )
            .ToArray();

    public override Value CallN(Value self, Proc block, Value[] args)
    {
        if (block != null)
            throw RT.Err(RT.CArgumentError, "blocks cannot be passed to .NET methods yet");
        if (args.Length > 0 && args[^1].O is RHash h)
            h.IsKw = false;
        var target = (self.O as NetObject)?.Target;
        if (target != null)
            Walk.BeforeChange((NetObject)self.O);
        // what Ruby has printed so far comes before anything the method prints
        RT.Out.TryFlush();
        // not through Guard: a lambda would show up in the stack traces users read
        try
        {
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
            var (method, values) = Choose(args);
            return RT.ToRuby(
                method is ConstructorInfo c
                    ? c.Invoke(BindingFlags.DoNotWrapExceptions, null, values, null)
                    : method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, values, null)
            );
        }
        catch (RubyException e)
        {
            throw new RubyError(e.Exc);
        }
        catch (Exception e) when (RT.Note(e))
        {
            throw; // never reached
        }
    }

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
        Type For(int arg)
        {
            var p = Overload.Params;
            return Expand && arg >= p.Length - 1
                ? p[^1].ParameterType.GetElementType()
                : p[arg].ParameterType;
        }

        /// <summary>Whether this one asks for closer types, as in C#: string[] rather than IEnumerable&lt;string&gt;.</summary>
        public bool Beats(Choice other, int args)
        {
            bool closer = false;
            for (int i = 0; i < args; i++)
            {
                Type mine = For(i),
                    theirs = other.For(i);
                if (!Fits(mine, theirs))
                    return false;
                closer |= !Fits(theirs, mine);
            }
            return closer || Overload.Params.Length > other.Overload.Params.Length;
        }

        // an array is what C# would make of a list of values, so it goes before List<T>; a RubyString keeps the String itself
        static bool Fits(Type t, Type into) =>
            into.IsAssignableFrom(t)
            || t == typeof(RubyString) && into == typeof(string)
            || t.IsArray
                && into.IsGenericType
                && into.GetGenericTypeDefinition() == typeof(List<>);
    }

    (MethodBase, object[]) Choose(Value[] args)
    {
        var best = new List<Choice>();
        int bestCost = int.MaxValue;
        foreach (var o in Overloads)
        {
            bool expand = false;
            int cost = Match(o, args, false, out var values);
            if (cost < 0 && o.Variadic)
                cost = Match(o, args, expand = true, out values);
            if (cost < 0 || cost > bestCost)
                continue;
            if (cost < bestCost)
                best.Clear();
            best.Add(new(o, expand, values));
            bestCost = cost;
        }
        if (best.Count == 0)
            throw NoMatch(args);
        var choice =
            best.Count == 1
                ? best[0]
                : best.Find(c => best.TrueForAll(x => x == c || c.Beats(x, args.Length)));
        return choice != null
            ? ((MethodBase)choice.Overload.Member, choice.Values)
            : throw RT.Err(
                RT.CArgumentError,
                $"ambiguous call to .NET method {Title} with ({Given(args)})"
            );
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
            if (i >= args.Length)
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

    static string Given(Value[] args) =>
        string.Join(", ", args.Select(a => a.IsNil ? "nil" : RT.ClassOf(a).Real().Name));

    RubyError NoMatch(Value[] args) =>
        RT.Err(
            RT.CArgumentError,
            candidates is not [FieldInfo] && Overloads.Length == 0
                ? $"{Title} cannot be called yet: it is generic or has ref, out or pointer parameters"
                : $"no overload of {Title} accepts ({Given(args)})"
        );

    /// <summary>
    /// Runs .NET code for Ruby. What it throws passes the Ruby frames as it is, so its stack trace shows them, and becomes a Ruby
    /// object when Ruby rescues it. A Ruby error that crossed .NET code carries on as the original.
    /// </summary>
    internal static Value Guard(Func<Value> body)
    {
        try
        {
            return body();
        }
        catch (RubyException e)
        {
            throw new RubyError(e.Exc);
        }
        catch (Exception e) when (RT.Note(e))
        {
            throw; // never reached
        }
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
        var t = new Trace { Captured = Backtrace.Wanted ? new StackTrace(1, false) : null };
        t.Thrown.Add(e);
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
