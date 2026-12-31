using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// Stands in a class's constants for one that a file defines when it is first used. While that file runs, only the thread that
/// runs it sees what it has defined so far; the others wait.
/// </summary>
sealed class Autoload(string path) : RBasic
{
    public readonly string Path = path;

    /// <summary>Instead of a file, for a class of Boule that few programs use.</summary>
    public Action Define { get; init; }
    public Value? Defined; // by the file, which is still running
    public string Place; // where the file did that
}

/// <summary>autoload. All that looks for a constant in one class goes through TryOwnConst, HasOwnConst or PeekOwnConst.</summary>
public static partial class RT
{
    /// <summary>
    /// How many constants there are in Autoload.Defined, and how many threads are between BeginConstants and EndConstants. Until there are none, call sites
    /// do not remember constants.
    /// </summary>
    static int undisclosed;

    /// <summary>
    /// To call before a constant changes. What call sites know counts no longer, and until EndConstants they remember nothing: a slow thread could remember the
    /// old value when another one has already seen the new one, and that one would then see the old value again.
    /// </summary>
    static void BeginConstants()
    {
        Interlocked.Increment(ref undisclosed);
        Interlocked.Increment(ref ConstEpoch);
    }

    static void EndConstants()
    {
        Interlocked.Increment(ref ConstEpoch); // first
        Interlocked.Decrement(ref undisclosed);
    }

    /// <summary>What an autoload of this thread is requiring.</summary>
    [ThreadStatic]
    static string autoloading;

    enum AutoloadState
    {
        Waiting,
        Running, // by this Fiber
        Over, // the file has run without defining the constant
    }

    /// <param name="by">Who is running the file, which may be another thread or Fiber.</param>
    static AutoloadState StateOf(Autoload a, out Loading by)
    {
        by = null;
        return a.Define != null ? AutoloadState.Waiting
            : IsProvided(a.Path, LoadDirectories(a.Path), out by) ? AutoloadState.Over
            : by is { IsMine: true } ? AutoloadState.Running
            : AutoloadState.Waiting;
    }

    /// <summary>A constant of just this class. Loads the file that defines it if need be.</summary>
    internal static bool TryOwnConst(RClass c, string n, out Value v)
    {
        Autoload tried = null;
        while (c.K.TryGetValue(n, out v))
        {
            if (v.O is not Autoload a)
                return true;
            if (a.Define is { } define)
            {
                define();
                continue;
            }
            switch (StateOf(a, out _))
            {
                case AutoloadState.Running:
                    v = a.Defined ?? Nil;
                    return a.Defined != null;
                case AutoloadState.Waiting when IsAwaitedHelper(a.Path):
                    LoadMessageHelpers();
                    break;
                case AutoloadState.Waiting:
                    tried = a;
                    var outer = autoloading;
                    autoloading = a.Path;
                    try
                    {
                        Send(Main, "require", a.Path);
                    }
                    finally
                    {
                        autoloading = outer;
                    }
                    if (StateOf(a, out var by) == AutoloadState.Waiting && IsStill(c, n, a))
                    {
                        // The file has been loaded under another name, or require has been redefined. If there is a `by`, that
                        // thread waits for this one.
                        if (by == null)
                            GiveUp(c, n, a);
                        v = Nil;
                        return false;
                    }
                    break;
                case AutoloadState.Over when IsStill(c, n, a):
                    if (a == tried)
                        GiveUp(c, n, a);
                    v = Nil;
                    return false;
            }
            // maybe another thread has just finished the file, so look again
        }
        return false;
    }

    static volatile bool autoloads; // whether there has been an autoload of a program

    /// <summary>Whether Const would run the file of an autoload. In a Fiber LoadConst does that before, and the file can suspend it.</summary>
    [CompiledCode]
    public static bool ConstWaits(ConstSite s, Code home) => s.Epoch != ConstEpoch && autoloads && AutoloadOf(s, home) != null;

    [CompiledCode]
    public static async Task<Value> LoadConst(ConstSite s, Code home)
    {
        if (AutoloadOf(s, home) is { } c)
            await LoadConstAsync(c, s.Name);
        return Nil;
    }

    /// <summary>The same for ConstAt. s remembers a class where no autoload is in the way.</summary>
    [CompiledCode]
    public static bool ConstAtWaits(ConstSite s, Value c) =>
        autoloads && !(s.InClass is { } known && known.V.O == c.O && known.Epoch == ConstEpoch) && AskAutoloadAt(s, c);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool AskAutoloadAt(ConstSite s, Value c)
    {
        int epoch = ConstEpoch;
        if (c.O is not RClass k)
            return false;
        bool any = false;
        foreach (var a in k.ForConstants())
            if (a.K.TryGetValue(s.Name, out var v))
            {
                any = v.O is Autoload;
                break;
            }
        if (any)
            return AutoloadAt(c, s.Name) != null;
        if (s.InClass?.Epoch != epoch) // else the place sees several classes, and would make an object each time
            s.InClass = new(null, epoch, c);
        return false;
    }

    [CompiledCode]
    public static async Task<Value> LoadConstAt(Value c, string n)
    {
        if (AutoloadAt(c, n) is { } at)
            await LoadConstAsync(at, n);
        return Nil;
    }

    static RClass AutoloadAt(Value c, string n) =>
        c.O is RClass k && k is not NetNamespace && WaitingIn(k.ForConstants().Where(a => a != CObject || k == CObject), n) is { } at && !IsHidden(at, n) ? at : null;

    /// <summary>The class where Const would find an autoload whose file has not run yet, or null.</summary>
    static RClass AutoloadOf(ConstSite s, Code home)
    {
        if (s.InClass is { } known && known.Cref == home.Cref && known.Epoch == ConstEpoch)
            return null;
        for (var c = home.Cref; c != null; c = c.P)
            if (c.C.K.ContainsKey(s.Name))
                return WaitingIn([c.C], s.Name);
        return WaitingIn(home.Cref?.C is { } k and not NetNamespace ? k.IsMod ? k.ForConstants().Concat(CObject.Ancestors()) : k.ForConstants() : CObject.ForConstants(), s.Name);
    }

    static RClass WaitingIn(IEnumerable<RClass> classes, string n)
    {
        foreach (var c in classes)
            if (c.K.TryGetValue(n, out var v))
                return v.O is Autoload a && StateOf(a, out _) == AutoloadState.Waiting && !IsAwaitedHelper(a.Path) ? c : null;
        return null;
    }

    /// <summary>What TryOwnConst does for an autoload.</summary>
    static async Task LoadConstAsync(RClass c, string n)
    {
        if (!c.K.TryGetValue(n, out var v) || v.O is not Autoload a)
            return;
        Task<Value> run;
        var outer = autoloading;
        autoloading = a.Path;
        try
        {
            run = Resolve(Main, "require", true, false).ACallN(Main, null, [a.Path]);
        }
        finally
        {
            autoloading = outer;
        }
        await run;
        if (IsStill(c, n, a) && StateOf(a, out var by) != AutoloadState.Running && by == null)
            GiveUp(c, n, a);
    }

    /// <summary>Takes away an autoload whose file has not defined the constant.</summary>
    static void GiveUp(RClass c, string n, Autoload a)
    {
        lock (c.K)
            if (IsStill(c, n, a))
                c.K.Remove(n);
    }

    /// <summary>Whether just this class has a constant, without loading anything.</summary>
    static bool HasOwnConst(RClass c, string n)
    {
        while (c.K.TryGetValue(n, out var v))
        {
            if (v.O is not Autoload a)
                return true;
            var state = StateOf(a, out _);
            if (state == AutoloadState.Running)
                return a.Defined != null;
            if (state == AutoloadState.Waiting)
                return true;
            if (IsStill(c, n, a))
                return false;
        }
        return false;
    }

    /// <summary>A constant of just this class, without loading anything. If an autoload waits for its file, v is the Autoload.</summary>
    internal static bool PeekOwnConst(RClass c, string n, out Value v)
    {
        while (c.K.TryGetValue(n, out v))
        {
            if (v.O is not Autoload a)
                return true;
            if (a.Defined is { } defined)
            {
                v = defined;
                return true;
            }
            var state = StateOf(a, out _);
            if (state == AutoloadState.Waiting)
                return true;
            if (state == AutoloadState.Running || IsStill(c, n, a))
                return false;
        }
        return false;
    }

    /// <summary>Whether a constant still waits for its file. If that has run, another thread may have set the constant meanwhile.</summary>
    static bool IsStill(RClass c, string n, Autoload a) => c.K.TryGetValue(n, out var now) && now.O == a;

    /// <summary>Sets a constant, for which there may be an autoload.</summary>
    /// <param name="place">Where that is, "file:line".</param>
    static void SetOwnConst(RClass c, string n, Value v, string place)
    {
        if (c.K.TryGetValue(n, out var old) && old.O is Autoload a && StateOf(a, out var by) == AutoloadState.Running)
        {
            if (a.Defined == null)
            {
                Interlocked.Increment(ref undisclosed);
                by.Defined.Add((c, n, a));
            }
            (a.Place, a.Defined) = (place, v);
            Interlocked.Increment(ref ConstEpoch);
            return;
        }
        BeginConstants();
        c.K[n] = v;
        c.Constants[n] = InfoAt(c, n, place);
        EndConstants();
    }

    /// <summary>The file has run, so all threads may see its constants. If it failed, the next use of a constant runs it again.</summary>
    static void Disclose(Loading file, bool done)
    {
        foreach (var (c, n, a) in file.Defined)
        {
            lock (c.K)
                if (done || !file.ByAutoload)
                {
                    if (IsStill(c, n, a))
                    {
                        c.K[n] = a.Defined.Value;
                        c.Constants[n] = InfoAt(c, n, a.Place);
                    }
                }
                else
                    a.Defined = null;
            Interlocked.Increment(ref ConstEpoch);
            Interlocked.Decrement(ref undisclosed);
        }
    }

    static void BootAutoload()
    {
        DA(CModule, "autoload", 2, 2, (s, b, a) => SetAutoload((RClass)s.O, a));
        DA(CModule, "autoload?", 1, 2, (s, b, a) => AutoloadPath((RClass)s.O, a));
        // at the top level and in methods
        DA(CKernel, "autoload", 2, 2, (s, b, a) => SetAutoload(null, a));
        DA(CKernel, "autoload?", 1, 2, (s, b, a) => AutoloadPath(ClassAround(TakeCall(out _)), a));
    }

    /// <summary>The class or module that some code is in.</summary>
    static RClass ClassAround(Code from) =>
        // the body can be a block, which does not count for looking up constants
        (from?.Body is { IsBody: true, DefTarget: { } made } ? made : from?.Cref?.C ?? CObject).Real();

    /// <param name="c">Null for the one around the call.</param>
    static Value SetAutoload(RClass c, Value[] a)
    {
        var from = TakeCall(out var place);
        c ??= ClassAround(from);
        Changing(c);
        var n = Str(a[0]);
        if (!StartsWithUpper(n))
            throw Err(CNameError, "autoload must be constant name: " + n);
        var path = ToPath(a[1]);
        if (path == "")
            throw Err(CArgumentError, "empty feature name");
        lock (c.K)
        {
            if (c.K.TryGetValue(n, out var old) && old.O is not Autoload)
                return Nil;
            c.K[n] = new Autoload(path);
            autoloads = true;
            c.Constants ??= new();
            c.Constants[n] = InfoAt(c, n, place);
        }
        Interlocked.Increment(ref ConstEpoch);
        TellConstant(c, n);
        return Nil;
    }

    static Value AutoloadPath(RClass c, Value[] a)
    {
        var n = Str(a[0]);
        foreach (var k in a.Length > 1 && !Truthy(a[1]) ? [c] : c.Ancestors())
            if (k.K.TryGetValue(n, out var v))
                return v.O is Autoload { Path: not null } x && StateOf(x, out _) == AutoloadState.Waiting ? new RString(x.Path) : Nil;
        return Nil;
    }
}
