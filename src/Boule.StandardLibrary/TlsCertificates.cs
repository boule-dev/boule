using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Boule.StandardLibrary;

/// <summary>
/// Reads the certificates that the other end sends from the bytes of a TLS connection. On macOS .NET does not have them: it gives the chain that the
/// system made of them, in which another certificate of the same authority can stand for the one that was sent. The bytes are not trusted, and what is
/// found here only helps to find a way to a root. With TLS 1.3, which .NET does not have on macOS unless a program turns it on, they are encrypted.
/// </summary>
sealed class TlsCertificates
{
    const int Most = 1 << 20; // bytes to look at, more than OpenSSL takes
    const byte handshakeRecord = 22,
        certificateMessage = 11;
    readonly List<byte> records = [],
        messages = [];
    int read; // bytes of whole records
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
        var all = CollectionsMarshal.AsSpan(records);
        int at = 0;
        while (!done && all.Length - at >= header)
        {
            var record = all[at..];
            int size = BinaryPrimitives.ReadUInt16BigEndian(record[3..]);
            // from the first record of another kind on, everything is encrypted
            if (record[0] != handshakeRecord || (read += header + size) > Most)
                done = true;
            else if (record.Length < header + size)
            {
                read -= header + size;
                break;
            }
            else
            {
                messages.AddRange(record.Slice(header, size));
                at += header + size;
            }
        }
        records.RemoveRange(0, at);
        ReadMessages();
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
        var all = CollectionsMarshal.AsSpan(messages);
        int at = 0;
        while (all.Length - at >= header)
        {
            var message = all[at..];
            int size = Size(message[1..]);
            if (message.Length < header + size)
                break;
            if (message[0] == certificateMessage)
            {
                Found = Divide(message.Slice(header, size));
                done = true;
                return;
            }
            at += header + size;
        }
        messages.RemoveRange(0, at);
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
