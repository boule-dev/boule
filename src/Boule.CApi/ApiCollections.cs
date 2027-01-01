using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Strings, arrays, hashes
public static unsafe partial class Api
{
    // ---- strings

    public static c_long boule_str_len(long v)
    {
        var s = String(v);
        return RT.Threads ? SeenString.Of(v, s).Length : s.L;
    }

    public static long boule_str_ptr(long v)
    {
        var s = String(v);
        if (RT.Threads)
            return (long)SeenString.Of(v, s).Address;
        if (!s.Frozen)
            s.TouchForC(); // C may write there
        return (long)Handles.Bytes((byte*)v, s);
    }

    /// <summary>A size that a String can have in .NET. In CRuby there is no memory for much larger ones.</summary>
    static int StringSize(long n) => n < System.Array.MaxLength - 4 ? (int)n : throw Err(CNoMem, "failed to allocate memory");

    public static long rb_str_new(long p, c_long n)
    {
        if (n < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var bytes = GC.AllocateUninitializedArray<byte>(StringSize(n) + 1);
        if (p != 0)
            new Span<byte>((byte*)p, (int)n).CopyTo(bytes);
        else
            bytes.AsSpan().Clear();
        bytes[n] = 0;
        return ToC(new RString(bytes, (int)n) { Enc = REnc.Binary });
    }

    /// <summary>An empty one, where C can write so many bytes before rb_str_set_len.</summary>
    public static long rb_str_buf_new(c_long room)
    {
        if (room < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        return ToC(new RString(new byte[Math.Max(24, StringSize(room) + 1)], 0) { Enc = REnc.Binary });
    }

    static long rb_str_new_cstr(long p)
    {
        var text = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)p);
        return ToC(new RString([.. text, 0], text.Length));
    }

    public static long rb_str_resize(long v, c_long n)
    {
        if (n < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var s = Writable(String(v));
        if (RT.Threads || n != s.L)
            Resize(v, s, StringSize(n), 0);
        return v;
    }

    /// <summary>C has written there, in the room that it asked for before.</summary>
    public static void rb_str_set_len(long v, c_long n)
    {
        var s = Writable(String(v));
        int room = RT.Threads ? SeenString.Of(v, s).Capacity : s.B.Length;
        if (n < 0 || n > room)
            Environment.FailFast($"[BUG] probable buffer overflow: {n} for {room}");
        if (RT.Threads)
            SeenString.Of(v, s).Written((int)n);
        else
            Resize(v, s, (int)n, 0);
    }

    public static void rb_str_modify_expand(long v, c_long more)
    {
        if (more < 0)
            throw Err(CArgumentError, "negative expanding string size");
        var s = Writable(String(v));
        if (more >= long.MaxValue - s.L)
            throw Err(CArgumentError, "string size too big");
        Resize(v, s, -1, StringSize(s.L + more) - s.L);
    }

    /// <summary>How many bytes C can write before it has to ask for more.</summary>
    public static long rb_str_capacity(long v)
    {
        var s = String(v);
        return Math.Max(s.L, (RT.Threads ? SeenString.Of(v, s).Capacity : s.B.Length) - 1); // without the zero
    }

    /// <summary>Writes the zero after the bytes again, as long as a character, also if the String is frozen.</summary>
    public static void boule_str_terminate(long v) => Resize(v, String(v), (int)boule_str_len(v), -1);

    static void Resize(long v, RString s, int n, int room)
    {
        byte[] none = null;
        int length = 0;
        if (RT.Threads)
            SeenString.Of(v, s).Resize(n, room);
        else
            s.GoOnInC(ref none, ref length, n, room);
    }

    static void Append(long v, RString s, ReadOnlySpan<byte> more)
    {
        if (RT.Threads)
            SeenString.Of(v, s).Append(more);
        else
            s.Append(s.L + more.Length > s.B.Length ? more.ToArray() : more); // it can be a part of itself, which then moves
    }

    public static long rb_str_replace(long v, long other) => Invoke(v, "replace", other);

    /// <summary>With bytes instead of characters.</summary>
    public static long rb_str_subseq(long v, c_long at, c_long n)
    {
        var s = String(v).Settled;
        return ToC(new RString([.. s.Sp.Slice(checked((int)at), checked((int)n)), 0], (int)n) { Enc = s.Enc });
    }

    public static long rb_str_substr(long v, c_long at, c_long n) => Invoke(v, "[]", ToC(at), ToC(n));

    /// <summary>With a string, or the number of a character.</summary>
    public static long rb_str_concat(long v, long more) => Invoke(v, "<<", more);

    public static long rb_str_buf_append(long v, long more) => rb_str_append(v, more);

    public static long rb_str_append(long v, long more)
    {
        rb_string_value((long)&more);
        return rb_str_concat(v, more);
    }

    /// <summary>An empty one, so to say: only zeros.</summary>
    public static long rb_str_tmp_new(c_long n) => rb_str_new(0, n);

    public static long rb_str_new_shared(long v) => rb_str_dup(v);

    /// <summary>The number of characters.</summary>
    public static c_long boule_enc_strlen(long p, c_long n, int i) =>
        new RString(new ReadOnlySpan<byte>((byte*)p, checked((int)n)).ToArray()) { Enc = Encodings.At(i) }.Chars();

    public static long rb_str_freeze(long v) => rb_obj_freeze(v);

    public static long rb_to_symbol(long v)
    {
        var o = ToRuby(v);
        if (o.O is RSymbol)
            return v;
        using (new Outside()) // an error has what inspect says
            o = RSymbol.Get(Str(o));
        return ToC(o);
    }

    public static long rb_to_id(long v) => rb_sym2id(rb_to_symbol(v));

    public static long rb_str_equal(long a, long b) => Invoke(a, "==", b);

    public static long rb_str_intern(long v) => ToC(SymOf(String(v)));

    /// <summary>The same object as String#-@ returns.</summary>
    public static long rb_str_to_interned_str(long v) => ToC(Intern((RString)ToRuby(rb_str_new_frozen(v)).O));

    /// <summary>-1 for none.</summary>
    public static int boule_default_encoding(int inside) => (inside != 0 ? DefaultInternal : DefaultExternal) is { } e ? Encodings.IndexOf(e) : -1;

    /// <summary>For rb_str_conv_enc: the String itself if it needs no conversion or cannot be converted.</summary>
    public static long boule_str_convert(long v, int from, int to)
    {
        var (s, source, target) = (String(v), Encodings.At(from), Encodings.At(to));
        if (source == target)
            return v;
        var copy = new RString([.. s.Sp, 0], s.L) { Enc = source };
        if (target == REnc.Binary || target.AsciiCompatible && copy.Ascii)
        {
            if (s.Enc == target)
                return v;
            copy.Enc = target;
            return ToC(copy);
        }
        try
        {
            using (new Outside())
                copy = (RString)Send(copy, "encode", target).O;
        }
        catch (RubyError e) when (e.Exc.Class.Is((RClass)CObject.K["EncodingError"].O))
        {
            return v;
        }
        return ToC(copy);
    }

    public static long rb_str_split(long v, long separator) => Invoke(v, "split", ToC(new RString(Text(separator))));

    public static long rb_str_encode(long v, long to, int flags, long options)
    {
        const int invalidReplace = 2,
            undefReplace = 0x20;
        if ((flags & ~(invalidReplace | undefReplace)) != 0)
            throw Err(CNotImpl, $"rb_str_encode with the flags 0x{flags:x}");
        var all = new RHash { IsKw = true };
        if ((flags & invalidReplace) != 0)
            all.Set(RSymbol.Get("invalid"), RSymbol.Get("replace"));
        if ((flags & undefReplace) != 0)
            all.Set(RSymbol.Get("undef"), RSymbol.Get("replace"));
        if (options != Qnil)
        {
            var given = Hash(options);
            using (new Outside())
                foreach (var (k, x) in given.Items())
                    all.Set(k, x);
        }
        var (s, e) = (String(v), ToRuby(to));
        Value made;
        using (new Outside())
            made = Send(s, "encode", all.Count > 0 ? [e, all] : [e]);
        return ToC(made);
    }

    public static long rb_str_dup(long v)
    {
        var s = String(v).Settled;
        return ToC(new RString([.. s.Sp, 0], s.L) { Class = s.Class.Real(), Enc = s.Enc });
    }

    /// <summary>A copy of the class String.</summary>
    public static long rb_str_resurrect(long v)
    {
        var s = String(v).Settled;
        return ToC(new RString([.. s.Sp, 0], s.L) { Enc = s.Enc });
    }

    /// <summary>Takes bytes away at the start.</summary>
    public static long rb_str_drop_bytes(long v, c_long n)
    {
        var s = Writable(String(v));
        var rest = s.Sp[(int)Math.Clamp(n, 0, s.L)..].ToArray();
        Resize(v, s, 0, 0);
        Append(v, s, rest);
        return v;
    }

    /// <summary>Nobody may change it until rb_str_unlocktmp, as C works with its bytes.</summary>
    public static long rb_str_locktmp(long v)
    {
        var s = String(v);
        if (s.Locked)
            throw Err(CRuntimeError, "temporal locking already locked string");
        if (s.Frozen)
            Writable(s);
        s.Lock();
        return v;
    }

    public static long rb_str_unlocktmp(long v)
    {
        var s = String(v);
        if (s.Locked)
            s.Unlock();
        else if (s.Frozen)
            Writable(s);
        else
            throw Err(CRuntimeError, "temporal unlocking already unlocked string");
        return v;
    }

    /// <summary>nil stays nil: bcrypt counts on it.</summary>
    public static long rb_str_new_frozen(long v)
    {
        if (!IsObject(v) || ToRuby(v).O is not RString { Frozen: false })
            return v;
        long copy = rb_str_dup(v);
        return rb_obj_freeze(copy);
    }

    /// <summary>For FilePathValue: a frozen String without zeros, from what may have to_path or to_str.</summary>
    public static long rb_get_path(long v)
    {
        var given = ToRuby(v);
        RString path;
        using (new Outside())
            path = PathArgument(given);
        return rb_str_new_frozen(ToC(path));
    }

    /// <summary>The path as the functions of the system want it: only macOS and Windows care.</summary>
    public static long rb_str_encode_ospath(long v)
    {
        var s = String(v);
        return OperatingSystem.IsLinux() || s.Enc == REnc.Binary ? v : boule_str_convert(v, Encodings.IndexOf(s.Enc), Encodings.IndexOf(REnc.Utf8));
    }

    public static int rb_filesystem_encindex() => Encodings.IndexOf(FileNameEncoding);

    public static int rb_locale_encindex() => Encodings.IndexOf(LocaleEncoding);

    public static long rb_str_inspect(long v)
    {
        var s = String(v);
        using (new Outside())
            s = InspectStr(s);
        return ToC(s);
    }

    /// <summary>With the class and encoding of another String.</summary>
    public static long rb_str_new_with_class(long like, long p, c_long n)
    {
        var s = String(like);
        return ToC(new RString([.. Bytes(p, n), 0], checked((int)n)) { Class = s.Class.Real(), Enc = s.Enc });
    }

    public static long rb_string_value(long v)
    {
        if (IsObject(*(long*)v) && Peek(*(long*)v) is RString)
            return *(long*)v;
        var o = ToRuby(*(long*)v);
        RString s;
        using (new Outside())
            s = ToStrItself(o);
        return *(long*)v = ToC(s);
    }

    public static long rb_string_value_ptr(long v) => boule_str_ptr(rb_string_value(v));

    public static long rb_str_cat(long v, long p, c_long n)
    {
        if (n < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var s = Writable(String(v));
        var more = new ReadOnlySpan<byte>((byte*)p, checked((int)n));
        Append(v, s, more);
        return v;
    }

    /// <summary>
    /// For rb_sprintf: a String goes into one that has only ASCII so far, or that has the same encoding. The result takes the encoding of what is not ASCII.
    /// </summary>
    /// <param name="width">The least number of bytes, negative if the spaces go after it.</param>
    /// <param name="most">The largest number of bytes, or -1.</param>
    public static void boule_str_add(long v, long added, c_long width, c_long most)
    {
        var (s, t) = (String(v), String(added).Settled);
        if (s.Enc != t.Enc && t.Sp.ContainsAnyExceptInRange((byte)0, (byte)127) && !s.Sp.ContainsAnyExceptInRange((byte)0, (byte)127))
        {
            s.Relabel(t.Enc);
            Handles.Refresh((byte*)v);
        }
        var bytes = t.Sp[..(most < 0 ? t.L : (int)Math.Min(t.L, most))].ToArray();
        var spaces = new byte[Math.Max(0, Math.Abs(width) - bytes.Length)];
        spaces.AsSpan().Fill((byte)' ');
        if (width > 0)
            Append(v, s, spaces);
        Append(v, s, bytes);
        if (width < 0)
            Append(v, s, spaces);
    }

    /// <summary>C is about to write into it.</summary>
    public static void rb_str_modify(long v) => Writable(String(v)).Touch();

    /// <summary>C says that the bytes have changed, or is about to change them.</summary>
    public static void boule_str_changed(long v)
    {
        if (ToRuby(v).O is RString s)
            s.Touch();
    }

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
            RSymbol s => Encodings.IndexOf(SymStr(s).Enc),
            RRegexp r => Encodings.IndexOf(r.Enc),
            REnc e => Encodings.IndexOf(e),
            _ => -1,
        };

    public static long rb_enc_associate_index(long v, int i) => Associate(v, i, false);

    /// <summary>Leaves the bytes after the end alone.</summary>
    public static void rb_enc_set_index(long v, int i) => Associate(v, i, true);

    static long Associate(long v, int i, bool onlyLabel)
    {
        var o = ToRuby(v).O;
        if (o is RSymbol or RRegexp { Frozen: true })
            rb_error_frozen_object(v);
        if (o is RRegexp regexp)
            regexp.Enc = Encodings.At(i);
        else if (o is not RString)
            throw Err(CArgumentError, "cannot set encoding on non-encoding capable object");
        if (o is not RString)
            return v;
        Writable(String(v)).Relabel(Encodings.At(i), onlyLabel);
        Handles.Refresh((byte*)v);
        return v;
    }

    /// <summary>The Encoding object.</summary>
    public static long boule_encoding(int i) => ToC(Encodings.At(i));

    /// <summary>A new String with both. Does not call +, which a subclass may have made with this function.</summary>
    public static long rb_str_plus(long v, long more) => ToC(RString.Sum(String(v), String(rb_string_value((long)&more))));

    /// <summary>The number of an encoding with this name, or -1.</summary>
    public static int rb_enc_find_index(long name) => REnc.Find(Text(name)) is { } e ? Encodings.IndexOf(e) : -1;

    public static int rb_to_encoding_index(long v)
    {
        var e = ToRuby(v);
        if (e.O is not REnc)
            using (new Outside())
                e = ToStr(e);
        return e.O is REnc known ? Encodings.IndexOf(known) : REnc.Find(((RString)e.O).ToString()) is { } found ? Encodings.IndexOf(found) : -1;
    }

    /// <summary>ASCII only, valid or broken, with the numbers of CRuby.</summary>
    public static int rb_enc_str_coderange(long v)
    {
        var s = String(v).Settled;
        return s.Ascii ? 1 << 20 : s.Valid ? 2 << 20 : 3 << 20;
    }

    public static int rb_enc_str_asciionly_p(long v) => String(v).Settled.Ascii ? 1 : 0;

    /// <summary>The least and the largest number of bytes that a character has.</summary>
    public static int boule_enc_lengths(int i)
    {
        var e = Encodings.At(i);
        return e.MinLength << 8 | e.MaxLength;
    }

    // ---- arrays

    public static c_long boule_ary_len(long v) => Array(v).Count;

    public static long boule_ary_ptr(long v)
    {
        return (long)CallFrame.Current.ElementsOf(Array(v));
    }

    public static long rb_ary_new_capa(c_long n) =>
        n is >= 0 and <= long.MaxValue / 8 ? ToC(new RArray()) : throw Err(CArgumentError, n < 0 ? "negative array size (or size too big)" : "array size too big");

    public static long rb_ary_new_from_values(c_long n, long values) => ToC(new RArray(ToRuby(checked((int)n), (long*)values)));

    public static long rb_ary_entry(long a, c_long i) => ToC(Array(a).Get(i));

    public static void rb_ary_store(long a, c_long i, long v) => Writable(Array(a)).Set(i, ToRuby(v));

    public static long rb_assoc_new(long a, long b) => ToC(new RArray(new[] { ToRuby(a), ToRuby(b) }));

    public static long rb_ary_delete_at(long a, c_long i) => Invoke(a, "delete_at", ToC(i));

    public static long rb_ary_dup(long a) => ToC(new RArray(Array(a).ToArray()));

    public static long rb_ary_push(long a, long v)
    {
        Writable(Array(a)).Push(ToRuby(v));
        return a;
    }

    public static long rb_ary_pop(long a) => Writable(Array(a)).TryPop(out var v) ? ToC(v) : Qnil;

    public static long rb_ary_shift(long a) => Writable(Array(a)).TryRemoveAt(0, out var v) ? ToC(v) : Qnil;

    public static long rb_ary_unshift(long a, long v)
    {
        Writable(Array(a)).Insert(0, [ToRuby(v)]);
        return a;
    }

    public static long rb_ary_cat(long a, long values, c_long n)
    {
        Writable(Array(a)).Push(ToRuby(checked((int)n), (long*)values));
        return a;
    }

    public static long rb_ary_clear(long a)
    {
        Writable(Array(a)).Replace([]);
        return a;
    }

    public static long rb_ary_replace(long a, long by)
    {
        Writable(Array(a));
        var given = ToRuby(by);
        RArray all;
        using (new Outside())
            all = ToAry(given);
        if (all != Array(a))
            Writable(Array(a)).Replace(all.ToArray());
        return a;
    }

    public static long rb_ary_reverse(long a)
    {
        Writable(Array(a)).Reverse();
        return a;
    }

    /// <summary>New elements are nil.</summary>
    public static long rb_ary_resize(long v, c_long n)
    {
        var a = Writable(Array(v));
        if (n > long.MaxValue / 8)
            throw Err(CIndexError, $"index {n} too big");
        if (n > a.Count)
            a.Set(n - 1, Nil);
        else if (n < a.Count)
            a.Cut(n, a.Count - n);
        return v;
    }

    public static long rb_ary_subseq(long v, c_long at, c_long n)
    {
        var a = Array(v);
        return at < 0 || n < 0 || at > a.Count ? Qnil : ToC(new RArray(a.Part(at, n)));
    }

    public static long rb_ary_includes(long a, long item) => Invoke(a, "include?", item);

    public static long rb_ary_join(long a, long separator) => Invoke(a, "join", separator);

    // ---- hashes

    static RHash Hash(long v) => To<RHash>(v, "Hash");

    public static long rb_hash_new() => ToC(new RHash());

    public static long rb_hash_new_capa(c_long n) => n < 0 ? throw Err(CRuntimeError, "st_table too big") : rb_hash_new();

    public static long rb_hash_size(long h) => ToC(Hash(h).Count);

    public static long rb_hash_set_ifnone(long h, long v)
    {
        Invoke(h, "default=", v);
        return h;
    }

    public static long rb_hash_size_num(long h) => Hash(h).Count;

    public static long rb_hash_clear(long h) => Invoke(h, "clear");

    public static long rb_hash_dup(long h) => Invoke(h, "dup");

    public static long rb_hash_freeze(long h) => rb_obj_freeze(h);

    public static long rb_hash_lookup(long h, long k) => rb_hash_lookup2(h, k, Qnil);

    /// <summary>Without the default of the Hash.</summary>
    public static long rb_hash_lookup2(long h, long k, long otherwise)
    {
        var (hash, key) = (Hash(h), ToRuby(k));
        bool found;
        Value v;
        using (new Outside())
            found = hash.Try(key, out v);
        return found ? ToC(v) : otherwise;
    }

    public static long rb_hash_delete(long h, long k)
    {
        var (hash, key) = (Writable(Hash(h)), ToRuby(k));
        Value v;
        using (new Outside())
            v = hash.Del(key);
        return ToC(v);
    }

    public static void rb_hash_bulk_insert(c_long n, long all, long h)
    {
        var a = (long*)all;
        for (long i = 0; i < n; i += 2)
            rb_hash_aset(h, a[i], a[i + 1]);
    }

    public static void rb_hash_foreach(long h, long function, long more)
    {
        const int stop = 1,
            delete = 2;
        var hash = Hash(h);
        hash.BeginIteration();
        try
        {
            for (int i = -1; (i = hash.NextIndex(i)) >= 0; )
            {
                int next = Running.Call((nint)function, ToC(hash.KeyAt(i)), ToC(hash.ValueAt(i)), more);
                if (next == stop)
                    break;
                if (next == delete)
                    Writable(hash).DelAt(i);
            }
        }
        finally
        {
            hash.EndIteration();
        }
    }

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
