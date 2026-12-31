using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Global variables, and $! in particular.</summary>
public static partial class RT
{
    /// <summary>
    /// A variable that several threads can use. A Value is two words, which another thread could read between the writes of
    /// the first and the second. This holds one reference, and numbers are in a box that never changes.
    /// </summary>
    sealed class SharedValue
    {
        sealed class Number(Value value) : RBasic
        {
            public readonly Value Value = value;
        }

        volatile RBasic content = NilO;

        public SharedValue() { }

        public SharedValue(Value value) => Value = value;

        public Value Value
        {
            get
            {
                var now = content; // read once: another thread may change it
                return now is Number number ? number.Value : new Value(now);
            }
            set => content = value.IsInt || value.IsFlo ? new Number(value) : value.O;
        }
    }

    /// <summary>A global variable. After `alias $new $old`, both names lead to the same one.</summary>
    class GlobalVariable
    {
        readonly SharedValue value = new();

        /// <summary>From trace_var, the newest first. Null without any.</summary>
        public volatile VariableTrace[] Traces;

        public virtual bool Defined { get; private set; }

        public virtual Value Read() => value.Value;

        /// <param name="name">The name that the program used, for messages.</param>
        public virtual void Write(string name, Value v)
        {
            value.Value = v;
            Defined = true;
        }
    }

    /// <summary>One that the runtime computes or checks. Without a setter it is read-only.</summary>
    sealed class SpecialVariable(Func<Value> get, Action<string, Value> set, Func<bool> defined) : GlobalVariable
    {
        public override bool Defined => defined == null || defined();

        public override Value Read() => get();

        public override void Write(string name, Value v)
        {
            if (set == null)
                throw Err(CNameError, $"{name} is a read-only variable");
            set(name, v);
        }
    }

    static readonly ConcurrentDictionary<string, GlobalVariable> G = new();

    static GlobalVariable Global(string name) =>
        G.TryGetValue(name, out var known) ? known : G.GetOrAdd(name, static _ => new GlobalVariable());

    static Value NoGlobal(string name)
    {
        if (Verbose.O == TrueO)
            Warn($"global variable '{name}' not initialized");
        return Nil;
    }

    /// <summary>The value of a variable for $name ||= value, where one without a value is expected.</summary>
    [CompiledCode(3)]
    public static Value GvPeek(string name) => G.TryGetValue(name, out var variable) ? variable.Read() : Nil;

    /// <summary>alias $name $old</summary>
    [CompiledCode(3)]
    public static void GvAlias(string name, string old) => G[name] = Global(old);

    static void Define(string[] names, Func<Value> get, Action<string, Value> set = null, Func<bool> defined = null)
    {
        var variable = new SpecialVariable(get, set, defined);
        foreach (var name in names)
            G[name] = variable;
    }

    /// <summary>For a C extension that has the value itself.</summary>
    internal static void DefineGlobal(string name, Func<Value> get, Action<Value> set) => Define([name], get, (_, v) => set(v));

    /// <summary>Defines a variable that anything can be assigned to.</summary>
    static void Define(string[] names, Value value)
    {
        var variable = new GlobalVariable();
        variable.Write(null, value);
        foreach (var name in names)
            G[name] = variable;
    }

    /// <summary>$VERBOSE</summary>
    internal static Value Verbose
    {
        get => verbose.Value;
        set
        {
            verbose.Value = value;
            WatchBlocks();
        }
    }

    static readonly SharedValue verbose = new();

    public static void SetArguments(string[] all)
    {
        var encoding = (REnc)Send(CEncoding, "default_external").O;
        CObject.K["ARGV"] = new RArray(all.Select(a => (Value)Frozen(RawText.ToRuby(a, encoding))).ToArray());
    }

    /// <summary>.NET replaces what is not UTF-8, such as in the names of old files. The system still has the bytes.</summary>
    public static string[] ArgumentsAsGiven(string[] all)
    {
        const char replaced = '\uFFFD';
        if (!all.Any(a => a.Contains(replaced)))
            return all;
        // those of the program are the last ones
        var last = ProcessTitle.Arguments().TakeLast(all.Length).ToArray();
        // they are others if this program was not started with them
        return last.Length == all.Length && all.Zip(last).All(x => x.First == x.Second || x.First.Contains(replaced)) ? last : all;
    }

    /// <summary>The bytes of such an argument.</summary>
    public static byte[] BytesOf(string argument) => RawText.Bytes(argument);

    /// <summary>What programs see of the options -a, -l and -p.</summary>
    public static void SetSwitches(bool split, bool lines, bool print)
    {
        Define(["$-a"], () => split);
        Define(["$-l"], () => lines);
        Define(["$-p"], () => print);
    }

    /// <summary>What $/ is until the program changes it.</summary>
    internal static RString Newline => field ??= new("\n") { Frozen = true };

    static void BootGlobals()
    {
        Verbose = false;
        Value newline = Newline;
        SharedValue recordSeparator = new(newline),
            fieldSeparator = new(),
            outputSeparator = new(),
            outputField = new(),
            program = new(Nil),
            debug = new(false),
            line = new(0L);
        Define(["$/", "$-0"], () => recordSeparator.Value, (name, v) =>
        {
            StringOnly(name, v);
            if (v.O is RString && ToStr(v) is var s && (s != v.O || !s.Frozen || s.ToString() == "\n"))
                v = s.ToString() == "\n" ? newline : Frozen(s.Copy());
            recordSeparator.Value = v;
        });
        Define(["$\\"], () => outputSeparator.Value, (name, v) => outputSeparator.Value = StringOnly(name, v));
        Define(["$,"], () => outputField.Value, (name, v) => outputField.Value = StringOnly(name, v));
        Define(["$;", "$-F"], () => fieldSeparator.Value, (name, v) =>
            fieldSeparator.Value =
                v.IsNil || v.O is RString or RRegexp
                    ? v
                    : throw Err(CTypeError, $"value of {name} must be String or Regexp")
        );
        Define(["$."], () => lastLineNumber, (_, v) => lastLineNumber = ToLong(v));
        Define(["$DEBUG", "$-d"], () => debug.Value, (_, v) => debug.Value = v);
        Define(["$VERBOSE", "$-v", "$-w"], () => Verbose, (_, v) => Verbose = v.IsNil ? v : Truthy(v));
        Define(["$-W"], () => (long)WarningLevel);
        Define(["$0", "$PROGRAM_NAME"], () => program.Value.IsNil ? V(Backtrace.MainFile ?? "main") : program.Value, (_, v) =>
        {
            var s = SetTitle(v);
            program.Value = s.Frozen ? s : Frozen(s.Copy());
        });
        Define(["$-i"], () => Send(argumentFiles, "inplace_mode"), (_, v) => Send(argumentFiles, "inplace_mode=", v));
        Define(["$$"], () => (long)Environment.ProcessId);
        SetSwitches(false, false, false);
        Define(["$*"], () => CObject.K.TryGetValue("ARGV", out var arguments) ? arguments : Nil);
        Define(["$<"], () => CObject.K.TryGetValue("ARGF", out var files) ? files : Nil);
        Define(["$FILENAME"], () => Send(argumentFiles, "filename"));
        Define(["$_"], () => LastLine, (_, v) => LastLine = v);
        Define(["$?"], () => lastStatus ?? Nil);
        Define(["$~"], () => LastMatch, (_, v) =>
            LastMatch =
                v.IsNil || v.O is RMatch
                    ? v
                    : throw Err(CTypeError, $"wrong argument type {Kind(v)} (expected MatchData)")
        );
        foreach (var name in new[] { "$&", "$`", "$'", "$+" })
            Define([name], () => BackRef(name), null, () => !BackRef(name).IsNil);
        Define(["$!"], () => CurError ?? Nil);
        Define(
            ["$@"],
            () => CurError is { } error && BacktraceOf(error) is { } trace ? trace : Nil,
            (_, v) => Send(CurError ?? throw Err(CArgumentError, "$! not set"), "set_backtrace", v)
        );
        DA(CKernel, "global_variables", 0, 0, (s, b, a) =>
            new RArray([.. G.Keys.Concat(Enumerable.Range(1, (lastM as RMatch)?.R.X.NG ?? 0).Where(i => ((RMatch)lastM).G[2 * i] >= 0).Select(i => $"${i}")).Select(x => (Value)RSymbol.Get(x))])
        );
        ReadMatchOfCaller(CKernel, "global_variables");
        DefineVariableTraces();
    }

    static Value StringOnly(string name, Value v) =>
        v.IsNil || v.O is RString ? v : throw Err(CTypeError, $"value of {name} must be String");

    // ---- $! and the cause of an exception

    internal const string CauseVar = "@__cause";

    /// <summary>The error that ended the program. It is $! in at_exit blocks, but does not cause their errors.</summary>
    static RObject endedWith;

    [CompiledCode(3)]
    public static Value SaveError() => CurError ?? Nil;

    /// <summary>Gives $! the value from SaveError, after a rescue or an ensure.</summary>
    [CompiledCode(3)]
    public static void RestoreError(Value outer) => CurError = outer.O as RObject;

    /// <summary>
    ///     Sets $! for an ensure that runs because of an error, or because of a break or throw on its way. One of these that left a rescue
    ///     has ended it.
    /// </summary>
    /// <param name="outer">From SaveError, at the begin that the ensure belongs to.</param>
    [CompiledCode(19)]
    public static void SetErrorOrRestore(Exception e, Value outer)
    {
        NoteFreeStack();
        if (e is Unwind)
            RestoreError(outer);
        else
            CurError = ErrorFrom(e);
    }

    /// <summary>Makes $! the cause of an exception that is being raised, if it has none.</summary>
    internal static void SetCause(RObject e)
    {
        if (CurError is not { } cause || cause == e || cause == endedWith || e.Frozen || !IvAt(e, CauseVar).IsNil)
            return;
        if (!IsCauseOf(e, cause))
            IvPut(e, CauseVar, cause);
    }

    internal static RObject CauseOf(RObject e) => IvAt(e, CauseVar).O as RObject;

    /// <summary>Whether x is e, its cause, the cause of that and so on.</summary>
    static bool IsCauseOf(RObject x, RObject e)
    {
        for (; e != null; e = CauseOf(e))
            if (e == x)
                return true;
        return false;
    }

    // not one of the usual delegates, because it has to know keywords from a Hash
    sealed class RaiseMethod : MN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw0(Value s, Proc b) => RaiseFor(s, []);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value x) => RaiseFor(s, [x]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value x, Value y) => RaiseFor(s, [x, y]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => RaiseFor(s, a);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Value RaiseFor(Value s, Value[] a) =>
            s.O switch
            {
                ThreadObj thread => RaiseIn(thread, a),
                _ => ToRaise(a) switch
                {
                    RubyError error => Fail(error),
                    var net => throw net,
                },
            };
    }

    /// <summary>What Kernel#raise throws for its arguments.</summary>
    internal static Exception ToRaise(Value[] a)
    {
        if (a.Length == 0)
            return CurError is { } current ? Raise(current) : Err(CRuntimeError, "");
        var e = ErrorToRaise(a, out bool noCause);
        return noCause ? new RubyError(e, false) : Raise(e);
    }

    /// <summary>The exception that arguments like those of Kernel#raise ask for.</summary>
    /// <param name="noCause">What it has as its cause stays, but $! does not become one.</param>
    static RObject ErrorToRaise(Value[] a, out bool noCause)
    {
        noCause = false;
        Value? cause = null;
        if (a is [.., { O: RHash { IsKw: true } options }] && options.Try(RSymbol.Get("cause"), out var given))
        {
            cause = given;
            var others = new RHash { IsKw = true };
            foreach (var (k, v) in options.Items())
                if (k.O != RSymbol.Get("cause"))
                    others.Set(k, v);
            a = others.Count > 0 ? [.. a[..^1], others] : a[..^1];
            if (a.Length == 0)
                throw Err(CArgumentError, "only cause is given with no arguments");
        }
        if (a.Length > 3)
            throw ArgErr(a.Length, "0..3");
        RObject e;
        if (a is [{ O: RString }])
            e = (RObject)Send(CRuntimeError, "new", a[0]).O;
        else if (a[0].O is RString || !Responds(a[0], "exception"))
            throw Err(CTypeError, "exception class/object expected");
        else
            e = Send(a[0], "exception", a.Length > 1 ? [a[1]] : []).O as RObject;
        if (e == null || !ClassOf(e).Is(CException))
            throw Err(CTypeError, "exception object expected");
        if (a.Length > 2 && !a[2].IsNil)
            Send(e, "set_backtrace", a[2]);
        if (cause is { } c)
        {
            if (!c.IsNil && (c.O is not RObject o || !ClassOf(o).Is(CException)))
                throw Err(CTypeError, "exception object expected");
            noCause = c.IsNil;
            if (c.O is RObject && c.O != e && !e.Frozen)
            {
                if (c.O is RObject chain && IsCauseOf(e, chain))
                    throw Err(CArgumentError, "circular causes");
                IvPut(e, CauseVar, c);
            }
        }
        return e;
    }
}
