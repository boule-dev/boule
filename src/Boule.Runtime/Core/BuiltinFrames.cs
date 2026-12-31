using System.Reflection;

namespace Boule.Runtime;

/// <summary>
/// Finds the Ruby method that a C# function in a stack trace is, for the methods made with D0, DN and the like. Little happens until a program asks for
/// a backtrace. eng/KeepFrames/KeepFrames.targets takes care that such a function is in the stack trace.
/// </summary>
static class BuiltinFrames
{
    // By the C# method that defines them, which is in the names of its lambdas: asking a delegate for its method takes time, and there are thousands.
    static readonly Dictionary<string, Waiting> waiting = [];

    sealed class Waiting : List<(Code Method, Delegate Function)>
    {
        internal int Most = 1000; // Boule itself has fewer in each
    }

    /// <summary>
    /// Struct.new makes the same methods for each class. Of only asks whether all with one function are the same method, so two that differ are enough.
    /// All of them would keep every class that a program ever makes.
    /// </summary>
    static void Shorten(Waiting all)
    {
        var kept = all.GroupBy(x => x.Function.Method)
            .SelectMany(same => same.Take(1).Concat(same.Where(x => !IsSame(x, same.First())).Take(1)))
            .ToList();
        all.Clear();
        all.AddRange(kept);
        all.Most = Math.Max(1000, 2 * all.Count);
    }

    static bool IsSame((Code Method, Delegate Function) a, (Code Method, Delegate Function) b) => a.Method.Owner == b.Method.Owner && a.Function == b.Function;
    static readonly Dictionary<MethodBase, FrameInfo> found = [];

    /// <summary>CRuby removes these from the trace, or takes the trace after they have returned.</summary>
    internal static readonly HashSet<string> Hidden =
    [
        "Kernel#raise", "Kernel#fail", "Kernel#caller", "Kernel#caller_locations", "Kernel#__method__", "Kernel#__callee__", "Kernel#__dir__",
        "Kernel#binding", "Class#new", "IO.new", "Module#const_missing", "Thread#backtrace", "Thread#backtrace_locations",
        "BasicObject#method_missing",
    ];

    /// <summary>Methods that CRuby has in another place.</summary>
    static readonly Dictionary<string, string> others = new()
    {
        ["Class.new"] = "Class#initialize",
        ["Module.new"] = "Module#initialize",
        ["Regexp.new"] = "Regexp#initialize",
    };

    /// <param name="by">The C# method.</param>
    /// <param name="inFiber">What it does in a Fiber, if this is about that.</param>
    internal static void Add(Code method, string by, Delegate inFiber = null)
    {
        lock (waiting)
        {
            if (!waiting.TryGetValue(by, out var all))
                waiting[by] = all = new();
            if (all.Count >= all.Most)
                Shorten(all);
            all.Add((method, inFiber ?? method.Frame));
        }
    }

    /// <summary>For a test: the methods made with a function that Of could not find.</summary>
    internal static IEnumerable<string> Lost()
    {
        lock (waiting)
            return
            [
                .. from entry in waiting
                from known in entry.Value
                let function = known.Function.Method
                where !function.ReturnType.IsAssignableTo(typeof(Task)) && (!function.Name.TrimStart('<').StartsWith(entry.Key + ">") || !function.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining))
                select $"{Backtrace.LabelOf(known.Method)}: {function.Name}",
            ];
    }

    internal static FrameInfo Of(MethodBase m)
    {
        if (m.Name is not ['<', .. var rest])
            return null;
        lock (waiting)
        {
            var by = rest.TrimStart('<');
            if (waiting.Remove(by[..by.IndexOf('>')], out var all))
                foreach (var same in all.GroupBy(x => x.Function.Method))
                {
                    var (first, function) = same.First();
                    var label = Backtrace.LabelOf(first);
                    // Several names of one function are shown as the first. But a lambda in a loop, with a variable of that, is a different
                    // method each time, and the stack does not tell which.
                    bool one = same.All(x => IsSame(x, (first, function)));
                    bool shown = one && (!first.Internal || label == Backtrace.SortKeys) && !Hidden.Contains(label) && !label.StartsWith("Primitive.");
                    found[same.Key] = shown ? new(FrameInfo.Prelude, others.GetValueOrDefault(label, label), null) : null;
                }
            return found.GetValueOrDefault(m);
        }
    }
}
