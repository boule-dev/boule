using System.Collections.Concurrent;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>A Ractor. There is only the one that a program starts in.</summary>
public sealed class RactorObj : RObject
{
    internal static readonly RactorObj Main = new(CRactor);

    internal readonly ConcurrentDictionary<string, Value> Storage = new();
    internal readonly MutexObj StorageLock = new(CMutex);

    internal static RactorObj Current => Main;

    RactorObj(RClass c)
        : base(c) { }
}

public static partial class RT
{
    static readonly Lock makingRactors = new();
    static RClass ractor;

    /// <summary>
    /// It and all that is in it is made when a program first asks for the constant, so that the start of others takes no longer.
    /// </summary>
    internal static RClass CRactor
    {
        get
        {
            if (Volatile.Read(ref ractor) is { } made)
                return made;
            lock (makingRactors)
            {
                if (ractor == null)
                {
                    var c = new RClass("Ractor", CObject);
                    DefineRactor(c);
                    Volatile.Write(ref ractor, c);
                    lock (CObject.K)
                        if (CObject.K.TryGetValue("Ractor", out var now) && now.O is Autoload)
                            CObject.K["Ractor"] = c;
                    Interlocked.Increment(ref ConstEpoch);
                }
                return ractor;
            }
        }
    }

    /// <summary>The value of the only keyword that a method knows, and whether it is there.</summary>
    static (Value Value, bool Given) OnlyKeyword(ref Value[] a, string name)
    {
        if (Keywords(ref a) is not { } all)
            return (Nil, false);
        var (found, given) = (Nil, false);
        foreach (var (k, v) in all.Items())
            (found, given) = k.O == RSymbol.Get(name) ? (v, true) : throw Err(CArgumentError, $"unknown keyword: {Inspect(k)}");
        return (found, given);
    }

    static void DefineRactor(RClass c)
    {
        RClass Inner(string name, RClass super) => (RClass)(c.K[name] = new RClass("Ractor::" + name, super)).O;
        var error = Inner("Error", (RClass)CObject.K["RuntimeError"].O);
        Inner("IsolationError", error);

        var own = Sing(c);
        static RactorObj R(Value v) => (RactorObj)v.O;
        c.Allocator = k => throw Err(CTypeError, "allocator undefined for Ractor");
        D0(own, "current", s => RactorObj.Current);
        D0(own, "main", s => RactorObj.Main);
        D0(own, "main?", s => RactorObj.Current == RactorObj.Main);
        D1(own, "shareable?", (s, a) => Sharing.IsShareable(a));
        DK(own, "make_shareable", ["copy"], (s, a, option) =>
            a.Length != 1 ? throw ArgErr(a.Length, 1) : Sharing.MakeShareable(Truthy(option("copy") ?? Nil) ? Messages.Copy(a[0]) : a[0])
        );
        foreach (bool lambda in new[] { false, true })
            DK(own, lambda ? "shareable_lambda" : "shareable_proc", (s, block, a) =>
            {
                var (self, _) = OnlyKeyword(ref a, "self");
                CheckCount(a, 0, 0);
                if (block == null)
                    throw Err(CArgumentError, "tried to create Proc object without a block");
                if (!Sharing.IsShareable(self))
                    throw Err(RactorError("IsolationError"), $"self should be shareable: {ToS(self)}");
                var p = Isolation.MakeShareable(block, self, true);
                p.Lambda |= lambda;
                return p;
            });
        D1(own, "_require", (s, a) => Send(Main, "require", a)); // all code of the program can run in any Ractor

        static string Key(Value v) => VariableName(v);
        static RactorObj Mine(Value s, string what) =>
            s.O == RactorObj.Current ? R(s) : throw Err((RClass)CObject.K["RuntimeError"].O, $"Cannot {what} ractor local storage for non-current ractor");
        D1(own, "[]", (s, a) => RactorObj.Current.Storage.GetValueOrDefault(Key(a), Nil));
        DA(own, "[]=", 2, 2, (s, b, a) => RactorObj.Current.Storage[Key(a[0])] = a[1]);
        D1(c, "[]", (s, a) => Mine(s, "get").Storage.GetValueOrDefault(Key(a), Nil));
        DA(c, "[]=", 2, 2, (s, b, a) => Mine(s, "set").Storage[Key(a[0])] = a[1]);
        DN(own, "store_if_absent", (s, block, a) =>
        {
            CheckCount(a, 1, 1);
            var r = RactorObj.Current;
            var name = Key(a[0]);
            if (r.Storage.TryGetValue(name, out var had))
                return had;
            r.StorageLock.Lock();
            try
            {
                return r.Storage.TryGetValue(name, out had) ? had : r.Storage[name] = Un(block.Call1(block.Self, null, Nil));
            }
            finally
            {
                r.StorageLock.Unlock();
            }
        });
    }
}
