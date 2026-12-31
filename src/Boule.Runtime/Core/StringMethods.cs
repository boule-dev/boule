using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Characters = Boule.Loupe.CSet;

namespace Boule.Runtime;

/// <summary>String methods that take no block. The others are in prelude.rb.</summary>
public static partial class RT
{
    /// <summary>The receiver of a method that reads it: see <see cref="RString.Settled"/>. Do not return it.</summary>
    static RString S(Value v) => ((RString)v.O).Settled;

    /// <summary>S for a method that needs the number of characters.</summary>
    static RString Counted(Value v) => ((RString)v.O).Counted;

    /// <summary>The receiver of a method that changes it.</summary>
    static RString Mut(Value v)
    {
        if (v.O.Frozen)
            Fz(v.O);
        return (RString)v.O;
    }

    /// <summary>Strings among the arguments as they are now, and whether nothing that is left could run Ruby code.</summary>
    static bool Settle(Value[] a)
    {
        if (!Threads)
            return true;
        bool plain = true;
        for (int i = 0; i < a.Length; i++)
            if (a[i].O is RString s)
                a[i] = s.Settled;
            else
                plain &= RShared.IsPlain(a[i]);
        return plain;
    }

    /// <summary>Defines name and name!. The function returns null when nothing changes.</summary>
    static void Bang(RClass c, string name, int min, int max, Func<RString, Value[], RString> f)
    {
        DA(c, name, min, max, (s, b, a) => S(s) is var str ? f(str, a) ?? str.Copy() : null);
        DA(c, name + "!", min, max, (s, b, a) =>
        {
            var str = Mut(s);
            return (RT.Threads ? Shared(str, f, [.. a]) : str.TakeFrom(f(str, a))) ? s : Nil;
        });

        static bool Shared(RString str, Func<RString, Value[], RString> f, Value[] a) => str.Update(str => f(str, a), Settle(a));
    }

    /// <summary>Appends, settling on a common encoding.</summary>
    public static void StrAppend(RString s, RString t) => s.Append(t);

    static RString Concat(params ReadOnlySpan<RString> parts)
    {
        var r = parts[0].Copy();
        foreach (var p in parts[1..])
            r.With(p);
        return r;
    }

    internal static bool StrEq(RString a, RString b) => RString.Same(a, b);

    /// <summary>S and ToStr, at the same moment.</summary>
    static (RString, RString) Together(Value s, Value t) => RString.Together((RString)s.O, ToStrItself(t));

    static void StrB()
    {
        var c = CString;
        DA(c, "initialize", 0, -1, (s, b, a) =>
        {
            if (a.Length == 0)
                return s;
            var str = Mut(s);
            var opt = Options(ref a);
            if (a.Length > 1)
                throw ArgErr(a.Length, "0..1");
            if (a.Length == 1)
                str.Set(ToStr(a[0]));
            else if (str.L == 0 && opt == null)
                str.Relabel(REnc.Binary);
            if (opt != null && opt.Try(RSymbol.Get("encoding"), out var e) && !e.IsNil)
                str.Relabel(ToEnc(e));
            else if (a.Length == 0 && opt != null && opt.Try(RSymbol.Get("capacity"), out _))
                str.Relabel(REnc.Binary);
            return s;
        });
        F1 replace = (s, a) =>
        {
            var str = Mut(s);
            var o = ToStrItself(a);
            if (o != str)
                str.Set(o);
            return s;
        };
        D1(c, "replace", replace);
        D1(c, "initialize_copy", replace);
        D1(Sing(c), "try_convert", (s, a) => TryConvert<RString>(a, "to_str", "String") ?? Nil);

        // ---- comparing
        F1 eq = (s, a) =>
            a.O is RString o
                ? StrEq((RString)s.O, o)
                : a.O is RObject && Responds(a, "to_str") && Truthy(Send(a, "==", s));
        D1(c, "==", eq);
        D1(c, "===", eq);
        D1(c, "eql?", (s, a) => a.O is RString o && StrEq((RString)s.O, o));
        D0(c, "hash", s => (long)BuiltinHash(s));
        D1(c, "<=>", (s, a) =>
        {
            if (a.O is RString)
                return (long)CmpStrings((RString)s.O, (RString)a.O);
            if (TryStrItself(a) is { } text)
                return Cmp(s, text);
            return Guarded(s.O, a.O, 4, Nil, () => Send(a, "<=>", s)) is { IsNil: false } r ? -(long)SortResult(r, s, a) : Nil;
        });
        D1(c, "casecmp", (s, a) =>
        {
            if (TryStrItself(a) is not { } other)
                return Nil;
            var (str, o) = Together(s, other);
            return REnc.Compatible(str, o) == null ? Nil : (long)Math.Sign(AsciiCase(str, false).Sp.SequenceCompareTo(AsciiCase(o, false).Sp));
        });
        D1(c, "casecmp?", (s, a) =>
        {
            if (TryStrItself(a) is not { } other)
                return Nil;
            var (str, o) = Together(s, other);
            return REnc.Compatible(str, o) == null ? Nil : ChangeCase(str, Case.Fold, []).Sp.SequenceEqual(ChangeCase(o, Case.Fold, []).Sp);
        });

        // ---- building
        D1(c, "+", (s, a) => RString.Sum((RString)s.O, ToStrItself(a)));
        D1(c, "*", (s, a) =>
        {
            long n = ToLong(a);
            if (n < 0)
                throw Err(CArgumentError, "negative argument");
            var str = S(s);
            if (n * (double)str.L > int.MaxValue - 100)
                throw Err(CArgumentError, "argument too big");
            var r = GC.AllocateUninitializedArray<byte>((int)(str.L * n));
            Repeat(str.Sp, r.AsSpan());
            return str.New(r);
        });
        D1(c, "%", (s, a) =>
            Format.Run(
                S(s),
                a.O is RArray l ? l.ToArray()
                    : TryAry(a) is { } l2 ? l2.ToArray()
                    : [a]
            )
        );
        F1 push = (s, a) =>
        {
            var str = Mut(s);
            if (a.O == null && str.TryAppendByte(a.N))
                return s;
            if (a.O is RString text)
                str.Append(text);
            else if (IsI(a))
            {
                var code = BI(a);
                if (code < 0 || code > uint.MaxValue)
                    throw Err(
                        CRangeError,
                        code <= long.MaxValue ? $"{code} out of char range" : "bignum out of char range"
                    );
                if (code > 255 && (str.Enc == REnc.Binary || str.Enc == REnc.Ascii))
                    throw Err(CRangeError, $"{code} out of char range");
                if (str.Enc == REnc.Ascii && code >= 128 && code < 256)
                    str.Relabel(REnc.Binary);
                str.Append(CharFor((long)code, str.Enc));
            }
            else
                StrAppend(str, ToStr(a));
            return s;
        };
        D1(c, "<<", push);
        // one after the other in a new String of this one's encoding
        RString Joined(RString str, Value[] parts)
        {
            var all = new RString([]) { Enc = str.Enc };
            foreach (var x in parts)
                push(all, x);
            return all;
        }
        DA(c, "concat", 0, -1, (s, b, a) =>
        {
            var str = Mut(s);
            if (a.Length == 1)
                return push(s, a[0]);
            // together, so that no other thread adds something in between
            str.Append(Joined(str, a));
            return s;
        });
        DA(c, "append_as_bytes", 0, -1, (s, b, a) =>
        {
            var str = Mut(s);
            foreach (var x in a)
                if (!IsI(x) && x.O is not RString)
                    throw Err(
                        CTypeError,
                        $"wrong argument type {Named(x)} (expected String or Integer)"
                    );
            if (a.Length == 1 && a[0].O is RString only)
                str.Append(only.Sp);
            else
                str.Append(a.SelectMany(x => x.O is RString t ? t.Sp.ToArray() : [(byte)(BI(x) & 0xFF)]).ToArray());
            return s;
        });
        DA(c, "prepend", 0, -1, (s, b, a) =>
        {
            var str = Mut(s);
            if (a.Length == 0)
                return s;
            var before = a.Length == 1 ? ToStr(a[0]) : Joined(str, Array.ConvertAll(a, x => (Value)ToStr(x)));
            str.UpdatePart(str => (0, 0, before));
            return s;
        });
        DA(c, "insert", 2, 2, (s, b, a) =>
        {
            var str = Mut(s);
            long i = ToLong(a[0]);
            var t = ToStr(a[1]);
            str.UpdatePart(str =>
            {
                int n = str.Chars();
                if (i > n || i < -n - 1)
                    throw Err(CIndexError, $"index {(i < 0 ? i + 1 : i)} out of string");
                return (str.ByteOff((int)(i < 0 ? i + n + 1 : i)), 0, t);
            });
            return s;
        });
        D0(c, "clear", s =>
        {
            Mut(s).Set([]);
            return s;
        });

        // ---- size and content
        F0 length = s => (long)((RString)s.O).Chars();
        D0(c, "length", length);
        D0(c, "size", length);
        D0(c, "bytesize", s => (long)((RString)s.O).L);
        D0(c, "empty?", s => ((RString)s.O).L == 0);
        D0(c, "ascii_only?", s => ((RString)s.O).Ascii);
        D0(c, "valid_encoding?", s => ((RString)s.O).Valid);
        D0(c, "to_s", s => s.O.Class.Real() == CString ? s : S(s).Copy());
        D0(c, "to_str", s => s.O.Class.Real() == CString ? s : S(s).Copy());
        D0(c, "inspect", s => InspectStr(S(s)));
        D0(c, "dump", s => Dump(S(s)));
        D0(c, "undump", s => Undump(S(s)));
        foreach (var n in new[] { "to_sym", "intern" })
            D0(c, n, s => ToSymbol(S(s)));
        D0(c, "+@", s => ((RString)s.O).IsFrozen || ((RString)s.O).IsUntouchedLiteral ? S(s).Copy() : s);
        foreach (var n in new[] { "-@", "dedup" })
            D0(c, n, Interned(s =>
            {
                if (((RString)s.O).IsFrozen)
                    return s;
                var r = S(s).Copy();
                r.Frozen = true;
                return r;
            }), nameof(Interned));
        D0(c, "b", s => new RString(S(s).Sp.ToArray()) { Enc = REnc.Binary });
        D0(c, "__bytes", s => new RArray(S(s).Sp.ToArray().Select(x => (Value)(long)x).ToArray()));
        D0(c, "__chars", s => new RArray(EachChar(S(s)).ToArray()));
        D0(c, "__codes", s => new RArray(Codes(S(s), S(s).Enc.Kind == REnc.Shape8.Single, 0).Select(x => (Value)x).ToArray()));
        D0(c, "__graphemes", s => new RArray(Graphemes(S(s)).ToArray()));
        D0(c, "ord", s =>
            S(s) is { L: > 0 } str ? Codes(str).First() : throw Err(CArgumentError, "empty string")
        );
        D0(c, "chr", s => S(s) is { L: > 0 } str ? str.Sub(0, str.CharLen(0)) : S(s).Copy());
        DA(c, "sum", 0, 1, (s, b, a) =>
        {
            long bits = a.Length > 0 ? ToLong(a[0]) : 16;
            BigInteger t = 0;
            foreach (var x in S(s).Sp)
                t += x;
            return Big(bits <= 0 ? t : t & ((BigInteger.One << (int)bits) - 1));
        });

        // ---- encodings
        D0(c, "encoding", s => ((RString)s.O).Enc);
        D1(c, "force_encoding", (s, a) =>
        {
            // as in CRuby, "internal" is binary as long as there is no default_internal
            var e = DefaultInternal == null && a.O is RString && EncodingName(a) == "internal" ? REnc.Binary : ToEnc(a);
            var str = Mut(s);
            str.Relabel(e);
            return s;
        });
        DA(c, "encode", 0, -1, (s, b, a) => EncodeStr(S(s), a, (RString)s.O));
        ((BiA)c.M["encode"]).wantsHash = true;
        DA(c, "encode!", 0, -1, (s, b, a) =>
        {
            var str = Mut(s);
            var mine = str;
            str.Update(str => EncodeStr(str, a, mine), false);
            return s;
        });
        ((BiA)c.M["encode!"]).wantsHash = true;
        DA(c, "unicode_normalize", 0, 1, (s, b, a) => S(s) is var str && Normalize(str, a) is var r && r != str ? r : s);
        DA(c, "unicode_normalize!", 0, 1, (s, b, a) =>
        {
            Normalizable(S(s), a, out _); // complains first about the arguments
            Mut(s).Update(str => Normalize(str, a) is var r && r != str ? r : null);
            return s;
        });
        DA(c, "unicode_normalized?", 0, 1, (s, b, a) =>
            Normalizable(S(s), a, out var form) is not { } u || Normalizer.IsNormalized(u.Sp, form)
        );

        // ---- bytes
        D1(c, "getbyte", (s, a) =>
        {
            return ((RString)s.O).ByteAt(ToLong(a)) is var x and >= 0 ? (long)x : Nil;
        });
        DA(c, "setbyte", 2, 2, (s, b, a) =>
        {
            var str = Mut(s);
            long i = ToLong(a[0]);
            var v = ToInteger(a[1]);
            if (!str.SetByte(i, (byte)(BI(v) & 0xFF)))
                throw Err(CIndexError, $"index {i} out of string");
            return a[1];
        });
        DA(c, "byteslice", 1, 2, (s, b, a) =>
        {
            var str = (RString)s.O;
            if (a.Length == 1 && a[0].O is RRange r)
                return (RShared.IsPlain(r.A) && RShared.IsPlain(r.B) ? str : str.Settled).Glance(r, static (str, r) =>
                    RangeOf(r, str.L) is var (i, n) ? str.Sub(i, (int)Math.Min(str.L, (long)i + n)) : Nil);
            return str.Glance((At: ToLong(a[0]), Length: a.Length == 2 ? ToLong(a[1]) : 1, One: a.Length == 1), static (str, x) =>
            {
                var (i, n, one) = x;
                if (i < 0)
                    i += str.L;
                if (i < 0 || n < 0 || i > str.L || one && i >= str.L)
                    return Nil;
                return str.Sub((int)i, (int)Math.Min(str.L, i + n));
            });
        });
        DA(c, "bytesplice", 2, 5, (s, b, a) =>
        {
            var str = Mut(s);
            (int, int) At(RString t, Value x, Value? y)
            {
                long i,
                    n;
                if (y == null)
                {
                    if (x.O is not RRange r)
                        throw Err(CTypeError, $"wrong argument type {Named(x)} (expected Range)");
                    if (RangeOf(r, t.L) is not { } q)
                        throw Err(CRangeError, $"{Inspect(x)} out of range");
                    (i, n) = q;
                }
                else
                {
                    i = ToLong(x);
                    n = ToLong(y.Value);
                    if (n < 0)
                        throw Err(CIndexError, $"negative length {n}");
                    if (i < -t.L || i > t.L)
                        throw Err(CIndexError, $"index {i} out of string");
                    if (i < 0)
                        i += t.L;
                    n = Math.Min(n, t.L - i);
                }
                foreach (var p in new[] { i, i + n })
                    if (!t.OnBoundary((int)p))
                        throw Err(CIndexError, $"offset {p} does not land on character boundary");
                return ((int)i, (int)n);
            }
            if (
                a.Length == 4
                || a.Length == 2 && a[0].O is not RRange
                || a.Length == 3 && a[0].O is RRange && a[2].O is not RRange
            )
                throw a.Length == 4
                    ? ArgErr(4, "2, 3, or 5")
                    : Err(
                        CTypeError,
                        $"wrong argument type {Named(a[a.Length == 3 ? 2 : 0])} (expected Range)"
                    );
            a = [.. a];
            bool plain = Settle(a);
            str.UpdatePart(str =>
            {
                RString src;
                int from,
                    len,
                    sf = 0,
                    sl;
                if (a.Length == 2)
                {
                    src = ToStr(a[1]);
                    (from, len) = At(str, a[0], null);
                    sl = src.L;
                }
                else if (a.Length == 3 && a[0].O is RRange)
                {
                    src = ToStr(a[1]);
                    (from, len) = At(str, a[0], null);
                    (sf, sl) = At(src, a[2], null);
                }
                else
                {
                    src = ToStr(a[2]);
                    (from, len) = At(str, a[0], a[1]);
                    (sf, sl) = a.Length == 5 ? At(src, a[3], a[4]) : (0, src.L);
                }
                return (from, len, src.Sub(sf, sf + sl));
            }, plain);
            return s;
        });

        // ---- parts
        Def(c, "[]", new StringIndex());
        Also(c, "[]", "slice");
        UseMatchOfCaller(c, "[]", "slice");
        // slice!, except with a Regexp
        DA(c, "__cut", 1, 2, (s, b, a) =>
        {
            a = [.. a];
            RString part = null;
            Mut(s).UpdatePart(str =>
            {
                part = null;
                if (PartAt(str, a) is not var (from, to))
                    return null;
                part = str.Sub(from, to);
                return from == to ? null : (from, to - from, null);
            }, Settle(a));
            return part ?? Nil;
        });
        DA(c, "__aset", 2, 3, (s, b, a) =>
        {
            var str = Mut(s);
            var result = a[^1];
            a = [.. a];
            bool plain = Settle(a);
            // as in CRuby, to_str comes after all checks but that of a number that is too big
            if (result.O is not RString)
                Place(str.Settled, early: true);
            var t = ToStr(result);
            str.UpdatePart(
                str =>
                {
                    var (at, length) = Place(str);
                    return (at, length, t);
                },
                plain
            );
            return result;

            (int At, int Length) Place(RString str, bool early = false)
            {
                long i,
                    n = 1;
                int len = str.Chars();
                if (a.Length == 3)
                {
                    i = ToLong(a[0]);
                    n = ToLong(a[1]);
                    if (n < 0)
                        throw Err(CIndexError, $"negative length {n}");
                    if (i > len || i < -len)
                        return early ? default : throw Err(CIndexError, $"index {i} out of string");
                }
                else if (a[0].O is RString f)
                {
                    int at = str.Find(Joinable(str, a[0]), 0);
                    return at < 0 ? throw Err(CIndexError, "string not matched") : (at, f.L);
                }
                else if (a[0].O is RRange r)
                {
                    if (RangeOf(r, len) is not { } q)
                        throw Err(CRangeError, $"{Inspect(a[0])} out of range");
                    (i, n) = q;
                }
                else
                {
                    i = ToLong(a[0]);
                    if (i > len || i < -len)
                        return early ? default : throw Err(CIndexError, $"index {i} out of string");
                }
                if (i < 0)
                    i += len;
                int from = str.ByteOff((int)i),
                    to = str.ByteOff((int)Math.Min(i + n, len));
                return (from, to - from);
            }
        });
        D1(c, "include?", (s, a) =>
        {
            var (str, t) = Together(s, a);
            REnc.Need(str, t);
            return str.Find(t, 0) >= 0;
        });
        Def(c, "start_with?", new StartWith());
        UseMatchOfCaller(c, "start_with?");
        DA(c, "end_with?", 0, -1, (s, b, a) =>
        {
            foreach (var x in a)
                if (((RString)s.O).Glance(ToStr(x), static (str, t) =>
                    {
                        REnc.Need(str, t);
                        return str.Sp.EndsWith(t.Sp) && str.OnBoundary(str.L - t.L);
                    }))
                    return true;
            return false;
        });
        DA(c, "__index", 1, 2, (s, b, a) =>
            ((RString)s.O).Glance((Text: ToStr(a[0]), From: a.Length > 1 ? ToLong(a[1]) : 0), static (str, x) =>
            {
                var (t, i) = x;
                REnc.Need(str, t);
                int len = str.Chars();
                if (i < 0)
                    i += len;
                if (i < 0 || i > len)
                    return Nil;
                int at = str.Find(t, str.ByteOff((int)i));
                return at < 0 ? Nil : (long)str.CharIndex(at);
            }));
        DA(c, "__rindex", 1, 2, (s, b, a) =>
        {
            var str = Counted(s);
            var t = Joinable(str, a[0]);
            int len = str.Chars();
            long i = a.Length > 1 ? ToLong(a[1]) : len;
            if (i < 0)
                i += len;
            if (i < 0)
                return Nil;
            int at = str.FindLast(t, str.ByteOff((int)Math.Min(i, len)));
            return at < 0 ? Nil : (long)str.CharIndex(at);
        });
        DA(c, "__byteindex", 1, 2, (s, b, a) =>
        {
            var str = S(s);
            var t = Joinable(str, a[0]);
            long i = a.Length > 1 ? ToLong(a[1]) : 0;
            if (i < 0)
                i += str.L;
            if (i < 0 || i > str.L)
                return Nil;
            NeedBoundary(str, i);
            int at = str.Find(t, (int)i);
            return at < 0 ? Nil : (long)at;
        });
        DA(c, "__byterindex", 1, 2, (s, b, a) =>
        {
            var str = S(s);
            var t = Joinable(str, a[0]);
            long i = a.Length > 1 ? ToLong(a[1]) : str.L;
            if (i < 0)
                i += str.L;
            if (i < 0)
                return Nil;
            i = Math.Min(i, str.L);
            NeedBoundary(str, i);
            int at = str.FindLast(t, (int)i);
            return at < 0 ? Nil : (long)at;
        });
        DA(c, "__split", 2, 2, (s, b, a) =>
            new RArray(
                SplitStr(
                        S(s),
                        a[0],
                        ToLong(a[1]) is var lim && lim == (int)lim
                            ? lim
                            : throw Err(
                                CRangeError,
                                $"integer {lim} too {(lim > 0 ? "big" : "small")} to convert to 'int'"
                            )
                    )
                    .ToArray()
            )
        );
        DA(c, "__split_rx", 2, 2, (s, b, a) =>
            new RArray(SplitRx(S(s), (RRegexp)a[0].O, ToLong(a[1])).ToArray())
        );
        DA(c, "__lines", 0, -1, (s, b, a) =>
        {
            var opt = Options(ref a);
            if (a.Length > 1)
                throw ArgErr(a.Length, "0..1");
            var sep = a.Length > 0 ? a[0] : GvGet("$/");
            var chomp = Nil;
            if (opt != null)
                foreach (var (k, v) in opt.Items())
                    chomp = k.O == RSymbol.Get("chomp") ? v : throw Err(CArgumentError, $"unknown keyword: {Inspect(k)}");
            if (sep.IsNil)
                return new RArray([s]);
            var str = S(s);
            if (str.L == 0)
                return new RArray();
            var t = ToStr(sep);
            if (a.Length > 0)
                REnc.Need(str, t);
            return new RArray([.. t.L == 0 ? Paragraphs(str, Truthy(chomp)) : Lines(str, t, Truthy(chomp))]);
        });

        // ---- changing
        foreach (
            var (n, k) in new[]
            {
                ("upcase", Case.Up),
                ("downcase", Case.Down),
                ("swapcase", Case.Swap),
                ("capitalize", Case.Capital),
            }
        )
            Bang(c, n, 0, -1, (s, a) =>
            {
                var r = ChangeCase(s, k, a);
                return r.Sp.SequenceEqual(s.Sp) ? null : r;
            });
        Bang(c, "reverse", 0, 0, (s, a) =>
        {
            var r = new byte[s.L];
            int o = s.L;
            for (int i = 0; i < s.L; )
            {
                int n = s.CharLen(i);
                o -= n;
                s.B.AsSpan(i, n).CopyTo(r.AsSpan(o));
                i += n;
            }
            return s.New(r);
        });
        foreach (var n in new[] { "succ", "next" })
        {
            D0(c, n, s => Succ(S(s)) ?? S(s).Copy());
            D0(c, n + "!", s =>
            {
                Mut(s).Update(Succ);
                return s;
            });
        }
        foreach (
            var (n, l, r) in new[]
            {
                ("strip", true, true),
                ("lstrip", true, false),
                ("rstrip", false, true),
            }
        )
            Bang(c, n, 0, -1, (s, a) => Strip(s, a, l, r));
        Bang(c, "chomp", 0, 1, (s, a) =>
        {
            var sep = a.Length > 0 ? a[0] : GvGet("$/");
            if (sep.IsNil)
                return null;
            int n = ChompLen(s, a.Length > 0 ? ToStr(sep) : ToStr(sep));
            return n == s.L ? null : s.Sub(0, n);
        });
        Bang(c, "chop", 0, 0, (s, a) =>
        {
            if (s.L == 0)
                return null;
            int p = s.L - 1;
            if (s.Enc.Kind == REnc.Shape8.Utf8)
                // all bytes that only continue a character go with what is before them, even if they are too many
                while (p > 0 && (s.B[p] & 0xC0) == 0x80)
                    p--;
            else
                p = s.PrevChar(s.L);
            if (s.Enc.AsciiCompatible)
            {
                if (s.B[s.L - 1] == '\n' && s.L > 1 && s.B[s.L - 2] == '\r')
                    p--;
            }
            else if (p > 0 && s.Enc.Unicode && One(s, p) == '\n' && One(s, s.PrevChar(p)) == '\r')
                p = s.PrevChar(p);
            return s.Sub(0, p);
        });
        Bang(c, "delete_prefix", 1, 1, (s, a) =>
        {
            var t = Joinable(s, a[0]);
            return t.L > 0 && s.Sp.StartsWith(t.Sp) && s.OnBoundary(t.L) ? s.Sub(t.L, s.L) : null;
        });
        Bang(c, "delete_suffix", 1, 1, (s, a) =>
        {
            var t = Joinable(s, a[0]);
            return t.L > 0 && s.Sp.EndsWith(t.Sp) && s.OnBoundary(s.L - t.L)
                ? s.Sub(0, s.L - t.L)
                : null;
        });
        DA(c, "count", 1, -1, (s, b, a) =>
        {
            var str = S(s);
            var m = CharSet.Of(str, a);
            CheckCharacters(str);
            return (long)m.CountIn(str);
        });
        Bang(c, "delete", 1, -1, (s, a) =>
        {
            if (s.L == 0)
                return null; // whatever the characters are
            var m = CharSet.Of(s, a);
            CheckCharacters(s);
            return Squeeze(s, m, false);
        });
        Bang(c, "squeeze", 0, -1, (s, a) =>
        {
            var m = a.Length == 0 ? null : CharSet.Of(s, a);
            if (s.Enc.Kind != REnc.Shape8.Single)
                CheckCharacters(s);
            return Squeeze(s, m, true);
        });
        Bang(c, "tr", 2, 2, (s, a) => Tr(s, ToStr(a[0]), ToStr(a[1]), false));
        Bang(c, "tr_s", 2, 2, (s, a) => Tr(s, ToStr(a[0]), ToStr(a[1]), true));
        foreach (var (n, where) in new[] { ("ljust", 0), ("rjust", 1), ("center", 2) })
            DA(c, n, 1, 2, (s, b, a) =>
                Pad(S(s), ToLong(a[0]), a.Length > 1 ? ToStr(a[1]) : null, where)
            );
        DA(c, "__scrub", 1, 2, (s, b, a) => Scrub(S(s), a[0], b) ?? Nil);

        // ---- numbers
        DA(c, "to_i", 0, 1, (s, b, a) =>
        {
            long radix = a.Length > 0 ? ToLong(a[0]) : 10;
            if (radix < 0 || radix == 1 || radix > 36)
                throw Err(CArgumentError, $"invalid radix {radix}");
            return ParseInteger(NeedAscii(S(s)), (int)radix, false) ?? 0L;
        });
        D0(c, "hex", s => ParseInteger(NeedAscii(S(s)), 16, false) ?? 0L);
        D0(c, "oct", s => ParseInteger(NeedAscii(S(s)), -8, false) ?? 0L);
        D0(c, "to_f", s => ParseFloat(NeedAscii(S(s)), false) ?? 0.0);
        D0(c, "to_c", s => ParseComplex(NeedAscii(S(s)), false));
        D0(c, "__to_c", s => ParseComplex(NoNull(NeedAscii(S(s))), true));
        D1(c, "__check_encoding", (s, a) =>
        {
            REnc.Need(S(s), S(a));
            return s;
        });
        DA(c, "unpack", 1, 2, (s, b, a) => b == null ? Unpack1((RString)s.O, a, false) : Unpack(S(s), (RString)s.O, a, b, false));
        DA(c, "unpack1", 1, 2, (s, b, a) => Unpack1((RString)s.O, a));
        D1(c, "crypt", (s, a) =>
        {
            var salt = ToStr(a);
            var str = S(s);
            foreach (var t in new[] { str, salt })
                if (!t.Enc.AsciiCompatible)
                    throw Err(CArgumentError, $"wide char encoding: {t.Enc.Label}");
            NoNull(str);
            if (salt.L < 2 || salt.B[0] == 0 || salt.B[1] == 0)
                throw Err(CArgumentError, "salt too short (need >=2 bytes)");
            return new RString(UnixCrypt.Hash(str.Sp, salt.Sp)) { Enc = REnc.Binary };
        });
    }

    // ---- helpers

    [BuiltinFrame("String#[]")]
    sealed class StringIndex : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value at)
        {
            var str = (RString)s.O;
            if (at.O is RRange r)
                return RShared.IsPlain(r.A) && RShared.IsPlain(r.B) ? str.Glance(r, Part) : Part(str.Counted, r);
            if (at.O is RString t)
            {
                str = str.Settled;
                t = t.Settled;
                REnc.Need(str, t);
                return str.Find(t, 0) >= 0 ? t.Copy() : Nil;
            }
            if (at.O is RRegexp x)
                return RxMatch(x, str.Settled, 0) is { } m ? m.Grp(0) : Nil;
            long i = KeepingMatch(at, ToLong);
            return Threads ? str.Glance(i, One) : One(str, i);
        }

        static Value Part(RString str, RRange r) =>
            RangeOf(r, str.Chars()) is { } q ? SubChars(str, q.Start, q.Length) : Nil;

        static Value One(RString str, long i)
        {
            int len = str.Chars();
            if (i < 0)
                i += len;
            return i < 0 || i >= len ? Nil : SubChars(str, i, 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value at, Value n) =>
            at.O is not RRegexp x
                ? ((RString)s.O).Glance((KeepingMatch(at, ToLong), KeepingMatch(n, ToLong)), static (str, x) => SubChars(str, x.Item1, x.Item2))
            : RxMatch(x, S(s), 0) is { } m
                ? m.Grp(GIdx(m, n.O is RString or RSymbol ? n : ToLong(n)))
            : Nil;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) =>
            a.Length switch
            {
                1 => Call1(s, b, a[0]),
                2 => Call2(s, b, a[0], a[1]),
                _ => throw ArgErr(a.Length, "1..2"),
            };
    }

    [BuiltinFrame("String#start_with?")]
    sealed class StartWith : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value prefix)
        {
            if (prefix.O is not RRegexp x)
                return ((RString)s.O).Glance(KeepingMatch(prefix, ToStr), static (str, t) =>
                {
                    REnc.Need(str, t);
                    return str.Sp.StartsWith(t.Sp) && str.OnBoundary(t.L);
                });
            var m = MatchAt(x, S(s), 0, 0);
            lastM = m;
            return m != null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            foreach (var x in a)
                if (Truthy(Call1(s, b, x)))
                    return true;
            return false;
        }
    }

    static List<Value> SplitRx(RString s, RRegexp r, long lim)
    {
        var parts = new List<Value>();
        bool set = r.Source.L > 0 && !r.Source.Sp.SequenceEqual(" "u8); // CRuby does not search for these two
        if (s.L == 0)
        {
            if (set)
                lastM = null;
            return parts;
        }
        if (lim == 1)
        {
            parts.Add(s.Sub(0, s.L));
            return parts;
        }
        int from = 0,
            at = 0;
        long pieces = 1; // not counting the groups
        bool empty = false; // the last match was empty, and may cut after the next character
        while (at <= s.L && RxMatch(r, s, at, set) is { } m)
        {
            int start = m.G[0],
                end = m.G[1];
            if (start == end && start == at)
            {
                if (!empty)
                {
                    at += at == s.L ? 1 : s.CharLen(at);
                    empty = true;
                    continue;
                }
                parts.Add(s.Sub(from, at));
                from = at;
            }
            else
            {
                parts.Add(s.Sub(from, start));
                from = at = end;
            }
            empty = false;
            for (int g = 1; g <= r.X.NG; g++)
                if (m.Grp(g) is { IsNil: false } group)
                    parts.Add(group);
            if (++pieces == lim)
                break;
        }
        if (lim != 0 || s.L > from)
            parts.Add(s.Sub(from, s.L));
        while (lim == 0 && parts.Count > 0 && ((RString)parts[^1].O).L == 0)
            parts.RemoveAt(parts.Count - 1);
        return parts;
    }

    static RString Joinable(RString s, Value v)
    {
        var t = ToStr(v);
        if (!s.Fits(t))
            REnc.Need(s, t);
        return t;
    }

    static void NeedBoundary(RString s, long i)
    {
        if (!s.OnBoundary((int)i))
            throw Err(CIndexError, $"offset {i} does not land on character boundary");
    }

    static RString CharFor(long code, REnc e)
    {
        var b = e.Encode(code);
        if (b == null)
        {
            bool tooBig = e.Kind == REnc.Shape8.Table && !e.Unicode ? code >> 8 * e.MaxLength != 0 : e.Kind is REnc.Shape8.Utf8 or REnc.Shape8.Table && code > 0x10FFFF;
            throw Err(CRangeError, tooBig ? $"{code} out of char range" : $"invalid codepoint 0x{code:X} in {e.Name}");
        }
        return new RString(b) { Enc = e };
    }

    static Value SubChars(RString s, long i, long n) => PlaceOf(s, i, n) is var (from, to) ? s.Sub(from, to) : Nil;

    /// <summary>What str[*a] means, as byte positions, or null for nil. Not for a Regexp.</summary>
    static (int From, int To)? PartAt(RString str, Value[] a)
    {
        if (a.Length == 2)
            return PlaceOf(str, ToLong(a[0]), ToLong(a[1]));
        if (a[0].O is RRange r)
            return RangeOf(r, str.Chars()) is { } q ? PlaceOf(str, q.Start, q.Length) : null;
        if (a[0].O is RString)
        {
            var t = Joinable(str, a[0]);
            return str.Find(t, 0) is var at and >= 0 ? (at, at + t.L) : null;
        }
        long i = ToLong(a[0]);
        int len = str.Chars();
        return i < -len || i >= len ? null : PlaceOf(str, i, 1);
    }

    /// <summary>The byte positions of up to n characters from the i-th on, or null if it is outside.</summary>
    static (int From, int To)? PlaceOf(RString s, long i, long n)
    {
        int len = s.Chars();
        if (i < 0)
            i += len;
        if (n < 0 || i < 0 || i > len)
            return null;
        int from = s.ByteOff((int)i),
            to = from;
        if (s.OneByte)
            to = (int)Math.Min(s.L, from + n);
        else if (n >= len - i)
            to = s.L;
        else
            to = After(s, from, n);
        return (from, to);
    }

    /// <summary>
    /// Where the n characters that begin at a place end. A method of its own, because .NET would make the loop slower in one that has mostly run
    /// without it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int After(RString s, int at, long n)
    {
        while (n-- > 0 && at < s.L)
            at += s.CharLen(at);
        return at;
    }

    static IEnumerable<Value> EachChar(RString s)
    {
        for (int i = 0; i < s.L; )
        {
            int n = s.CharLen(i);
            yield return s.Sub(i, i + n);
            i += n;
        }
    }

    /// <summary>Character codes, unsigned. A broken character raises, or counts as 0x110000 + its byte when lenient.</summary>
    static IEnumerable<long> Codes(RString s, bool lenient = false, long broken = 0x110000)
    {
        for (int i = 0; i < s.L; )
        {
            int n = s.Enc.Len(s.B, i, s.L, out bool ok);
            if (!ok && !lenient)
                throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
            yield return ok ? s.Enc.Code(s.B, i, n) : broken + s.B[i];
            i += n;
        }
    }

    static void PutCode(RString s, List<byte> o, long code)
    {
        if (code < 0x80 && s.Enc.AsciiCompatible)
            o.Add((byte)code);
        else if (code >= 0x110000 && s.Enc.Unicode)
            o.Add((byte)(code - 0x110000));
        else
            o.AddRange(s.Enc.Encode(code) ?? [(byte)code]);
    }

    static IEnumerable<Value> Graphemes(RString s)
    {
        if (!s.Enc.Unicode || !s.Valid)
        {
            foreach (var c in EachChar(s))
                yield return c;
            yield break;
        }
        var u = s.Enc.Decode(s.Sp);
        for (var e = StringInfo.GetTextElementEnumerator(u); e.MoveNext(); )
            yield return s.New(s.Enc.FromUtf8(Encoding.UTF8.GetBytes((string)e.Current)));
    }

    static readonly bool[] space = Bytes("\0\t\n\v\f\r "u8);

    // split's idea of white space leaves out the null byte
    static readonly bool[] gap = Bytes("\t\n\v\f\r "u8);

    static bool[] Bytes(ReadOnlySpan<byte> these)
    {
        var r = new bool[256];
        foreach (byte b in these)
            r[b] = true;
        return r;
    }

    static void CheckCharacters(RString s)
    {
        if (!s.Valid)
            throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
    }

    static void CheckCharacter(RString s, int i)
    {
        s.Enc.Len(s.B, i, s.L, out bool ok);
        if (!ok)
            throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
    }

    static RString Strip(RString s, Value[] sets, bool left, bool right)
    {
        int i = 0,
            j = s.L;
        var set = sets.Length > 0 ? CharSet.Of(s, sets) : null;
        bool Drop(int p, int n) => set?.Has(One(s, p)) ?? s.Enc.Code(s.B, p, n) is < 256 and var x && space[x];
        bool bytes = set == null && s.Enc.AsciiCompatible; // white space is ASCII
        while (left && bytes && i < j && space[s.B[i]])
            i++;
        if (left && !(bytes && i < j && s.B[i] < 0x80))
            for (; i < j; i += s.CharLen(i))
            {
                if (s.Enc.Kind != REnc.Shape8.Single)
                    CheckCharacter(s, i);
                if (!Drop(i, s.CharLen(i)))
                    break;
            }
        if (right)
        {
            if (s.Enc.Dummy)
                throw Err(EncErr("CompatibilityError"), $"incompatible encoding with this operation: {s.Enc.Name}");
            if (!s.Valid)
                throw Err(EncErr("CompatibilityError"), $"invalid byte sequence in {s.Enc.Name}");
            if (bytes && s.Enc.Kind is (REnc.Shape8.Utf8 or REnc.Shape8.Single))
                while (j > i && space[s.B[j - 1]])
                    j--;
            else
                while (j > i && s.PrevChar(j) is var p && Drop(p, j - p))
                    j = p;
        }
        return i == 0 && j == s.L ? null : s.Sub(i, j);
    }

    static long One(RString s, int i) => One(s, i, out _);

    static long One(RString s, int i, out int n)
    {
        n = s.Enc.Len(s.B, i, s.L, out bool ok);
        return ok ? s.Enc.Code(s.B, i, n) : 0x110000 + s.B[i];
    }

    /// <summary>Length left after removing one trailing separator.</summary>
    static int ChompLen(RString s, RString sep)
    {
        if (s.L == 0)
            return 0;
        if (!s.Enc.AsciiCompatible)
        {
            int p = s.PrevChar(s.L);
            long Ch(int from, int to) => s.Enc.Code(s.B, from, to - from);
            if (sep.L == 1 && sep.B[0] == '\n')
            {
                long c = Ch(p, s.L);
                if (c == '\n' && p > 0 && s.PrevChar(p) is var q && Ch(q, p) == '\r')
                    return q;
                return c is '\n' or '\r' ? p : s.L;
            }
            return sep.L > 0 && s.Sp.EndsWith(sep.Sp) ? s.L - sep.L : s.L;
        }
        if (sep.L == 0) // paragraph mode: all trailing newlines
        {
            int n = s.L;
            while (n > 0 && s.B[n - 1] == '\n')
                n -= n > 1 && s.B[n - 2] == '\r' ? 2 : 1;
            return n;
        }
        if (sep.L == 1 && sep.B[0] == '\n')
            return s.B[s.L - 1] == '\n' ? s.L - (s.L > 1 && s.B[s.L - 2] == '\r' ? 2 : 1)
                : s.B[s.L - 1] == '\r' ? s.L - 1
                : s.L;
        return s.Sp.EndsWith(sep.Sp) && s.OnBoundary(s.L - sep.L) ? s.L - sep.L : s.L;
    }

    static IEnumerable<Value> Lines(RString s, RString sep, bool chomp)
    {
        var t = !s.Enc.AsciiCompatible && sep.Ascii ? Transcode(sep, REnc.Utf8, s.Enc, null) : sep;
        for (int i = 0; i < s.L; )
        {
            int at = s.FindBytes(t, i),
                end = at < 0 ? s.L : at + t.L;
            var line = s.Sub(i, end);
            yield return chomp ? line.Sub(0, ChompLen(line, sep)) : line;
            i = end;
        }
    }

    /// <summary>Lines with "" as the separator. A paragraph ends with two or more newlines, each maybe after a "\r", but only has the first two.</summary>
    static IEnumerable<Value> Paragraphs(RString s, bool chomp)
    {
        long Code(int i) => i < s.L ? One(s, i) : -1;
        int start = 0, // or -1: between paragraphs
            afterLine = -1, // the end of the last newline
            lineEnd = 0; // and where it starts
        for (int i = 0; i < s.L; )
        {
            int text = i;
            if (Code(i) == '\r') // and one more character, as in CRuby, even if it is not a newline
                i += s.CharLen(i);
            bool newline = Code(i) == '\n';
            i += i < s.L ? s.CharLen(i) : 0;
            if (!newline)
            {
                if (start < 0)
                    start = text;
            }
            else if (start < 0)
                continue;
            else if (text == afterLine)
            {
                yield return s.Sub(start, chomp ? lineEnd : i);
                start = -1;
            }
            else
                (afterLine, lineEnd) = (i, text);
        }
        if (start >= 0)
            yield return s.Sub(start, s.L);
    }

    static IEnumerable<Value> SplitStr(RString s, Value pat, long lim)
    {
        if (s.L == 0)
            yield break;
        if (lim == 1)
        {
            yield return s.Sub(0, s.L);
            yield break;
        }
        var parts = new List<Value>();
        var sep = pat.IsNil ? null : ToStr(pat);
        bool words = sep == null || sep.L > 0 && sep.L == sep.CharLen(0) && One(sep, 0) == ' ';
        if (sep != null)
        {
            CheckCharacters(sep);
            REnc.Need(s, sep);
            if (!words)
                CheckCharacters(s);
        }
        int i = 0;
        if (words)
        {
            // the length of the character at p, less than 0 for white space
            int Step(int p)
            {
                byte c = s.B[p];
                if (s.Enc.AsciiCompatible && c < 0x80)
                    return gap[c] ? -1 : 1;
                CheckCharacter(s, p);
                int n = s.CharLen(p);
                return s.Enc.Code(s.B, p, n) is >= 0 and < 128 and var code && gap[code] ? -n : n;
            }
            while (i < s.L && Step(i) is < 0 and var n)
                i -= n;
            while (i < s.L)
            {
                if (lim > 0 && parts.Count == lim - 1)
                    break;
                int j = i;
                while (j < s.L && Step(j) is > 0 and var n)
                    j += n;
                parts.Add(s.Sub(i, j));
                bool trailing = j < s.L;
                while (j < s.L && Step(j) is < 0 and var n)
                    j -= n;
                i = j;
                if (i == s.L && trailing && lim != 0)
                {
                    parts.Add(s.Sub(i, i));
                    i++;
                }
            }
            if (i < s.L)
                parts.Add(s.Sub(i, s.L));
        }
        else if (sep.L == 0)
        {
            for (; i < s.L && !(lim > 0 && parts.Count == lim - 1); i += s.CharLen(i))
                parts.Add(s.Sub(i, i + s.CharLen(i)));
            if (i < s.L || lim != 0)
                parts.Add(s.Sub(i, s.L));
        }
        else
        {
            int at;
            while (!(lim > 0 && parts.Count == lim - 1) && (at = s.Find(sep, i)) >= 0)
            {
                parts.Add(s.Sub(i, at));
                i = at + sep.L;
            }
            parts.Add(s.Sub(i, s.L));
        }
        if (lim == 0)
            while (parts.Count > 0 && ((RString)parts[^1].O).L == 0)
                parts.RemoveAt(parts.Count - 1);
        foreach (var p in parts)
            yield return p;
    }

    /// <summary>Fills all with copies of some, the last of which may be cut off. Many are made by copying what is there already.</summary>
    static void Repeat<T>(ReadOnlySpan<T> some, Span<T> all)
    {
        if (some.Length == 1)
        {
            all.Fill(some[0]);
            return;
        }
        if (some.Length == 0)
            return;
        int done = 0;
        for (int few = 0; few < 8 && done + some.Length <= all.Length; few++, done += some.Length)
            some.CopyTo(all[done..]);
        if (done == 0)
            some[..all.Length].CopyTo(all);
        else
            for (int next; done < all.Length; done += next)
            {
                next = Math.Min(done, all.Length - done);
                all[..next].CopyTo(all[done..]);
            }
    }

    static Value Pad(RString s, long width, RString pad, int where)
    {
        var e = pad == null ? s.Enc : pad.L == 0 ? throw Err(CArgumentError, "zero width padding") : REnc.Need(s, pad);
        pad ??= AsciiStr(" "); // one byte, also for UTF-16
        long n = width - s.Chars();
        if (n <= 0)
            return s.Sub(0, s.L);
        int pc = pad.L == 1 ? 1 : pad.Chars();
        if (s.L + (double)n / pc * pad.L > int.MaxValue - 100)
            throw Err(CArgumentError, "argument too big");
        int Length(long k) => pad.L == 1 ? (int)k : (int)(k / pc * pad.L) + pad.ByteOff((int)(k % pc));
        int before = where == 0 ? 0 : Length(where == 1 ? n : n / 2),
            after = where == 1 ? 0 : Length(where == 0 ? n : n - n / 2);
        var all = new byte[before + s.L + after];
        Repeat(pad.Sp, all.AsSpan(0, before));
        s.Sp.CopyTo(all.AsSpan(before));
        Repeat(pad.Sp, all.AsSpan(before + s.L));
        return new RString(all) { Enc = e };
    }

    static RString Scrub(RString s, Value rep, Proc block)
    {
        if (block != null && !rep.IsNil)
            throw Err(CArgumentError, "both of block and replacement given");
        if (s.Valid)
            return null;
        var r = rep.IsNil ? null : ToStr(rep);
        if (r is { Valid: false })
            throw Err(CArgumentError, "replacement must be valid byte sequence '" + InspectStr(r) + "'");
        if (r != null && (r.Ascii ? s.Enc.Kind is REnc.Shape8.Utf16 or REnc.Shape8.Utf32 : r.Enc != s.Enc))
            throw Err(EncErr("CompatibilityError"), $"incompatible character encodings: {s.Enc.Label} and {r.Enc.Label}");
        r ??= s.Enc == REnc.Utf8 || s.Enc.Kind is REnc.Shape8.Utf16 or REnc.Shape8.Utf32
            ? new RString(s.Enc.Encode(0xFFFD)) { Enc = s.Enc }
            : AsciiStr("?");
        var o = new RString(new byte[s.L + 8], 0) { Enc = s.Enc };
        for (int i = 0; i < s.L; )
        {
            int n = s.Enc.Len(s.B, i, s.L, out bool ok);
            if (ok)
                o.Append(s.B.AsSpan(i, n));
            else
            {
                n = s.Enc.BrokenLength(s.B, i, s.L);
                o.Append(
                    (
                        block == null
                            ? r
                            : ToStr(Un(block.Call1(block.Self, null, s.Sub(i, i + n))))
                    ).Sp
                );
            }
            i += n;
        }
        o.Enc = s.Enc;
        return o;
    }

    static RString Normalize(RString s, Value[] a)
    {
        if (Normalizable(s, a, out var form) is not { } u)
            return s;
        if (Normalizer.Normalize(u.Sp, form) is not { } bytes)
            return s.Sub(0, s.L);
        var r = u.New(bytes);
        return u == s ? r : Transcode(r, REnc.Utf8, s.Enc, null);
    }

    /// <summary>The string in UTF-8, or null for US-ASCII, where CRuby does not even look at the form.</summary>
    static RString Normalizable(RString s, Value[] a, out Normalizer.Form form)
    {
        form = default;
        if (s.Enc == REnc.Ascii)
            return null;
        if (
            s.Enc.Name
            is not ("UTF-8" or "UTF-16LE" or "UTF-16BE" or "UTF-32LE" or "UTF-32BE" or "GB18030")
        )
            throw Err(
                EncErr("CompatibilityError"),
                $"Unicode Normalization not appropriate for {s.Enc.Name}"
            );
        var u = s.Enc == REnc.Utf8 ? s : Transcode(s, s.Enc, REnc.Utf8, null);
        form = (a.Length == 0 ? "nfc" : (a[0].O as RSymbol)?.Name) switch
        {
            "nfc" => Normalizer.Form.C,
            "nfd" => Normalizer.Form.D,
            "nfkc" => Normalizer.Form.KC,
            "nfkd" => Normalizer.Form.KD,
            _ => throw Err(CArgumentError, $"Invalid normalization form {ToS(a[0])}."),
        };
        if (!u.Valid)
            throw Err(CArgumentError, $"invalid byte sequence in {u.Enc.Name}");
        return u;
    }

    enum Case
    {
        Up,
        Down,
        Swap,
        Capital,
        Fold,
    }

    static RString AsciiCase(RString s, bool up)
    {
        var r = s.Sp.ToArray();
        for (int i = 0; i < r.Length; i++)
            if (up ? r[i] is >= (byte)'a' and <= (byte)'z' : r[i] is >= (byte)'A' and <= (byte)'Z')
                r[i] ^= 0x20;
        return s.New(r);
    }

    static RString ChangeCase(RString s, Case how, Value[] opts)
    {
        bool ascii = false,
            turkic = false;
        foreach (var o in opts)
            switch (
                (
                    o.O as RSymbol
                    ?? throw Err(CTypeError, $"no implicit conversion of {Named(o)} into Symbol")
                ).Name
            )
            {
                case "ascii":
                    ascii = true;
                    break;
                case "turkic":
                    turkic = true;
                    break;
                case "lithuanian":
                    break;
                case "fold" when how == Case.Down:
                    how = Case.Fold;
                    break;
                case "fold":
                    throw Err(CArgumentError, "option :fold only allowed for downcasing");
                default:
                    throw Err(CArgumentError, "invalid option: " + ToS(o));
            }
        if (
            opts.Length > 1
            && !(
                opts.Length == 2
                && opts.All(o => o.O is RSymbol { Name: "turkic" or "lithuanian" })
                && !Same(opts[0], opts[1])
            )
        )
            throw Err(
                CArgumentError,
                opts.Length > 2 ? "too many options"
                    : ascii || how == Case.Fold ? "too many options"
                    : "invalid second argument"
            );
        if (!s.Valid && !((s.Enc.MaxLength == 1 || ascii && s.Enc == REnc.Utf8) && (!ascii || how is Case.Up or Case.Down)))
            throw Err(CArgumentError, "input string invalid");
        if (s.Ascii && !turkic && how != Case.Swap)
        {
            var o = new byte[s.L];
            int first1 = how == Case.Capital && s.L > 0 ? 1 : 0;
            if (first1 == 1)
                Ascii.ToUpper(s.B.AsSpan(0, 1), o, out _);
            if (how == Case.Up)
                Ascii.ToUpper(s.Sp, o, out _);
            else
                Ascii.ToLower(s.Sp[first1..], o.AsSpan(first1), out _);
            return s.New(o);
        }
        // other encodings than these have only the case of ASCII, as in CRuby
        var letters = ascii || s.Enc.Unicode ? null : s.Enc.Letters;
        bool wide = !ascii && (s.Enc.Unicode || letters != null);
        turkic &= wide;
        var r = new List<byte>(s.L + 8);
        bool first = true;
        for (int i = 0; i < s.L; )
        {
            int n = s.CharLen(i);
            bool up = how == Case.Up || how == Case.Capital && first,
                swap = how == Case.Swap;
            if (!wide && s.Enc.Unicode && !s.Enc.AsciiCompatible && s.Enc.Code(s.B, i, n) is var small && small < 0x80)
                r.AddRange(s.Enc.Encode(ChangedAscii((byte)small, up, swap)));
            else if (n == 1 && s.B[i] < 0x80 && !turkic)
                r.Add(ChangedAscii(s.B[i], up, swap));
            else if (wide)
            {
                int c = letters == null ? (int)s.Enc.Code(s.B, i, n) : letters[s.B[i]];
                var changed =
                    c < 0 ? []
                    : turkic && CaseMapping.Turkic(c, up || swap && c == 'i') is { } special ? special
                    : swap ? CaseMapping.Swap(c)
                    : how == Case.Fold ? CaseMapping.Fold(c)
                    : how == Case.Capital && first ? CaseMapping.Title(c)
                    : up ? CaseMapping.Upper(c)
                    : CaseMapping.Lower(c);
                if (letters != null && c == 0x130 && !up && !turkic)
                    changed = ['i']; // without the dot above, which these encodings do not have
                if (letters == null)
                    foreach (var x in changed)
                        r.AddRange(s.Enc.Encode(x) ?? s.B[i..(i + n)]);
                else if (c >= 0 && changed.All(x => Array.IndexOf(letters, x) >= 0))
                    r.AddRange(changed.Select(x => (byte)Array.IndexOf(letters, x)));
                else
                    r.Add(s.B[i]);
            }
            else
                r.AddRange(s.B.AsSpan(i, n));
            first = false;
            i += n;
        }
        return s.New(r.ToArray());
    }

    static byte ChangedAscii(byte b, bool up, bool swap)
    {
        bool lower = b is >= (byte)'a' and <= (byte)'z',
            upper = b is >= (byte)'A' and <= (byte)'Z';
        return lower && (up || swap) || upper && (swap || !up) ? (byte)(b ^ 0x20) : b;
    }

    /// <summary>The next string, or null for an empty one.</summary>
    static RString Succ(RString s)
    {
        if (s.L == 0)
            return null;
        var r = s.Sp.ToArray();
        int last = -1; // where the last letter or digit is that has started again
        byte[] more = [1];
        if (s.Ascii)
        {
            static bool Digit(byte c) => char.IsAsciiDigit((char)c);
            static bool Alpha(byte c) => char.IsAsciiLetter((char)c);
            for (int i = r.Length - 1; i >= 0; i--)
            {
                byte c = r[i];
                if (!Digit(c) && !Alpha(c))
                    continue;
                // a gap between a letter and a digit stops the carry: "a-9" -> "a-10"
                if (last >= 0 && last - i > 1 && (Alpha(r[last]) ? Digit(c) : Alpha(c)))
                    break;
                last = i;
                if (c is not ((byte)'9' or (byte)'z' or (byte)'Z'))
                {
                    r[i]++;
                    return s.New(r);
                }
                r[i] =
                    c == '9' ? (byte)'0'
                    : c == 'z' ? (byte)'a'
                    : (byte)'A';
            }
            if (last >= 0)
                more = [r[last] == '0' ? (byte)'1' : r[last]];
        }
        else
        {
            bool gap = false;
            for (int end = r.Length, i; end > 0; end = i)
            {
                i = s.PrevChar(end);
                if (gap && last >= 0 && (char.IsAsciiLetter((char)r[last]) ? char.IsAsciiDigit((char)r[i]) : char.IsAsciiDigit((char)r[last]) && char.IsAsciiLetter((char)r[i])))
                    break;
                if (!IsCharacter(s.Enc, r, i, end))
                    continue;
                var found = NextLetterOrDigit(s.Enc, r.AsSpan(i, end - i), ref more);
                if (found == Neighbor.Next)
                    return s.New(r);
                gap = found == Neighbor.None;
                if (found == Neighbor.First)
                    last = i;
            }
        }
        if (last < 0)
        {
            // no letters or digits: the next characters of the same lengths
            last = 0;
            for (int end = r.Length, i; end > 0; end = i)
            {
                i = s.PrevChar(end);
                if (!IsCharacter(s.Enc, r, i, end))
                    continue;
                var character = r.AsSpan(i, end - i);
                if (Step(s.Enc, character, true))
                    return s.New(r);
                if (!IsCharacter(s.Enc, r, i, end))
                    Step(s.Enc, character, true);
                if (!s.Enc.AsciiCompatible)
                    more = character.ToArray();
                last = i;
            }
        }
        return s.New([.. r[..last], .. more, .. r[last..]]);
    }

    static bool IsCharacter(REnc e, byte[] b, int from, int to) => e.Len(b, from, to, out bool ok) == to - from && ok;

    enum Neighbor
    {
        Next, // the character is the next one now
        First, // it was the last one of its kind, and is the first one now
        None, // no letter or digit, or one that has no neighbours
    }

    /// <param name="more">What to put before it if it is the first one now</param>
    static Neighbor NextLetterOrDigit(REnc e, Span<byte> character, ref byte[] more)
    {
        var old = character.ToArray();
        Characters kind =
            IsKind(e, old, Characters.Digits) ? Characters.Digits
            : IsKind(e, old, Characters.Letters) ? Characters.Letters
            : null;
        if (kind == null)
            return Neighbor.None;
        // twice, because U+03A2 between the Greek capital letters does not exist
        for (int tries = 0; tries < 2; tries++)
            if (Step(e, character, true) && IsKind(e, character.ToArray(), kind))
                return Neighbor.Next;
        old.CopyTo(character);
        for (int range = 1; ; range++)
        {
            var before = character.ToArray();
            if (Step(e, character, false) && IsKind(e, character.ToArray(), kind))
                continue;
            before.CopyTo(character);
            if (range == 1)
                return Neighbor.None;
            more = before;
            if (kind == Characters.Digits)
                Step(e, more, true);
            return Neighbor.First;
        }
    }

    static bool IsKind(REnc e, byte[] character, Characters kind)
    {
        long code = e.Code(character, 0, character.Length);
        if (code < 0x80)
            return e != REnc.Binary && e != REnc.Ascii ? kind.Has((int)code) : char.IsAsciiLetterOrDigit((char)code) && kind.Has((int)code);
        return e.Unicode ? kind.Has((int)code)
            : (e.Name.StartsWith("ISO-8859") || e.Name.StartsWith("Windows-125") || e.Name.StartsWith("KOI8")) // CRuby knows the letters of no others
                && e.Kind == REnc.Shape8.Single && e.Decode(character) is [var letter] && kind.Has((int)letter);
    }

    /// <summary>
    /// Makes the next character of the same length in this encoding, or the one before. If there is none, returns false, and all bytes are the lowest or
    /// highest ones, or as they were if every character of the encoding has several.
    /// </summary>
    static bool Step(REnc e, Span<byte> character, bool up)
    {
        if (!e.AsciiCompatible && e.Unicode)
        {
            var old = character.ToArray();
            long code = e.Code(old, 0, old.Length) + (up ? 1 : -1);
            if (code < 0 || e.Encode(code) is not { } next || next.Length != old.Length || !IsCharacter(e, next, 0, next.Length))
                return false;
            next.CopyTo(character);
            return true;
        }
        byte end = up ? (byte)0xFF : (byte)0;
        while (true)
        {
            int i = character.Length - 1;
            for (; i >= 0 && character[i] == end; i--)
                character[i] = (byte)~end;
            if (i < 0)
                return false;
            character[i] += up ? (byte)1 : (byte)0xFF;
            var now = character.ToArray();
            int length = e.Len(now, 0, now.Length, out bool ok);
            if (ok && length == now.Length)
                return true;
            // those that begin in the same way do not need to be tried
            if (ok)
                character[length..].Fill(end);
            else if (i < now.Length - 1 && !e.IsCut(now, 0, now.Length))
            {
                int begin = now.Length - 1;
                while (begin > 0 && !(e.Len(now, 0, begin, out ok) > 0 && ok) && !e.IsCut(now, 0, begin))
                    begin--;
                character[(begin + 1)..].Fill(end);
            }
        }
    }

    /// <summary>The character selectors of count, delete, squeeze and tr: "a-z", "^0-9", "\\-".</summary>
    sealed class CharSet
    {
        readonly List<(bool Not, HashSet<long> Set)> all = new();

        public static CharSet Of(RString s, Value[] specs)
        {
            var r = new CharSet();
            foreach (var v in specs)
            {
                var t = ToStr(v);
                REnc.Need(s, t);
                r.all.Add((Negated(t), Expand(t).ToHashSet()));
            }
            return r;
        }

        public bool Has(long c)
        {
            foreach (var (not, set) in all)
                if (set.Contains(c) == not)
                    return false;
            return true;
        }

        /// <summary>The same for ASCII characters, as a table. Only worth it for a long string.</summary>
        bool[] ForAscii()
        {
            var table = new bool[128];
            for (int c = 0; c < table.Length; c++)
                table[c] = Has(c);
            return table;
        }

        const int Long = 64;

        public int CountIn(RString s)
        {
            if (!s.Ascii || s.L < Long)
                return Codes(s, true).Count(Has);
            var has = ForAscii();
            int count = 0;
            foreach (byte b in s.Sp)
                if (b < has.Length && has[b])
                    count++;
            return count;
        }

        /// <summary>What Squeeze does, for an ASCII string that is long.</summary>
        /// <returns>False if it is not one.</returns>
        public static bool TrySqueeze(RString s, CharSet m, bool squeeze, out RString result)
        {
            result = null;
            if (!s.Ascii || s.L < Long)
                return false;
            var has = m?.ForAscii();
            var from = s.Sp;
            var to = new byte[from.Length];
            int n = 0,
                prev = -1;
            foreach (byte b in from)
            {
                if (!((has == null || b < has.Length && has[b]) && (!squeeze || b == prev)))
                    to[n++] = b;
                prev = b;
            }
            if (n < from.Length)
                result = s.New(to[..n]);
            return true;
        }

        public static bool Negated(RString t) => t.L > 1 && t.B[0] == '^' && t.Chars() > 1;

        public static List<long> Expand(RString t)
        {
            CheckCharacters(t);
            var c = Codes(t, true).ToArray();
            var o = new List<long>();
            for (int i = Negated(t) ? 1 : 0; i < c.Length; i++)
            {
                long x = c[i];
                if (x == '\\' && i + 1 < c.Length)
                    x = c[++i];
                if (i + 2 < c.Length && c[i + 1] == '-')
                {
                    long y = c[i + 2];
                    int step = 2;
                    if (y == '\\' && i + 3 < c.Length)
                        (y, step) = (c[i + 3], 3);
                    if (x > y)
                        throw Err(
                            CArgumentError,
                            x < 0x80 ? $"invalid range \"{(char)x}-{(char)y}\" in string transliteration" : "invalid range in string transliteration"
                        );
                    for (long k = x; k <= y; k++)
                        if (!t.Enc.Unicode || k is not (>= 0xD800 and <= 0xDFFF))
                            o.Add(k);
                    i += step;
                }
                else
                    o.Add(x);
            }
            return o;
        }
    }

    /// <summary>Deletes the characters in the set, or squeezes runs of them (any character when the set is null).</summary>
    static RString Squeeze(RString s, CharSet m, bool squeeze)
    {
        if (CharSet.TrySqueeze(s, m, squeeze, out var plain))
            return plain;
        var o = new List<byte>(s.L);
        long prev = -1;
        for (int i = 0; i < s.L; )
        {
            long c = One(s, i, out int n);
            bool hit = m == null || m.Has(c);
            if (!(hit && (!squeeze || c == prev)))
                o.AddRange(s.B.AsSpan(i, n));
            prev = c;
            i += n;
        }
        return o.Count == s.L ? null : s.New(o.ToArray());
    }

    static RString Tr(RString s, RString from, RString to, bool squeeze)
    {
        if (s.L == 0)
            return null;
        REnc.Need(s, from);
        var e = REnc.Need(s, to);
        if (!s.Valid && s.Enc.Kind != REnc.Shape8.Single)
            throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
        if (to.L == 0)
            return Squeeze(s, CharSet.Of(s, [from]), false);
        bool not = CharSet.Negated(from);
        var f = CharSet.Expand(from);
        var t =
            to.L > 1 && to.B[0] == '^'
                ? CharSet.Expand(to.New([(byte)'\\', .. to.Sp]))
                : CharSet.Expand(to);
        var map = new Dictionary<long, long>();
        if (!not)
            for (int i = 0; i < f.Count; i++)
                map.TryAdd(f[i], t[Math.Min(i, t.Count - 1)]);
        var set = f.ToHashSet();
        var res = new RString([]) { Enc = e };
        if (!squeeze && s.Ascii && t.All(x => x < 128))
        {
            // one lookup per byte
            var table = new byte[128];
            for (int i = 0; i < 128; i++)
                table[i] = (byte)(
                    not
                        ? set.Contains(i)
                            ? i
                            : t[^1]
                        : map.TryGetValue(i, out long x)
                            ? x
                            : i
                );
            var b = s.Sp.ToArray();
            bool any = false;
            for (int i = 0; i < b.Length; i++)
            {
                byte x = table[b[i]];
                any |= x != b[i];
                b[i] = x;
            }
            if (!any)
                return null;
            return res.New(b);
        }
        var o = new List<byte>(s.L);
        long last = -1;
        bool changed = false;
        for (int i = 0; i < s.L; )
        {
            long c = One(s, i, out int n),
                r = c;
            bool hit = not ? !set.Contains(c) : map.TryGetValue(c, out r);
            if (hit)
            {
                if (not)
                    r = t[^1];
                if (!(squeeze && last == r))
                    PutCode(res, o, r);
                else
                    changed = true;
                changed |= r != c;
                last = r;
            }
            else
            {
                if (n == 1)
                    o.Add(s.B[i]);
                else
                    o.AddRange(s.B.AsSpan(i, n));
                last = -1;
            }
            i += n;
        }
        if (!changed)
            return null;
        return res.New(o.ToArray());
    }

    // ---- inspect and dump
    static bool Printable(int c)
    {
        var k = CharUnicodeInfo.GetUnicodeCategory(c);
        return k
            is not (
                UnicodeCategory.Control
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.Surrogate
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
            );
    }

    static string Escape(int c) =>
        c switch
        {
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\f' => "\\f",
            '\v' => "\\v",
            '\b' => "\\b",
            '\a' => "\\a",
            27 => "\\e",
            '"' => "\\\"",
            '\\' => "\\\\",
            _ => null,
        };

    /// <summary>The encoding in which inspect methods show what they can.</summary>
    static REnc InspectEncoding => (DefaultInternal ?? DefaultExternal ?? REnc.Utf8) is { AsciiCompatible: true } enc ? enc : REnc.Ascii;

    public static RString InspectStr(RString s) => Escaped(s, InspectEncoding, true);

    /// <param name="quoted">With quotes around it, and with a backslash before those inside.</param>
    static RString Escaped(RString s, REnc to, bool quoted)
    {
        s = s.Settled;
        var e = s.Enc ?? REnc.Utf8;
        var o = new RString(new byte[s.L + 2], 0) { Enc = to };
        void Put(string text) => o.Append(Encoding.ASCII.GetBytes(text));
        if (quoted)
            o.Append("\""u8);
        for (int i = 0; i < s.L; )
        {
            int n = e.Len(s.B, i, s.L, out bool ok);
            var at = i;
            i += n;
            if (!ok)
            {
                for (int k = at; k < i; k++)
                    Put($"\\x{s.B[k]:X2}");
                continue;
            }
            long c = e.Code(s.B, at, n);
            bool special = e.AsciiCompatible || e.Unicode;
            if (quoted && special && c == '#' && i < s.L && One(s, i) is '{' or '$' or '@' && c == '#')
                Put("\\#");
            else if (!quoted && (c is 0 or 0x7F))
                Put(c == 0 ? "\\0" : "\\c?");
            else if ((quoted && special || c is not ('"' or '\\')) && Escape((int)c) is { } x)
                Put(x);
            else if (c is >= 0x20 and < 0x7F && special)
                o.Append([(byte)c]);
            else if (e == to && c >= 0x80 && IsShown(e, c, n))
                o.Append(s.B.AsSpan(at, n));
            else if (e.Unicode)
                Put(c > 0xFFFF ? $"\\u{{{c:X}}}" : $"\\u{c:X4}");
            else
                Put(n > 1 ? $"\\x{{{c:X}}}" : $"\\x{c:X2}");
        }
        if (quoted)
            o.Append("\""u8);
        return o;
    }

    /// <summary>Whether inspect shows the character as it is.</summary>
    static bool IsShown(REnc e, long code, int length) =>
        e.Unicode ? Printable((int)code)
        : length > 1 || e.Decode([(byte)code]) is [var c] && c >= 0xA0 && Printable(c);

    static RString Dump(RString s)
    {
        var o = new StringBuilder("\"");
        for (int i = 0; i < s.L; )
        {
            int n = s.Enc == REnc.Utf8 ? s.Enc.Len(s.B, i, s.L, out _) : 1;
            byte c = s.B[i];
            if (n > 1)
            {
                long u = s.Enc.Code(s.B, i, n);
                o.Append(u > 0xFFFF ? $"\\u{{{u:X}}}" : $"\\u{u:X4}");
            }
            else if (
                c == '#'
                && i + 1 < s.L
                && s.B[i + 1] is (byte)'{' or (byte)'$' or (byte)'@'
                && c == '#'
            )
                o.Append("\\#");
            else if (Escape(c) is { } x)
                o.Append(x);
            else if (c is >= 0x20 and < 0x7F)
                o.Append((char)c);
            else
                o.Append($"\\x{c:X2}");
            i += n;
        }
        o.Append('"');
        if (!s.Enc.AsciiCompatible)
            o.Append($".dup.force_encoding(\"{s.Enc.Name}\")");
        return new RString(o.ToString()) { Enc = s.Enc.AsciiCompatible ? s.Enc : REnc.Binary };
    }

    /// <summary>rb_must_asciicompat</summary>
    static RString NeedAscii(RString s) =>
        s.Enc.AsciiCompatible ? s : throw Err(EncErr("CompatibilityError"), $"ASCII incompatible encoding: {s.Enc.Name}");

    /// <summary>For what C reads up to the first null byte: "root\0x" must not become "root".</summary>
    internal static RString NoNull(RString s) => s.Sp.Contains((byte)0) ? throw Err(CArgumentError, "string contains null byte") : s;

    static RString Undump(RString s)
    {
        const string wrong = "invalid dumped string; not wrapped with '\"' nor '\"...\".force_encoding(\"...\")' form";
        static RubyError Bad(string m) => Err(CRuntimeError, m);
        NeedAscii(s);
        if (!s.Ascii)
            throw Bad("non-ASCII character detected");
        var t = Encoding.ASCII.GetString(s.Sp);
        if (t.Contains('\0'))
            throw Bad("string contains null byte");
        if (t.Length < 2 || t[0] != '"')
            throw Bad(wrong);
        var o = new List<byte>();
        var enc = s.Enc;
        bool utf8 = false,
            binary = false;
        int i = 1;

        // at most so many digits from i on, or fewer
        (int Value, int Digits) Hex(int most)
        {
            int value = 0,
                n = 0;
            for (; n < most && i + n < t.Length && char.IsAsciiHexDigit(t[i + n]); n++)
                value = value << 4 | Uri.FromHex(t[i + n]);
            return (value, n);
        }
        void Add(int code)
        {
            if (code > 0x10FFFF)
                throw Bad("invalid Unicode codepoint (too large)");
            if (!Rune.IsValid(code))
                throw Bad("invalid Unicode codepoint");
            o.AddRange(Encoding.UTF8.GetBytes(new Rune(code).ToString()));
        }

        while (true)
        {
            if (i >= t.Length)
                throw Bad("unterminated dumped string");
            char c = t[i++];
            if (c == '"')
                break;
            if (c != '\\')
            {
                o.Add((byte)c);
                continue;
            }
            if (i >= t.Length)
                throw Bad("invalid escape");
            c = t[i++];
            if (c == 'x')
            {
                if (Hex(2) is not (var code, 2))
                    throw Bad("invalid hex escape");
                if (code >= 0x80)
                {
                    if (utf8)
                        throw Bad("hex escape and Unicode escape are mixed");
                    binary = true;
                }
                o.Add((byte)code);
                i += 2;
            }
            else if (c == 'u')
            {
                if (binary)
                    throw Bad("hex escape and Unicode escape are mixed");
                utf8 = true;
                enc = REnc.Utf8;
                if (i < t.Length && t[i] == '{')
                {
                    for (i++; ; )
                    {
                        if (i >= t.Length)
                            throw Bad("unterminated Unicode escape");
                        if (t[i] == '}')
                            break;
                        if (space[t[i]])
                        {
                            i++;
                            continue;
                        }
                        if (Hex(7) is not (var code, > 0 and <= 6 and var digits))
                            throw Bad("invalid Unicode escape");
                        Add(code);
                        i += digits;
                    }
                    i++;
                }
                else
                {
                    if (Hex(4) is not (var code, 4))
                        throw Bad("invalid Unicode escape");
                    Add(code);
                    i += 4;
                }
            }
            else if ("nrtfvbae".IndexOf(c) is >= 0 and var known)
                o.Add("\n\r\t\f\v\b\a\e"u8[known]);
            else
            {
                if (c is not ('\\' or '"' or '#'))
                    o.Add((byte)'\\');
                o.Add((byte)c);
            }
        }
        if (i < t.Length)
        {
            const string start = ".force_encoding(\"";
            var rest = t[i..];
            if (rest.StartsWith(".dup", StringComparison.Ordinal))
                rest = rest[4..];
            if (!rest.StartsWith(start, StringComparison.Ordinal) || rest.Length == start.Length)
                throw Bad(wrong);
            if (utf8)
                throw Bad("dumped string contained Unicode escape but used force_encoding");
            rest = rest[start.Length..];
            if (!rest.EndsWith("\")", StringComparison.Ordinal) || rest.IndexOf('"') != rest.Length - 2)
                throw Bad(wrong);
            enc = REnc.Find(rest[..^2]) ?? throw Bad("dumped string has unknown encoding name");
        }
        return new RString(o.ToArray()) { Enc = enc };
    }

    // ---- numbers

    /// <summary>
    /// Reads an integer the way String#to_i and Integer() do. Radix 0 follows the prefix, -8 defaults to octal but follows
    /// the prefix. Strict wants the whole string and returns null otherwise.
    /// </summary>
    internal static Value? ParseInteger(RString str, int radix, bool strict)
    {
        var s = Encoding.Latin1.GetString(str.Sp);
        int i = 0,
            n = s.Length;
        while (i < n && s[i] is ' ' or >= '\t' and <= '\r' && i < n)
            i++;
        if (strict)
            while (n > i && s[n - 1] is ' ' or >= '\t' and <= '\r' && n > i)
                n--;
        bool neg = false;
        if (i < n && s[i] is '+' or '-' && i < n)
            neg = s[i++] == '-';
        int want = radix < 0 ? -radix : radix;
        if (i + 1 < n && s[i] == '0')
        {
            int p = char.ToLowerInvariant(s[i + 1]) switch
            {
                'x' => 16,
                'b' => 2,
                'o' => 8,
                'd' => 10,
                _ => 0,
            };
            if (p != 0 && (radix <= 0 || p == radix))
            {
                if (i + 2 < n && s[i + 2] != '_')
                {
                    want = p;
                    i += 2;
                }
                else if (strict)
                    return null;
            }
            else if (radix <= 0)
                want = 8;
        }
        if (want is 0 or 1)
            want = 10;
        int start = i;
        long small = 0;
        bool big = false,
            under = false;
        for (; i < n; i++)
        {
            char c = s[i];
            if (c == '_')
            {
                if (under || i == start)
                    break;
                under = true;
                continue;
            }
            int d =
                c is >= '0' and <= '9' ? c - '0'
                : char.IsAsciiLetter(c) ? (c | 32) - 'a' + 10
                : 99;
            if (d >= want)
                break;
            under = false;
            big |= small > (long.MaxValue - 36) / 36;
            if (!big)
                small = small * want + d;
        }
        if (strict && (i < n || i == start || under))
            return null;
        if (!big)
            return neg ? -small : small;
        var digits = new byte[i - start];
        int count = 0;
        foreach (char c in s.AsSpan(start, i - start))
            if (c != '_')
                digits[count++] = (byte)(c <= '9' ? c - '0' : (c | 32) - 'a' + 10);
        var v = Radix.Read(digits.AsSpan(0, count), want);
        return Big(neg ? -v : v);
    }

    static Value? ParseFloat(RString str, bool strict)
    {
        var s = Encoding.Latin1.GetString(str.Sp);
        if (strict && s.Contains('\0'))
            throw Err(CArgumentError, "string for Float contains null byte");
        var m = System.Text.RegularExpressions.Regex.Match(
            s,
            strict
                ? @"^\s*([-+]?(?:0[xX](?:[0-9a-fA-F]+(?:_[0-9a-fA-F]+)*)?(?:\.[0-9a-fA-F]+)?(?:[pP][-+]?\d+(?:_\d+)*)?|\d+(?:_\d+)*(?:\.(?:\d+(?:_\d+)*)?)?(?:[eE][-+]?\d+(?:_\d+)*)?|\.\d+(?:_\d+)*(?:[eE][-+]?\d+(?:_\d+)*)?))\s*$"
                : @"^\s*([-+]?(?:\d+(?:_\d+)*(?:\.(?:\d+(?:_\d+)*)?)?|\.\d+(?:_\d+)*)(?:[eE][-+]?\d+(?:_\d+)*)?)"
        );
        if (!m.Success)
            return null;
        var t = m.Groups[1].Value.Replace("_", "");
        if (strict && t.TrimStart('-', '+').StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return HexFloat(t);
        return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    static Value? HexFloat(string t)
    {
        bool neg = t[0] == '-';
        t = t.TrimStart('-', '+')[2..];
        int p = t.IndexOfAny(['p', 'P']);
        int exp = p < 0 ? 0 : int.Parse(t[(p + 1)..]);
        if (p >= 0)
            t = t[..p];
        int dot = t.IndexOf('.');
        if (dot >= 0)
        {
            exp -= 4 * (t.Length - dot - 1);
            t = t.Remove(dot, 1);
        }
        if (t == "")
            return null;
        var v = BigInteger.Parse("0" + t, NumberStyles.AllowHexSpecifier);
        double d = (double)v * Math.Pow(2, exp);
        return neg ? -d : d;
    }
}
