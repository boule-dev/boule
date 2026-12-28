using System.Reflection;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>What happens to objects on the way from one Ractor to another: those that cannot be shared are copied.</summary>
static class Messages
{
    static readonly Func<object, object> shallow = typeof(object)
        .GetMethod(nameof(MemberwiseClone), BindingFlags.Instance | BindingFlags.NonPublic)
        .CreateDelegate<Func<object, object>>();

    internal static Value Copy(Value v) => Sharing.IsShareable(v) ? v : Copy(v, new(ReferenceEqualityComparer.Instance));

    static Value Copy(Value v, Dictionary<object, Value> made)
    {
        if (Sharing.IsShareable(v))
            return v;
        if (made.TryGetValue(v.O, out var known))
            return known;
        if (v.O is Proc or MethodObj or ThreadObj or BindObj or TracePointObj or LocationObj)
            throw Err(CTypeError, $"allocator undefined for {ClassOf(v).Real().Label}");
        if (v.O is MatchCell or not (RShared or RRange or RObject or FiberObj)) // Boule's own, such as a backtrace. Never changes
            return v;
        if (v.O is NetObject net && NetSharing.Of(net) == NetPassing.Copied)
        {
            var same = new NetObject((NetClass)net.Class.Real(), shallow(net.Target));
            made[net] = same;
            CopyVariables(net, same);
            Replace(same, x => Copy(x, made));
            same.Frozen = net.Frozen;
            return same;
        }
        if (!CanCopy(v.O))
            throw Err(RactorError("Error"), $"can not copy {ClassOf(v).Real().Label} object.");
        var copy = DupV(v, true, Nil);
        made[v.O] = copy;
        copy.O.Frozen = false; // nobody else knows it yet
        Replace(copy, x => Copy(x, made));
        copy.O.Frozen = v.O.Frozen;
        return copy;
    }

    /// <summary>The last two have no method for it, which is the error that CRuby has, too.</summary>
    static bool CanCopy(RBasic o) =>
        Sharing.MayBe(o) || o is RandomObj or BufferObj or StatObj or MutexObj or QueueObj or ConditionVariableObj || o.GetType().Name == "DigestObj";

    /// <summary>Puts something else in place of everything that an object holds.</summary>
    static void Replace(Value v, Func<Value, Value> by)
    {
        if (v.O is RObject o)
            for (int i = 0; i < o.Shape.Slots; i++)
            {
                ref var slot = ref o.Slot(i);
                var x = slot.Get();
                if (x.O != null)
                    slot.Set(by(x));
            }
        else if (side.TryGetValue(v.O, out var vars))
            lock (vars)
                foreach (var (name, x) in vars.ToArray())
                    vars[name] = by(x);
        switch (v.O)
        {
            case RArray a:
                for (int i = 0; a.TryGet(i, out var x); i++)
                    if (x.O != null)
                        a.TrySet(i, by(x));
                break;
            case RHash h:
                Replace(h, by);
                break;
            case SetObj s:
                Replace(s.Items, by);
                break;
            case RRange r:
                (r.A, r.B) = (by(r.A), by(r.B));
                break;
        }
    }

    static void Replace(RHash h, Func<Value, Value> by)
    {
        if (h.DefP is { KnownShareable: false } p)
            by(p); // raises an error
        h.Def = by(h.Def);
        var items = h.Items().ToArray();
        if (items.All(x => x.Item1.O is null or RSymbol && x.Item2.O is null or RSymbol))
            return;
        h.Clear();
        foreach (var (key, value) in items)
            h.Set(by(key), by(value));
    }
}
