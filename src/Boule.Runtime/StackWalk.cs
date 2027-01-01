using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
///     Notes where the methods on the stack go on, without asking .NET which they are: many programs raise errors whose backtrace nobody reads. It goes from
///     frame to frame by the frame pointers. Where .NET has none, it knows from the machine code of the method how far its caller is.
///     .NET does not promise any of this. So each address that is seen for the first time counts only after a comparison with .NET's own StackTrace,
///     and where the two differ, or anything is unknown, the StackTrace is taken.
/// </summary>
static unsafe class StackWalk
{
    /// <summary>What to do at an address. Else the method has no frame pointer: the words from its stack pointer to above its return address, and from bit 20
    /// one more than the word with the frame pointer of its caller, or 0.</summary>
    const int HasFrame = 0,
        Unknown = -1, // C, or code that .NET can free
        New = -2, // not in the table
        SeenOnce = -3, // most are never seen again, so to look at the code would not pay
        Continued = 1 << 30; // see Look. With the words from the frame pointer to above the return address

    const int MostDifferences = 50;

    static readonly string option = Environment.GetEnvironmentVariable("BOULE_STACK");
    static readonly bool x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
    static bool on =
        option != "0"
        && WaitingCallers.CanResolve
        && !OperatingSystem.IsWindows()
        && (option is "1" or "check" || IsTested);

    // A program can run with a later .NET than it was made for
    static bool IsTested => x64 && OperatingSystem.IsLinux() && !ThisSystem.Musl && Environment.Version.Major == 11;
    static int differences;

    [ThreadStatic]
    static nint top; // of the stack

    [ThreadStatic]
    static nint[] found;

    /// <summary>This thread's Ruby code is below this address.</summary>
    internal static void BeginAt(nint address) => top = Math.Max(top, address);

    /// <summary>The addresses in the methods on the stack, innermost first, beginning with that of CallStack.Made, which must call this. Null if only .NET can tell.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static nint[] Addresses()
    {
        nint here = 0;
        if (!on || (nint)(&here) >= top)
            return null;
        try
        {
            var frame = Begin(&here);
            if (frame == 0)
            {
                Count();
                return null;
            }
            var all = found ??= new nint[256];
            Dictionary<nint, int> news = null;
            int n = Follow(frame, ref all, ref news);
            found = all;
            if (n == 0)
                return null;
            var r = all.AsSpan(0, n).ToArray();
            if (news == null && option != "check")
                return r;
            int wrong = Difference(r, out bool elsewhere);
            if (wrong >= 0)
            {
                Note(r[wrong] + 1, Unknown);
                if (!elsewhere)
                    Count();
                return null;
            }
            if (news != null)
                foreach (var (place, kind) in news)
                    Note(place, kind);
            return r;
        }
        catch (Exception e)
        {
            // None is expected, but whatever it is, the program must get its own error
            on = false;
            if (option == "check")
                Console.Error.WriteLine("BOULE_STACK: no frame, " + e);
            return null;
        }
    }

    static void Count()
    {
        if (Interlocked.Increment(ref differences) >= MostDifferences)
            on = false;
    }

    // Return addresses in CallStack.Made. .NET compiles it more than once
    static nint[] begins = [];

    /// <summary>The frame of Addresses: near its variable, and next to it is an address in the method that called it. On x64 it is above. On arm64 it is below,
    /// and further down can be what is left of earlier ones, so the nearest counts.</summary>
    static nint Begin(nint* from)
    {
        const int near = 64;
        int step = x64 ? 1 : -1;
        var known = begins;
        for (int i = 1; i < near; i++)
            if (IsFrame(from + i * step) && known.AsSpan().Contains(from[i * step + 1]))
                return (nint)(from + i * step);
        if (known.Length < 8)
            for (int i = 1; i < near; i++)
                if (IsFrame(from + i * step) && WaitingCallers.Resolved([from[i * step + 1] - 1]).GetFrame(0) is { } f && IsCaller(f))
                {
                    begins = [.. known, from[i * step + 1]];
                    return (nint)(from + i * step);
                }
        if (option == "check")
            Console.Error.WriteLine("BOULE_STACK: no frame to begin with");
        return 0;
    }

    // A DynamicMethod has no handle and no declaring type, and what is left on the stack can lead to one
    static bool IsCaller(StackFrame f) => f.GetMethod() is { } m && m.DeclaringType == typeof(CallStack) && m.Name == nameof(CallStack.Made);

    static bool IsFrame(nint* at) => (nint)(at + 1) < top && *at > (nint)at && *at < top + 4096 && (*at & 7) == 0;

    /// <param name="frame">Where a method has kept the frame pointer of its caller; the return address is above.</param>
    /// <returns>How many there are, 0 if that is unknown.</returns>
    static int Follow(nint frame, ref nint[] all, ref Dictionary<nint, int> news)
    {
        var top = StackWalk.top;
        int n = 0;
        var above = frame + 16; // the stack pointer after the return
        frame = *(nint*)frame;
        while (above < top)
        {
            var place = ((nint*)above)[-1];
            if (n == all.Length)
                Array.Resize(ref all, n * 2);
            all[n++] = place - 1; // in the call, not after it
            int kind = Kind(place);
            if (kind is New or SeenOnce)
            {
                if (kind == New && news == null && option != "check")
                {
                    Note(place, SeenOnce);
                    return 0;
                }
                news ??= [];
                if (!news.TryGetValue(place, out kind))
                    news[place] = kind = Look(place, frame, top);
                if (kind == Unknown)
                {
                    Note(place, kind);
                    if (option == "check")
                        Console.Error.WriteLine($"BOULE_STACK: {WaitingCallers.Resolved([place - 1]).GetFrame(0)?.GetMethod()?.ToString() ?? "C"} after {WaitingCallers.Resolved([all[Math.Max(0, n - 2)]]).GetFrame(0)?.GetMethod()} unknown");
                }
            }
            if (kind == Unknown)
                return 0;
            if (kind > 0 && (kind & Continued) == 0)
            {
                if (kind >> 20 is > 0 and var slot)
                {
                    var saved = (nint*)above + slot - 1;
                    if ((nint)saved >= top)
                        return 0;
                    frame = *saved;
                }
                above += (kind & 0xfffff) * 8;
                continue;
            }
            if (frame >= top)
                return frame - top < 4096 ? n : 0;
            if (frame < above || (frame & 7) != 0)
                return 0;
            above = frame + (kind == HasFrame ? 2 : kind & 0xfffff) * 8;
            frame = *(nint*)frame;
        }
        return above - top < 4096 ? n : 0;
    }

    /// <summary>Reads the first instructions of the method.</summary>
    static int Look(nint place, nint frame, nint top)
    {
        var f = WaitingCallers.Resolved([place - 1]).GetFrame(0);
        if (f == null)
            return WaitingCallers.IsCompiled(place - 1) ? HasFrame : Unknown; // the comparison shows whether that is right
        if (f.GetMethod() is not { } method || method.IsCollectible || method.DeclaringType == null || f.GetNativeOffset() == StackFrame.OFFSET_UNKNOWN)
            return Unknown;
        if (!x64)
            return HasFrame;
        var code = (byte*)(place - 1 - f.GetNativeOffset());
        // push rax; mov rax, [rbp]; push rax: a loop that went on in optimised code. The return address is in the frame of the first code, which is still there
        if (new ReadOnlySpan<byte>(code, 6).SequenceEqual<byte>([0x50, 0x48, 0x8B, 0x45, 0, 0x50]))
        {
            var from = (nint*)frame;
            if (!IsFrame(from))
                return Unknown;
            for (int i = 1; i < 0x10000 && (nint)(from + i + 1) < top; i++)
                if (from[i] == from[0] && WaitingCallers.Resolved([from[i + 1] - 1]).FrameCount > 0)
                    return Continued | i + 2;
            return Unknown;
        }
        int pushed = 0,
            saved = 0, // which push was that of the frame pointer
            size = 0;
        while (true)
            if (code[0] is >= 0x50 and < 0x58) // push
            {
                pushed++;
                if (*code++ == 0x55)
                    saved = pushed;
            }
            else if (code[0] == 0x41 && code[1] is >= 0x50 and < 0x58) // push r8 to r15
            {
                pushed++;
                code += 2;
            }
            else
                break;
        if (code[0] == 0x4C && code[1] == 0x8D && code[2] == 0x9C) // lea r11, [rsp - n]: a large frame, each page of which is touched
            return saved != 0 ? HasFrame : Unknown;
        if (code[0] == 0x48 && code[1] == 0x83 && code[2] == 0xEC) // sub rsp, n
        {
            size = code[3];
            code += 4;
        }
        else if (code[0] == 0x48 && code[1] == 0x81 && code[2] == 0xEC)
        {
            size = *(int*)(code + 3);
            code += 7;
        }
        if (code[0] == 0xC5 && code[1] == 0xF8 && code[2] == 0x77) // vzeroupper
            code += 3;
        // lea rbp, [rsp + n] or mov rbp, rsp
        if (saved != 0 && code[0] == 0x48 && (code[1] == 0x8D && code[2] is 0x6C or 0xAC && code[3] == 0x24 || code[1] == 0x8B && code[2] == 0xEC))
            return HasFrame;
        int words = size / 8 + pushed;
        return size < 0 || words >= 1 << 9 ? Unknown : words + 1 | (saved == 0 ? 0 : words - saved + 1) << 20;
    }

    /// <summary>Compares them with what .NET finds. The first one that leads to a wrong one, or -1.</summary>
    /// <param name="elsewhere">Only the place in a method differs, as in the handler of a catch, where .NET gives the place of the error.</param>
    static int Difference(nint[] places, out bool elsewhere)
    {
        var mine = WaitingCallers.Resolved(places).GetFrames();
        var real = new StackTrace(false).GetFrames();
        int skip = Array.FindIndex(real, IsCaller),
            i = 0;
        if (skip >= 0)
            while (i < mine.Length && skip + i < real.Length && IsSame(mine[i], real[skip + i]))
                i++;
        elsewhere = i < mine.Length && skip + i < real.Length && IsMethod(mine[i], real[skip + i]);
        if (i == mine.Length && i > 0)
            return -1;
        if (option == "check")
            Console.Error.WriteLine($"BOULE_STACK: {Shown(mine, i)} instead of {Shown(real, skip + i)} after {Shown(mine, i - 1)}");
        if (elsewhere)
            i++;
        int at = 0; // in places, some of which no StackTrace shows
        for (int shown = 0; at < places.Length - 1; at++)
            if (WaitingCallers.Resolved([places[at]]).FrameCount > 0 && ++shown >= i)
                break;
        while (at < places.Length - 1 && WaitingCallers.Resolved([places[at + 1]]).FrameCount == 0)
            at++;
        return at;

        static string Shown(StackFrame[] all, int i) => i >= 0 && i < all.Length ? $"{all[i].GetMethod()?.DeclaringType}.{all[i].GetMethod()?.Name}+{all[i].GetNativeOffset()} (IL {all[i].GetILOffset()})" : "nothing";
        static bool IsMethod(StackFrame a, StackFrame b) => a.GetMethod() is { DeclaringType: not null } m && b.GetMethod() is { DeclaringType: not null } n && m.MetadataToken == n.MetadataToken && m.Module == n.Module;
        static bool IsSame(StackFrame a, StackFrame b) =>
            IsMethod(a, b) && b.GetNativeOffset() - a.GetNativeOffset() is 0 or 1 && a.GetILOffset() == b.GetILOffset();
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, StackFrame> frames = new();

    /// <summary>The method at an address that Addresses gave, or null if it is one that no StackTrace shows. Its code is never freed, so each is looked up once.</summary>
    internal static StackFrame Frame(nint address) => frames.GetOrAdd(address, static x => WaitingCallers.Resolved([x]).GetFrame(0));

    // A table of addresses. It only grows, as there are only so many calls in the code of a program
    sealed class Table(int size)
    {
        internal readonly nint[] Places = new nint[size];
        internal readonly int[] Kinds = new int[size];
        internal int Count;

        internal int Find(nint place)
        {
            int mask = Places.Length - 1,
                i = (int)((ulong)place * 0x9E3779B97F4A7C15 >> 40) & mask;
            while (true)
            {
                var there = Volatile.Read(ref Places[i]);
                if (there == place || there == 0)
                    return i;
                i = i + 1 & mask;
            }
        }
    }

    static Table table = new(4096);
    static readonly Lock changes = new();

    static int Kind(nint place)
    {
        var t = table;
        int i = t.Find(place);
        return t.Places[i] == place ? t.Kinds[i] : New; // another thread may have put a different one there since
    }

    static void Note(nint place, int kind)
    {
        lock (changes)
        {
            var t = table;
            if (t.Count * 2 >= t.Places.Length)
            {
                var larger = new Table(t.Places.Length * 2);
                for (int i = 0; i < t.Places.Length; i++)
                    if (t.Places[i] != 0)
                        Put(larger, t.Places[i], t.Kinds[i]);
                table = t = larger;
            }
            Put(t, place, kind);
        }

        static void Put(Table t, nint place, int kind)
        {
            int i = t.Find(place);
            bool isNew = t.Places[i] == 0;
            t.Kinds[i] = kind;
            Volatile.Write(ref t.Places[i], place);
            if (isNew)
                t.Count++;
        }
    }
}
