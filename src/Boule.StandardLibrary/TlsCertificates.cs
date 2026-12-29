using System.Buffers.Binary;

namespace Boule.StandardLibrary;

/// <summary>
/// Reads the certificates that the other end sends from the bytes of a TLS connection. On macOS .NET does not have them: it gives the chain that the
/// system made of them, in which another certificate of the same authority can stand for the one that was sent. The bytes are not trusted, and what is
/// found here only helps to find a way to a root. With TLS 1.3, which .NET does not have on macOS unless a program turns it on, they are encrypted.
/// </summary>
sealed class TlsCertificates
{
    const int Most = 1 << 20; // more than OpenSSL takes
    const byte handshakeRecord = 22,
        certificateMessage = 11;
    readonly List<byte> records = [],
        messages = [];
    bool done;

    /// <summary>The certificates as DER, the one of the other end first, or null if none were seen</summary>
    public List<byte[]> Found { get; private set; }

    /// <summary>The next bytes of the connection, however they are divided.</summary>
    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (done)
            return;
        records.AddRange(bytes);
        const int header = 5; // kind, version, size
        while (!done && records.Count >= header)
        {
            var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(records);
            int size = BinaryPrimitives.ReadUInt16BigEndian(all[3..]);
            // from the first record of another kind on, everything is encrypted
            if (all[0] != handshakeRecord || messages.Count + size > Most)
                done = true;
            else if (all.Length < header + size)
                break;
            else
            {
                messages.AddRange(all.Slice(header, size));
                records.RemoveRange(0, header + size);
                ReadMessages();
            }
        }
        if (done)
        {
            records.Clear();
            messages.Clear();
        }
    }

    static int Size(ReadOnlySpan<byte> at) => at[0] << 16 | at[1] << 8 | at[2];

    void ReadMessages()
    {
        const int header = 4; // kind, size
        while (!done && messages.Count >= header)
        {
            var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(messages);
            int size = Size(all[1..]);
            if (all.Length < header + size)
                break;
            if (all[0] == certificateMessage)
            {
                Found = Divide(all.Slice(header, size));
                done = true;
            }
            else
                messages.RemoveRange(0, header + size);
        }
    }

    /// <summary>A list of certificates, each after its size. Null if it is not one.</summary>
    static List<byte[]> Divide(ReadOnlySpan<byte> list)
    {
        const int header = 3;
        if (list.Length < header || Size(list) != list.Length - header)
            return null;
        var found = new List<byte[]>();
        for (list = list[header..]; list.Length > 0; )
        {
            if (list.Length < header || Size(list) > list.Length - header)
                return null;
            int size = Size(list);
            found.Add(list.Slice(header, size).ToArray());
            list = list[(header + size)..];
        }
        return found;
    }
}
