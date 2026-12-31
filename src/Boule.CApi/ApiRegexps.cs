using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Boule.Loupe;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// What c/regexp.c needs for the functions of Onigmo
public static unsafe partial class Api
{
    /// <summary>What rb_reg_prepare_re was last called for. Matches in its bytes need no copy of them.</summary>
    [ThreadStatic]
    static WeakReference<RString> subject;

    /// <summary>The number of groups, or -1 before initialize.</summary>
    public static int boule_regexp_groups(long r) => To<RRegexp>(r, "Regexp").X?.NG ?? -1;

    /// <summary>Checks that a Regexp can be applied to a String. Returns the encoding that both have then.</summary>
    public static int boule_regexp_prepare(long r, long s)
    {
        var regexp = To<RRegexp>(r, "Regexp");
        var text = String(s);
        if (subject == null)
            subject = new(text);
        else
            subject.SetTarget(text);
        return Encodings.IndexOf(CommonEncoding(regexp, text));
    }

    /// <summary>For onig_match and onig_search: matches in memory of C.</summary>
    /// <param name="global">Where \G matches.</param>
    /// <param name="here">Whether the match has to begin at start. If not, global has to be the same as start.</param>
    /// <param name="groups">For the places where each group begins and ends, -1 if it does not take part.</param>
    /// <returns>Where the match begins, -1 if there is none, or the number of an error.</returns>
    public static long boule_regexp_match(long r, long text, long length, long global, long start, int here, int encoding, long groups)
    {
        var known = subject != null && subject.TryGetTarget(out var s) ? s : null;
        try
        {
            var found = MatchInMemory(((RRegexp)ToRuby(r).O).X, (byte*)text, checked((int)length), Encodings.At(encoding), known, (int)global, (int)start, here != 0);
            if (found == null)
                return -1;
            for (int i = 0; i < found.Length; i++)
                ((long*)groups)[i] = found[i];
            return found[0];
        }
        catch (RxTimeout)
        {
            return -23; // ONIGERR_TIMEOUT
        }
    }

    /// <summary>A warning about a pattern, or nil after the last one.</summary>
    /// <param name="verbose">Gets 1 if it is only for $VERBOSE.</param>
    public static long boule_regexp_warning(long r, int i, long verbose)
    {
        if (((RRegexp)ToRuby(r).O).X.Warnings is not { } all || i >= all.Count)
            return Qnil;
        *(int*)verbose = all[i].Verbose ? 1 : 0;
        return ToC(new RString(WarningOf((RRegexp)ToRuby(r).O, all[i].Text)));
    }

    sealed class Memory(long size, object keeps)
    {
        internal readonly object Keeps = keeps;
        internal readonly nint At = (nint)NativeMemory.AllocZeroed((nuint)size);

        ~Memory() => NativeMemory.Free((void*)At);
    }

    static readonly ConditionalWeakTable<object, Memory> memories = [];

    /// <summary>Memory that is there as long as the object, first with zeros, and always at the same place.</summary>
    /// <param name="size">0 if there may be none yet.</param>
    /// <param name="keeps">An object that lives as long, since the memory has its VALUE.</param>
    public static long boule_memory(long o, long size, long keeps)
    {
        var owner = ToRuby(o).O;
        return memories.TryGetValue(owner, out var made) ? made.At
            : size == 0 ? 0
            : memories.GetValue(owner, _ => new(size, ToRuby(keeps).O)).At;
    }
}
