using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Warnings about methods that are defined again, and about blocks that a method ignores.</summary>
public static partial class RT
{
    /// <summary>The Origin of each method that got a second name. Defining one of these again is no mistake.</summary>
    static readonly ConditionalWeakTable<object, object> aliased = new();

    static void WarnOfRedefinition(RClass c, string name, Code method)
    {
        if (name == "initialize" && c != CObject && !Truthy(Verbose))
            return; // most classes have one, and a backtrace takes long
        if (Backtrace.Current(0) is not [var here, ..] || here.File.StartsWith(Library + "/", StringComparison.Ordinal))
            return;
        if (Truthy(Verbose) && c.M.TryGetValue(name, out var old) && old is not Undef && old.Alias == null && old.Origin != method.Origin && !old.Follows
            && !aliased.TryGetValue(old.Origin, out _))
        {
            SendWarning($"{here.File}:{here.Line}: warning: method redefined; discarding old {name}\n");
            if (old is not (AttrR or AttrW) && SignatureOf(old) is { } before)
                SendWarning($"{before.File}:{before.Line}: warning: previous definition of {name} was here\n");
        }
        if (name is "object_id" or "__id__" or "__send__" && c.Find(name) != null && SignatureOf(method) != null)
            Warn($"redefining '{name}' may cause serious problems");
        else if (name == "initialize" && c == CObject)
            Warn("redefining Object#initialize may cause infinite loop");
    }

    static bool strictBlocks, // Warning[:strict_unused_block]
        watchesBlocks;

    static void WatchBlocks() => watchesBlocks = strictBlocks || Truthy(Verbose);

    /// <summary>For a call with a block: warns if the method never uses one.</summary>
    /// <param name="shape">What calls that look alike have in common, or -1.</param>
    [CompiledCode(16), MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Code Given(Code method, Proc block, int shape)
    {
        if (watchesBlocks && block != null)
        {
            // the method may be about to use the $~ of the caller, and a program can have its own Warning.warn
            var (cell, match, line) = (CallersCell, LastMatch, LastLine);
            Watch(method, block, shape);
            (CallersCell, LastMatch, LastLine) = (cell, match, line);
        }
        return method;
    }

    static readonly HashSet<(object Method, object Call)> toldOf = [];

    static void Watch(Code method, Proc block, int shape)
    {
        if (method is TracedCode traced)
            method = traced.Real;
        if (method is ProcMethod || SignatureOf(method) is not { IgnoresBlock: true } at)
            return;
        // CRuby warns once for all calls that share an entry of its method cache, and otherwise once for each place
        object call = shape >= 0 && Signature.Decode(at.Parameters).All(x => x.Kind is not ("rest" or "keyrest" or "nokey"))
            ? shape
            : Backtrace.Current(0) is [var here, ..] ? (here.File, here.Line) : "";
        lock (toldOf)
            if (!toldOf.Add((method.Origin, call)))
                return;
        // A method of the same name elsewhere may use it, and the caller does not know which one it gets
        if (!strictBlocks && (at.NamesakeUsesBlock || ClassesOfKind(CModule).ToArray().Any(c => Uses((RClass)c.O) || ((RClass)c.O).Class is { IsSing: true } own && Uses(own))))
            return;
        Warn($"the block passed to '{Backtrace.LabelOf(method)}' defined at {at.File}:{at.Line} may be ignored");

        bool Uses(RClass c)
        {
            Code other;
            lock (c.M)
                if (!c.M.TryGetValue(method.Name, out other))
                    return false;
            return other is not (ProcMethod or AttrR or AttrW) && SignatureOf(other) is { IgnoresBlock: false };
        }
    }
}
