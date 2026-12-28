namespace Boule.Runtime;

/// <summary>Kernel#trace_var</summary>
public static partial class RT
{
    /// <summary>What to do when a program assigns a global variable.</summary>
    /// <param name="command">A String of code, or what has the method call.</param>
    sealed class VariableTrace(Value command)
    {
        public readonly Value Command = command;
        public volatile bool Removed;

        public void Run(Value assigned)
        {
            if (Command.O is RString code)
                Send(CObject.K["TOPLEVEL_BINDING"], "eval", code);
            else
                Send(Command, "call", assigned);
        }
    }

    static readonly Lock tracing = new();

    [ThreadStatic]
    static HashSet<GlobalVariable> tracedNow; // an assignment in a trace does not start the traces of the same variable

    static void RunTraces(GlobalVariable variable, Value assigned)
    {
        if (!(tracedNow ??= []).Add(variable))
            return;
        try
        {
            foreach (var trace in variable.Traces ?? [])
                if (!trace.Removed)
                    trace.Run(assigned);
        }
        finally
        {
            tracedNow.Remove(variable);
        }
    }

    static void DefineVariableTraces()
    {
        DA(CKernel, "trace_var", 1, 2, (s, b, a) =>
        {
            var command =
                a.Length > 1 ? a[1]
                : b != null ? new(b)
                : throw Err(CArgumentError, "tried to create Proc object without a block");
            if (command.IsNil)
                return Untrace(a);
            var variable = Global(Str(a[0]));
            lock (tracing)
                variable.Traces = [new(command), .. variable.Traces ?? []]; // the newest runs first
            return Nil;
        });
        DA(CKernel, "untrace_var", 1, 2, (s, b, a) => Untrace(a));

        static Value Untrace(Value[] a)
        {
            var name = Str(a[0]);
            if (!G.TryGetValue(name, out var variable))
                throw NameErr($"undefined global variable {name}", CKernel, RSymbol.Get(name));
            lock (tracing)
            {
                var all = variable.Traces ?? [];
                bool every = a.Length < 2 || a[1].IsNil;
                var gone = every ? all : all.Where(t => Same(t.Command, a[1])).Take(1).ToArray();
                foreach (var trace in gone)
                    trace.Removed = true;
                variable.Traces = all.Except(gone).ToArray() is { Length: > 0 } left ? left : null;
                return gone.Length > 0 || every ? new RArray([.. gone.Select(t => t.Command)]) : Nil;
            }
        }
    }
}
