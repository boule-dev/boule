using System.Runtime.CompilerServices;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// What C has seen of a String since it last called something, in a program with several threads. In CRuby no other thread runs meanwhile, so C asks for the
/// length and the address one after the other, and writes there. Here another thread can change the String in between. C goes on with the buffer and the
/// length that it has seen, and the String with those of the other thread, until C says that it has changed something.
/// Only the thread that has the lock of the extensions uses this.
/// </summary>
sealed unsafe class SeenString
{
    static Dictionary<RString, SeenString> all = new(ReferenceEqualityComparer.Instance);
    static SeenString last;

    readonly RString text;
    readonly nint slot;
    byte[] buffer;
    int length;

    SeenString(RString text, nint slot) => (this.text, this.slot) = (text, slot);

    internal static SeenString Of(long v, RString s)
    {
        if (last?.text == s)
            return last;
        if (!all.TryGetValue(s, out last))
        {
            RString.Looker = Environment.CurrentManagedThreadId; // before the string knows that C has it
            all[s] = last = new(s, (nint)v);
            s.GoOnInC(ref last.buffer, ref last.length);
        }
        return last;
    }

    /// <summary>C calls something or returns, so it knows that Strings can change.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Forget()
    {
        if (last == null)
            return;
        if (all.Count > 100)
            all = new(ReferenceEqualityComparer.Instance); // Clear goes through all the room of a table, which never becomes smaller
        else
            all.Clear();
        last = null;
        RString.Looker = 0;
    }

    internal int Length => length;

    /// <summary>With a zero after it. The slot keeps it in its place.</summary>
    internal byte* Address => Handles.Pinned((byte*)slot, buffer);

    internal int Capacity => buffer.Length;

    internal void Append(ReadOnlySpan<byte> more) => text.GoOnInC(ref buffer, ref length, -1, 0, more);

    internal void Resize(int n, int room) => text.GoOnInC(ref buffer, ref length, n, room);

    /// <summary>C has written that many bytes into the buffer.</summary>
    internal void Written(int n) => text.GoOnInC(ref buffer, ref length, n, 0, written: true);
}
