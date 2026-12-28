using System.Collections.Concurrent;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>
/// A Ractor: a Thread with a mailbox, and those that it starts. What it holds is separate from others only because messages are copied or
/// moved, and because its block cannot see the variables around it. Lock it to use the ports, the monitors and the end.
/// </summary>
public sealed class RactorObj : RObject
{
    static readonly List<RactorObj> living = []; // lock it
    static int lastId;

    internal static readonly RactorObj Main = new(null, null) { Leader = ThreadObj.Main };

    internal readonly int Id = Interlocked.Increment(ref lastId);
    internal readonly RString Name;
    internal readonly string Place;
    internal readonly PortObj DefaultPort;
    internal readonly ConcurrentDictionary<string, Value> Storage = new();
    internal readonly MutexObj StorageLock = new(CMutex);

    /// <summary>The Thread that runs its block.</summary>
    internal ThreadObj Leader;

    readonly List<PortObj> monitors = [];
    readonly List<IWaits> waiting = [];
    volatile bool over;
    Value result = Nil;
    RObject error;
    RactorObj successor;
    int lastPort;

    internal static RactorObj Current => ThreadObj.Current.Ractor;

    internal RactorObj(RString name, string place, RClass c = null)
        : base(c ?? CRactor)
    {
        (Name, Place) = (name, place);
        DefaultPort = new(CRactorPort, this);
        lock (living)
            living.Add(this);
    }

    internal static int Count
    {
        get
        {
            lock (living)
                return living.Count;
        }
    }

    internal bool Over => over;

    internal int NextPort() => Interlocked.Increment(ref lastPort) - 1;

    internal string Status =>
        over ? "terminated"
        : Leader is { State: not ThreadObj.States.Runs } ? "blocking"
        : "running";

    internal void Start(Proc block, Value[] a)
    {
        try
        {
            foreach (var x in a)
                DefaultPort.Send(x, false);
            Leader = new ThreadObj(CThread);
            Leader.Start(block, a, this);
        }
        catch
        {
            lock (living)
                living.Remove(this);
            throw;
        }
    }

    /// <summary>The Leader calls this at its end.</summary>
    internal void End(Value value, RObject failure)
    {
        ThreadObj.KillOthers(this);
        PortObj[] tell;
        lock (this)
        {
            (result, error, over) = (value, failure, true);
            tell = [.. monitors];
            monitors.Clear();
        }
        lock (living)
            living.Remove(this);
        foreach (var port in tell)
            port.TrySend(ExitToken);
    }

    Value ExitToken => RSymbol.Get(error != null ? "aborted" : "exited");

    internal bool Monitor(PortObj port)
    {
        lock (this)
            if (!over)
            {
                monitors.Add(port);
                return true;
            }
        port.Send(ExitToken, false);
        return false;
    }

    internal void Unmonitor(PortObj port)
    {
        lock (this)
            monitors.RemoveAll(p => p.Is(port));
    }

    internal void Join()
    {
        var port = new PortObj(CRactorPort, Current);
        Monitor(port);
        try
        {
            if (Wait([port]).What.O == RSymbol.Get("aborted"))
                _ = Taken;
        }
        finally
        {
            Unmonitor(port);
            port.Closed = true;
        }
    }

    /// <summary>What its block returned. Only one Ractor can have that, because it is not copied.</summary>
    internal Value Taken
    {
        get
        {
            var me = Current;
            if ((Interlocked.CompareExchange(ref successor, me, null) ?? me) != me)
                throw Err(RactorError("Error"), "Only the successor ractor can take a value");
            if (error == null)
                return result;
            var e = MkExc(RactorError("RemoteError"), "thrown by remote Ractor.");
            IvPut(e, "@ractor", this);
            IvPut(e, CauseVar, error);
            throw new RubyError(e);
        }
    }

    internal void WakeAll()
    {
        foreach (var t in waiting)
            t.Unpark();
        waiting.Clear();
    }

    /// <summary>Waits until one of the ports, which all belong to this Ractor, has a message.</summary>
    internal static (PortObj From, Value What) Wait(PortObj[] ports)
    {
        var me = ThreadObj.Current;
        var r = me.Ractor;
        foreach (var p in ports)
            if (p.Owner != r)
                throw Err(RactorError("Error"), "only allowed from the creator Ractor of this port");
        while (true)
        {
            me.Check(true);
            lock (r)
            {
                foreach (var p in ports)
                    if (p.TryTake(out var v))
                        return (p, v);
                r.waiting.Add(me);
            }
            try
            {
                me.Park(ThreadObj.Never, true, true);
            }
            finally
            {
                lock (r)
                    r.waiting.Remove(me);
            }
        }
    }
}

/// <summary>A Ractor::Port. A copy of one is the same port.</summary>
public sealed class PortObj : RObject
{
    sealed class Mailbox(RactorObj owner)
    {
        public readonly RactorObj Owner = owner;
        public readonly int Id = owner.NextPort();
        public readonly Queue<Value> Messages = new();
        public bool Closed;
    }

    Mailbox box;

    internal PortObj(RClass c, RactorObj owner)
        : base(c)
    {
        box = new(owner);
        Frozen = true;
    }

    internal RactorObj Owner => box.Owner;
    internal int Id => box.Id;

    internal bool Is(PortObj other) => box == other.box;

    internal bool Closed
    {
        get => box.Closed || Owner.Over;
        set
        {
            lock (Owner)
            {
                box.Closed = value;
                Owner.WakeAll();
            }
        }
    }

    internal void Send(Value v, bool move)
    {
        v = move ? Messages.Move(v) : Messages.Copy(v);
        if (!TrySend(v))
            throw Err(RactorError("ClosedError"), "The port was already closed");
    }

    internal bool TrySend(Value v)
    {
        lock (Owner)
        {
            if (Closed)
                return false;
            box.Messages.Enqueue(v);
            Owner.WakeAll();
            return true;
        }
    }

    internal bool TryTake(out Value v)
    {
        if (box.Messages.TryDequeue(out v))
            return true;
        if (Closed)
            throw Err(RactorError("ClosedError"), "The port was already closed");
        return false;
    }
}

public static partial class RT
{
    static readonly Lock makingRactors = new();
    static RClass ractor;
    static int warnedOfRactors;

    internal static RClass CRactorPort,
        CMovedObject;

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

    /// <summary>For a moved object that a builtin method got as an argument.</summary>
    internal static RubyError NoConversionOfMoved(RShared o) =>
        Err(CTypeError, $"no implicit conversion of Ractor::MovedObject into {(o is RArray ? "Array" : o is RHash ? "Hash" : "String")}");

    internal static RubyError MovedError() => Err(RactorError("MovedError"), "can not send any methods to a moved object");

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
        D0(Inner("RemoteError", error), "ractor", s => IvAt(s, "@ractor"));
        Inner("MovedError", error);
        Inner("ClosedError", CStopIteration);
        Inner("UnsafeError", error);
        Inner("IsolationError", error);

        var moved = CMovedObject = Inner("MovedObject", CBasic);
        foreach (var n in new[] { "method_missing", "==", "!", "!=", "__send__", "__id__", "equal?", "instance_eval", "instance_exec" })
            DN(moved, n, (s, b, a) => throw MovedError());

        var port = CRactorPort = Inner("Port", CObject);
        port.Allocator = k => new PortObj(k, RactorObj.Current);
        static PortObj P(Value v) => v.O as PortObj ?? throw Err(CTypeError, $"wrong argument type {ClassOf(v).Real().Label} (expected Ractor::Port)");
        D0(port, "receive", s => RactorObj.Wait([P(s)]).What);
        DK(port, "send", ["move"], (s, a, option) =>
        {
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            P(s).Send(a[0], Truthy(option("move") ?? Nil));
            return s;
        });
        Also(port, "send", "<<");
        D0(port, "close", s =>
        {
            if (P(s).Owner != RactorObj.Current)
                throw Err(RactorError("Error"), "closing port by other ractors is not allowed");
            P(s).Closed = true;
            return s;
        });
        D0(port, "closed?", s => P(s).Closed);
        D0(port, "inspect", s => V($"#<Ractor::Port to:#{P(s).Owner.Id} id:{P(s).Id}>"));

        var own = Sing(c);
        static RactorObj R(Value v) => (RactorObj)v.O;
        c.Allocator = k => throw Err(CTypeError, "allocator undefined for Ractor");
        DK(own, "new", (s, block, a) =>
        {
            var (name, _) = OnlyKeyword(ref a, "name");
            if (block == null)
                throw Err(CArgumentError, "must be called with a block");
            RString text = null;
            if (!name.IsNil)
            {
                text = ToStr(name);
                if (!text.Enc.AsciiCompatible)
                    throw Err(CArgumentError, $"ASCII incompatible encoding ({text.Enc.Name})");
                text = Frozen(new RString(text.Sp.ToArray()) { Enc = text.Enc });
            }
            if (Interlocked.Exchange(ref warnedOfRactors, 1) == 0)
                WarnAs("experimental", "Ractor API is experimental and may change in future versions of Ruby.");
            block = Isolation.Isolate(block);
            var place = Backtrace.Current(0) is [var at, ..] ? $"{at.File}:{at.Line}" : null;
            var r = new RactorObj(text, place, (RClass)s.O);
            r.Start(block, a);
            return r;
        });
        D0(own, "current", s => RactorObj.Current);
        D0(own, "main", s => RactorObj.Main);
        D0(own, "main?", s => RactorObj.Current == RactorObj.Main);
        D0(own, "count", s => (long)RactorObj.Count);
        D0(own, "receive", s => RactorObj.Wait([RactorObj.Current.DefaultPort]).What);
        Also(own, "receive", "recv");
        D0(c, "receive", s => RactorObj.Wait([R(s).DefaultPort]).What);
        Also(c, "receive", "recv");
        c.M["receive"].V = c.M["recv"].V = Vis.Private;
        DN(own, "select", (s, b, a) =>
        {
            if (a.Length == 0)
                throw Err(CArgumentError, "specify at least one Ractor::Port or Ractor");
            var made = new PortObj[a.Length]; // for the Ractors
            try
            {
                var ports = new PortObj[a.Length];
                for (int i = 0; i < a.Length; i++)
                    if (a[i].O is RactorObj r)
                        r.Monitor(ports[i] = made[i] = new(CRactorPort, RactorObj.Current));
                    else
                        ports[i] = a[i].O as PortObj ?? throw Err(CArgumentError, "should be Ractor::Port or Ractor");
                var (from, what) = RactorObj.Wait(ports);
                int at = Array.IndexOf(ports, from);
                return new RArray([a[at], made[at] != null ? R(a[at]).Taken : what]);
            }
            finally
            {
                for (int i = 0; i < a.Length; i++)
                    if (made[i] is { } p)
                    {
                        R(a[i]).Unmonitor(p);
                        p.Closed = true;
                    }
            }
        });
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

        DK(c, "send", ["move"], (s, a, option) =>
        {
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            R(s).DefaultPort.Send(a[0], Truthy(option("move") ?? Nil));
            return s;
        });
        Also(c, "send", "<<");
        D0(c, "default_port", s => R(s).DefaultPort);
        D0(c, "close", s => Send(R(s).DefaultPort, "close"));
        D0(c, "name", s => R(s).Name is { } n ? n : Nil);
        D0(c, "inspect", s =>
            V($"#<Ractor:#{R(s).Id}{(R(s).Name is { } n ? " " + n : "")}{(R(s).Place is { } p ? " " + p : "")} {R(s).Status}>")
        );
        Also(c, "inspect", "to_s");
        D0(c, "join", s =>
        {
            R(s).Join();
            return s;
        });
        D0(c, "value", s =>
        {
            R(s).Join();
            return R(s).Taken;
        });
        D1(c, "monitor", (s, a) => R(s).Monitor(P(a)));
        D1(c, "unmonitor", (s, a) =>
        {
            R(s).Unmonitor(P(a));
            return s;
        });
    }
}
