using System.Buffers;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Conversions between encodings: c/transcode.c has the functions with an rb_econv_t, which stands for an Encoding::Converter of Ruby
public static unsafe partial class Api
{
    static Converter Conversion(long c) => ((ConverterObj)ToRuby(c).O).Conversion;

    /// <summary>A converter, or nil if there is no way from one encoding to the other.</summary>
    public static long boule_econv_open(long from, long to, int flags) =>
        Converter.Open(Text(from), Text(to), (ConversionFlags)flags & ~(ConversionFlags.PartialInput | ConversionFlags.AfterOutput)) is { } c
            ? ToC(new ConverterObj(CConverter) { Conversion = c })
            : Qnil;

    /// <summary>The error for boule_econv_open.</summary>
    public static long boule_econv_unknown(long from, long to, int flags) => ToC(NoConverter(Text(from), Text(to), (ConversionFlags)flags).Exc);

    /// <summary>What happened last, if that was an error, or nil.</summary>
    public static long boule_econv_error(long c) => ConversionError(Conversion(c)) is { } e ? ToC(e.Exc) : Qnil;

    /// <summary>rb_econv_convert.</summary>
    /// <param name="places">The addresses to read from and write to, which this moves on.</param>
    /// <returns>An rb_econv_result_t.</returns>
    public static int boule_econv_convert(long c, long places, long inputEnd, long outputEnd, int flags)
    {
        const int most = 1 << 14;
        var x = Conversion(c);
        ref long input = ref *(long*)places;
        ref long output = ref ((long*)places)[1];
        byte[] from = ArrayPool<byte>.Shared.Rent((int)Math.Min(inputEnd - input, most)),
            to = ArrayPool<byte>.Shared.Rent((int)Math.Min(outputEnd - output, most));
        try
        {
            while (true)
            {
                long left = inputEnd - input,
                    free = outputEnd - output;
                int n = (int)Math.Min(left, most),
                    room = (int)Math.Min(free, most),
                    at = 0,
                    end = 0;
                Bytes(input, n).CopyTo(from);
                var result = x.Convert(from, ref at, n, to, ref end, room, (ConversionFlags)flags | (n < left ? ConversionFlags.PartialInput : 0));
                to.AsSpan(0, end).CopyTo(new Span<byte>((void*)output, end));
                input += at;
                output += end;
                if (result == ConversionResult.source_buffer_empty && n < left || result == ConversionResult.destination_buffer_full && room < free)
                    continue;
                return (int)result;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(from);
            ArrayPool<byte>.Shared.Return(to);
        }
    }

    /// <summary>The encoding for boule_econv_insert, or "".</summary>
    public static long boule_econv_insert_encoding(long c) => ToC(new RString(Conversion(c).InsertEncoding));

    /// <summary>Puts text into the output (or makes it the replacement for what cannot be converted). -1 if it cannot be converted itself.</summary>
    public static int boule_econv_insert(long c, long p, long n, long encoding, int asReplacement)
    {
        var (x, name) = (Conversion(c), Text(encoding));
        return (asReplacement != 0 ? x.SetReplacement(Bytes(p, n), name) : x.Insert(Bytes(p, n), name)) ? 0 : -1;
    }

    /// <summary>Adds a decorator such as "crlf_newline". -1 if that is impossible.</summary>
    public static int boule_econv_decorate(long c, long name, int first) => Conversion(c).Decorate(Text(name), first != 0) ? 0 : -1;

    public static void boule_econv_leave_newlines(long c) => Conversion(c).LeaveNewlines();

    /// <summary>Takes back so many bytes that were read and not converted, or only says how many there are if p is 0.</summary>
    public static int boule_econv_put_back(long c, long p, int n)
    {
        var x = Conversion(c);
        if (p == 0)
            return x.CanPutBack;
        var bytes = x.PutBack(n);
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        return bytes.Length;
    }

    /// <summary>The options of String#encode as flags, and those that are no flags as a Hash.</summary>
    public static int rb_econv_prepare_options(long options, long others, int flags)
    {
        *(long*)others = Qnil;
        if (options == Qnil)
            return flags;
        var all = Hash(options);
        ConversionOptions checkedOptions;
        using (new Outside())
            checkedOptions = ConversionOptionsFrom(all);
        var rest = new RHash();
        if (checkedOptions.Replacement is { } text)
            rest.Set(RSymbol.Get("replace"), ToRuby(rb_str_new_frozen(ToC(text))));
        if (!checkedOptions.Fallback.IsNil)
            rest.Set(RSymbol.Get("fallback"), checkedOptions.Fallback);
        if (rest.Count > 0)
        {
            rest.Frozen = true;
            *(long*)others = ToC(rest);
        }
        return Conversion(name => all.Try(RSymbol.Get(name), out var v) ? v : Nil, flags);
    }
}
