using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

public static partial class RT
{
    /// <summary>
    /// A running call of Kernel#catch. A throw makes an Unwind for it, which goes from one Ruby method to the next as a result, like an error. See
    /// "Errors as results" in docs/architecture.md.
    /// </summary>
    internal record CatchFrame(Value Tag, CatchFrame Outer);

    /// <summary>The calls of Kernel#catch that a throw can reach, innermost first.</summary>
    [ThreadStatic]
    internal static CatchFrame Catches;

    static Value ThrowTo(Value tag, Value value)
    {
        for (var c = Catches; c != null; c = c.Outer)
            if (c.Tag.O == tag.O && c.Tag.N == tag.N)
            {
                failing = new Unwind(c, value);
                return new(failed);
            }
        return Nil;
    }

    /// <summary>Whether a rescue has to let it pass, as it is a throw on its way to a catch.</summary>
    [CompiledCode]
    public static bool IsThrow(Exception e) => e is Unwind { Tag: CatchFrame };

    /// <summary>For Kernel#throw. Returns nil if there is no catch with that tag.</summary>
    [StackTraceHidden]
    sealed class ThrowToCatch : M2
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value tag, Value value) => ThrowTo(tag, value);
    }

    [BuiltinFrame("Kernel#catch")]
    sealed class Catch : MN
    {
        static readonly FrameInfo frame = new(FrameInfo.Prelude, "Kernel#catch", null);

        internal Catch()
        {
            Arity = -1;
            MaxArgs = 1;
        }

        Value TagOf(Value[] a)
        {
            if (a.Length > 1)
                throw ArgErr(a.Length, "0..1");
            if (a.Length == 0)
                return NewTag();
            if (a[0].O is RHash h)
                h.IsKw = false;
            return a[0];
        }

        static Value NewTag() => new(new RObject(CObject));

        static CatchFrame Enter(Value tag, Proc block)
        {
            if (block == null)
                throw NoBlock("no block given");
            return Catches = new CatchFrame(tag, Catches);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw0(Value s, Proc b) => Raw1(s, b, NewTag());

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => Raw1(s, b, TagOf(a));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value tag)
        {
            var mine = Enter(tag, b);
            var error = CurError;
            Value v;
            try
            {
                v = b.Raw1(b.Self, null, tag);
            }
            catch (Unwind u) when (u.Tag == (object)mine) // C# or a Fiber is between
            {
                CurError = error; // the throw can have left a rescue
                return u.V;
            }
            finally
            {
                Catches = mine.Outer;
            }
            if (!Failed(v))
                return v; // also a break, which the caller looks for
            if (failing is Unwind to && to.Tag == (object)mine)
            {
                failing = null;
                CurError = error;
                return to.V;
            }
            return Through(v, frame);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall0(Value s, Proc b) => await ACall1(s, b, NewTag());

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await ACall1(s, b, TagOf(a));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall1(Value s, Proc b, Value tag)
        {
            var mine = Enter(tag, b);
            var error = CurError;
            try
            {
                return await b.ACall1(b.Self, null, tag);
            }
            catch (Unwind u) when (u.Tag == (object)mine)
            {
                CurError = error; // the throw can have left a rescue
                return u.V;
            }
            finally
            {
                Catches = mine.Outer;
            }
        }
    }
}
