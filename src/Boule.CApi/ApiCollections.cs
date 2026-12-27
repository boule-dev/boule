using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Strings, arrays, hashes
public static unsafe partial class Api
{
    // ---- strings

    public static long boule_str_len(long v) => String(v).L;

    public static long boule_str_ptr(long v)
    {
        var s = String(v);
        if (!s.Frozen)
            s.Touch(); // C may write there
        return (long)Handles.Bytes((byte*)v, s);
    }

    public static long rb_str_new(long p, long n)
    {
        if (n < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)n + 1));
        if (p != 0)
            new Span<byte>((byte*)p, (int)n).CopyTo(bytes);
        else
            bytes.AsSpan().Clear();
        bytes[n] = 0;
        return ToC(new RString(bytes, (int)n) { Enc = REnc.Binary });
    }

    public static long rb_str_dup(long v)
    {
        var s = String(v).Settled;
        return ToC(new RString([.. s.Sp, 0], s.L) { Class = s.Class.Real(), Enc = s.Enc });
    }

    /// <summary>nil stays nil: bcrypt counts on it.</summary>
    public static long rb_str_new_frozen(long v)
    {
        if (!IsObject(v) || ToRuby(v).O is not RString { Frozen: false })
            return v;
        long copy = rb_str_dup(v);
        return rb_obj_freeze(copy);
    }

    public static long rb_string_value(long v)
    {
        if (IsObject(*(long*)v) && Peek(*(long*)v) is RString)
            return *(long*)v;
        RString s;
        using (new Outside())
            s = ToStrItself(ToRuby(*(long*)v));
        return *(long*)v = ToC(s);
    }

    public static long rb_string_value_ptr(long v) => boule_str_ptr(rb_string_value(v));

    public static long rb_str_cat(long v, long p, long n)
    {
        if (n < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var s = Writable(String(v));
        var more = new ReadOnlySpan<byte>((byte*)p, checked((int)n));
        s.Append(s.L + more.Length > s.B.Length ? more.ToArray() : more); // it can be a part of itself, which then moves
        return v;
    }

    /// <summary>
    /// For rb_sprintf: a String goes into one that has only ASCII so far, or that has the same encoding. The result takes the encoding of what is not ASCII.
    /// </summary>
    /// <param name="width">The least number of bytes, negative if the spaces go after it.</param>
    /// <param name="most">The largest number of bytes, or -1.</param>
    public static void boule_str_add(long v, long added, long width, long most)
    {
        var (s, t) = (String(v), String(added).Settled);
        if (s.Enc != t.Enc && t.Sp.ContainsAnyExceptInRange((byte)0, (byte)127) && !s.Sp.ContainsAnyExceptInRange((byte)0, (byte)127))
        {
            s.Enc = t.Enc;
            Handles.Refresh((byte*)v);
        }
        var bytes = t.Sp[..(most < 0 ? t.L : (int)Math.Min(t.L, most))].ToArray();
        var spaces = new byte[Math.Max(0, Math.Abs(width) - bytes.Length)];
        spaces.AsSpan().Fill((byte)' ');
        if (width > 0)
            s.Append(spaces);
        s.Append(bytes);
        if (width < 0)
            s.Append(spaces);
    }

    /// <summary>C is about to write into it.</summary>
    public static void rb_str_modify(long v) => Writable(String(v));

    // ---- encodings

    static readonly Dictionary<int, nint> encodingNames = [];

    public static long boule_enc_name(int i)
    {
        if (!encodingNames.TryGetValue(i, out nint name))
            encodingNames[i] = name = Marshal.StringToCoTaskMemUTF8(Encodings.At(i).Name);
        return name;
    }

    public static int rb_enc_get_index(long v) =>
        ToRuby(v).O switch
        {
            RString s => Encodings.IndexOf(s.Enc),
            RSymbol s => System.Text.Ascii.IsValid(s.Name) ? 2 : 1,
            RRegexp r => Encodings.IndexOf(r.Enc),
            _ => -1,
        };

    public static long rb_enc_associate_index(long v, int i)
    {
        var s = Writable(String(v));
        s.Relabel(Encodings.At(i));
        Handles.Refresh((byte*)v);
        return v;
    }

    /// <summary>The least and the largest number of bytes that a character has.</summary>
    public static int boule_enc_lengths(int i)
    {
        var (least, most) = Encodings.At(i).Kind switch
        {
            REnc.Shape8.Utf8 => (1, 4),
            REnc.Shape8.Utf16 => (2, 4),
            REnc.Shape8.Utf32 => (4, 4),
            REnc.Shape8.EucJp => (1, 3),
            REnc.Shape8.ShiftJis or REnc.Shape8.Double => (1, Encodings.At(i).Name == "GB18030" ? 4 : 2),
            _ => (1, 1),
        };
        return least << 8 | most;
    }

    // ---- arrays

    public static long boule_ary_len(long v) => Array(v).Count;

    public static long boule_ary_ptr(long v)
    {
        return (long)CallFrame.Current.ElementsOf(Array(v));
    }

    public static long rb_ary_new_capa(long n) => n >= 0 ? ToC(new RArray()) : throw Err(CArgumentError, "negative array size (or size too big)");

    public static long rb_ary_new_from_values(long n, long values) => ToC(new RArray(ToRuby(checked((int)n), (long*)values)));

    public static long rb_ary_entry(long a, long i) => ToC(Array(a).Get(i));

    public static void rb_ary_store(long a, long i, long v) => Writable(Array(a)).Set(i, ToRuby(v));

    public static long rb_ary_push(long a, long v)
    {
        Writable(Array(a)).Push(ToRuby(v));
        return a;
    }

    public static long rb_ary_pop(long a) => Writable(Array(a)).TryPop(out var v) ? ToC(v) : Qnil;

    public static long rb_ary_subseq(long v, long at, long n)
    {
        var a = Array(v);
        return at < 0 || n < 0 || at > a.Count ? Qnil : ToC(new RArray(a.Part(at, n)));
    }

    // ---- hashes

    static RHash Hash(long v) => To<RHash>(v, "Hash");

    public static long rb_hash_new() => ToC(new RHash());

    public static long rb_hash_aref(long h, long k)
    {
        var (hash, key) = (Hash(h), ToRuby(k));
        Value v;
        using (new Outside())
            if (!hash.Try(key, out v))
                v = Send(hash, "default", key);
        return ToC(v);
    }

    public static long rb_hash_aset(long h, long k, long v)
    {
        var (hash, key, value) = (Writable(Hash(h)), ToRuby(k), ToRuby(v));
        using var _ = new Outside(); // hash and eql? of the key
        hash.Set(key, value);
        return v;
    }
}
