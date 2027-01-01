using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>For ObjectSpace.trace_object_allocations: remembers for each new object where the program made it.</summary>
static class Allocations
{
    /// <param name="Place">The innermost place in Ruby code, with the method there as in a backtrace. A method that Boule comes with has the place of its caller.</param>
    /// <param name="Generation">GC.count at that time.</param>
    internal sealed record Origin(RubyFrame? Place, int Generation)
    {
        /// <summary>The name of the method, and that of its class or module if it has one and the method is none of a singleton class. Both can be null.</summary>
        public (string In, string Name) Method
        {
            get
            {
                if (Place is not { Label: { } label })
                    return default;
                label = label[(label.LastIndexOf(" in ") is >= 0 and var at ? at + 4 : 0)..];
                if (label.StartsWith('<')) // <main>, <class:Foo>
                    return default;
                int hash = char.IsUpper(label[0]) ? label.IndexOf('#') : -1,
                    dot = hash < 0 && char.IsUpper(label[0]) ? label.IndexOf('.') : -1;
                return hash > 0 ? (label[..hash], label[(hash + 1)..]) : (null, label[(dot + 1)..]);
            }
        }
    }

    /// <summary>Whether a program wants to know. The constructors of RBasic look at it, so this class must not have anything that .NET has to initialize first.</summary>
    internal static bool Wanted;

    [ThreadStatic]
    static bool inside;

    /// <summary>A new object, of which nothing else is known yet.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Made(RBasic o)
    {
        if (inside || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return;
        inside = true;
        try
        {
            var frames = Backtrace.Innermost();
            // the method that the program calls: what that calls in Boule is often another one than in CRuby
            int at = Math.Max(0, frames.FindIndex(f => !f.BuiltIn) - 1);
            Known.Origins.AddOrUpdate(o, new(frames.Count > at ? frames[at] : null, GC.CollectionCount(0)));
        }
        finally
        {
            inside = false;
        }
    }

    /// <summary>While a literal is made that CRuby has since it read the file, so that it is not one of the objects that the program makes.</summary>
    internal static Unseen ForLiteral() => new(Wanted && !inside && (inside = true));

    internal readonly ref struct Unseen(bool first)
    {
        public void Dispose()
        {
            if (first)
                inside = false;
        }
    }

    internal static class Known
    {
        internal static readonly ConditionalWeakTable<RBasic, Origin> Origins = [];
    }

    internal static Origin Of(Value v) => v.O != null && Known.Origins.TryGetValue(v.O, out var origin) ? origin : null;
}
