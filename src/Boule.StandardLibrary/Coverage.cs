using Boule.Runtime;
using static Boule.Runtime.CoveredFile;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>What lib/coverage.rb needs in C#. The counting itself is in CoveredFile, because compiled code calls it.</summary>
static class Coverage
{
    static readonly string[] kinds = ["lines", "oneshot_lines", "branches", "methods", "eval"];

    static bool Has(RHash options, string name) => options.Try(RSymbol.Get(name), out var value) && Truthy(value);

    static Modes ModeOf(Value[] a)
    {
        if (IsSetUp)
            throw Err(CRuntimeError, "coverage measurement is already setup");
        if (a.Length == 0)
            return 0;
        if (a[0].O is RSymbol { Name: "all" })
            return Modes.Lines | Modes.Branches | Modes.Methods | Modes.Eval;
        var options = ToHash(a[0]);
        Modes If(string name, Modes mode) => Has(options, name) ? mode : 0;
        var chosen = If("lines", Modes.Lines) | If("branches", Modes.Branches) | If("methods", Modes.Methods) | If("eval", Modes.Eval);
        var once = If("oneshot_lines", Modes.Lines | Modes.Once);
        return (chosen & once) == 0 ? chosen | once : throw Err(CRuntimeError, "cannot enable lines and oneshot_lines simultaneously");
    }

    public static void Define()
    {
        var module = (RClass)CObject.K["Coverage"].O;
        var own = Sing(module);
        DA(own, "setup", 0, 1, (s, b, a) =>
        {
            SetUp(ModeOf(a));
            return Nil;
        });
        DA(own, "start", 0, 1, (s, b, a) =>
        {
            SetUp(ModeOf(a));
            Resume();
            return Nil;
        });
        D0(own, "resume", s =>
        {
            Resume();
            return Nil;
        });
        D0(own, "suspend", s =>
        {
            Suspend();
            return Nil;
        });
        D0(own, "peek_result", s => Result(stop: false, clear: false));
        DA(own, "result", 0, 1, (s, b, a) =>
        {
            bool stop = true,
                clear = true;
            if (IsSetUp && a.Length > 0)
            {
                var options = ToHash(a[0]);
                (stop, clear) = (Has(options, "stop"), Has(options, "clear"));
                if (stop && !clear)
                    Warn("stop implies clear");
            }
            return Result(stop, clear || stop);
        });
        D0(own, "state", s => RSymbol.Get(State));
        D0(own, "running?", s => Bool(State == "running"));
        foreach (var name in new[] { "setup", "start", "resume", "suspend", "peek_result", "result", "state", "running?" })
        {
            var method = own.M[name].Clone();
            Def(module, name, method);
            method.V = Vis.Private;
        }
        D1(own, "supported?", (s, a) =>
            a.O is RSymbol kind ? Bool(kinds.Contains(kind.Name))
            : throw Err(CTypeError, $"wrong argument type {Named(a)} (expected Symbol)"));
        // the numbers of the lines that have a statement
        D1(own, "__statements", (s, a) => new RArray([.. Host.StatementsOf(ToS(a)).Select(line => (Value)(long)line)]));
    }
}
