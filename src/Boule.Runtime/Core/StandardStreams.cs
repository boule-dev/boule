using System.Text;

namespace Boule.Runtime;

/// <summary>An IO that is one of the process's standard streams. Stream is null when it cannot be written to.</summary>
public sealed class IoObj(RClass c, Stream stream) : RObject(c)
{
    public readonly Stream Stream = stream;
}

/// <summary>$stdout, $stderr and $stdin, and the methods that write to them.</summary>
public static partial class RT
{
    static readonly Stream ErrorOut = Console.OpenStandardError(); // unbuffered

    static void InitStandardStreams()
    {
        var io = (RClass)CObject.K["IO"].O;
        CObject.K["STDOUT"] = G["$stdout"] = new IoObj(io, Out);
        CObject.K["STDERR"] = G["$stderr"] = new IoObj(io, ErrorOut);
        CObject.K["STDIN"] = G["$stdin"] = new IoObj(io, null);

        DN(io, "flush", (s, b, a) => s);
        DN(io, "sync=", (s, b, a) => a[0]);
        DN(io, "write", (s, b, a) =>
        {
            var to = Writable(s);
            if (to == ErrorOut && a.Length > 1) // unbuffered: all are converted first, then written in one piece
                a = [new RString(a.SelectMany(x => Bytes(x).ToArray()).ToArray())];
            long n = 0;
            foreach (var x in a)
            {
                var text = Bytes(x);
                Write(to, text, false);
                n += text.Length;
            }
            return n;
        });
        DN(io, "print", (s, b, a) =>
        {
            WriteAll(Writable(s), a);
            return Nil;
        });
        DN(io, "puts", (s, b, a) =>
        {
            PutsAll(Writable(s), a);
            return Nil;
        });
        DN(io, "printf", (s, b, a) =>
        {
            if (a.Length == 0)
                throw Err(CArgumentError, "too few arguments");
            var text = Format.Run(ToStr(a[0]), a[1..]);
            WriteAll(Writable(s), [text]);
            return Nil;
        });
    }

    static Stream Writable(Value io) =>
        (io.O as IoObj)?.Stream ?? throw Err((RClass)CObject.K["IOError"].O, "not opened for writing");

    static ReadOnlySpan<byte> Bytes(Value v) => v.O is RString s ? s.Sp : Encoding.UTF8.GetBytes(ToS(v));

    static void WriteAll(Stream to, Value[] values)
    {
        foreach (var x in values)
            Write(to, Bytes(x), false);
    }

    static void PutsAll(Stream to, Value[] values)
    {
        if (values.Length == 0)
            Write(to, [], true);
        foreach (var x in values)
            if (x.O is RArray { L: 0 })
                Write(to, [], true);
            else
                Puts(to, x);
    }

    static void Puts(Stream to, Value v)
    {
        if (Plain(v).O is RArray a)
        {
            foreach (var x in a.Sp)
                Puts(to, x);
            return;
        }
        var s = v.O as RString ?? new RString(ToS(v));
        Write(to, s.Sp, s.L == 0 || s.B[s.L - 1] != '\n');
    }

    static void Write(Stream to, ReadOnlySpan<byte> text, bool newline)
    {
        if (to == ErrorOut)
        {
            // what was printed before an error message appears before it
            Out.Flush();
            // the line in one piece, so that threads and processes do not mix theirs
            if (newline)
            {
                to.Write([.. text, (byte)'\n']);
                return;
            }
        }
        to.Write(text);
        if (newline)
            to.WriteByte(10);
    }
}
