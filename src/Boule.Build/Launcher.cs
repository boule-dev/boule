using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Boule.Build;

/// <summary>
/// Makes the programs that start a DLL, from the one that starts Boule itself. .NET's launchers have room for the path of their DLL, 1,024 bytes that end with zeros;
/// the .NET SDK writes it there in the same way.
/// </summary>
static class Launcher
{
    const int Room = 1024;

    /// <param name="launcher">The bytes of one that was made for <paramref name="old"/>.</param>
    /// <param name="old">The path of its DLL, relative to it.</param>
    /// <returns>The same launcher for another DLL.</returns>
    public static byte[] For(byte[] launcher, string old, string dll)
    {
        var place = new byte[Room];
        Encoding.UTF8.GetBytes(old, place);
        int at = launcher.AsSpan().IndexOf(place);
        if (at < 0 || launcher.AsSpan(at + 1).IndexOf(place) >= 0)
            throw new BuildError(null, 0, 0, "the program that starts Boule has no place for the path of a DLL, or several, so no other launchers can be made from it");
        if (Encoding.UTF8.GetByteCount(dll) >= Room)
            throw new BuildError(null, 0, 0, $"the path {dll} is too long for a launcher");
        var made = launcher.ToArray();
        made.AsSpan(at, Room).Clear();
        Encoding.UTF8.GetBytes(dll, made.AsSpan(at));
        if (BinaryPrimitives.ReadUInt32LittleEndian(made) == 0xfeedfacf)
            UpdateSignature(made);
        return made;
    }

    /// <summary>
    /// macOS only starts a program that is signed, and on arm64 kills others. The signature of a launcher is one without a certificate ("ad hoc"), which consists of the
    /// hash of each page of the file, so it only needs to have those of the new bytes. C compilers do not sign programs for x64, which start without it.
    /// </summary>
    static void UpdateSignature(byte[] program)
    {
        const int Header = 32,
            CodeSignature = 0x1d, // LC_CODE_SIGNATURE
            X64 = 0x01000007; // CPU_TYPE_X86_64
        const uint Signature = 0xfade0cc0,
            Directory = 0xfade0c02;
        int commands = Little(16);
        bool signed = false;
        for (int i = 0, command = Header; i < commands; i++, command += Little(command + 4))
        {
            if (Little(command) != CodeSignature)
                continue;
            signed = true;
            int start = Little(command + 8);
            if (BinaryPrimitives.ReadUInt32BigEndian(program.AsSpan(start)) != Signature)
                break;
            bool found = false;
            for (int blob = 0; blob < Big(start + 8); blob++)
            {
                int at = start + Big(start + 12 + 8 * blob + 4);
                if (BinaryPrimitives.ReadUInt32BigEndian(program.AsSpan(at)) != Directory)
                    continue;
                if (program[at + 36] != SHA256.HashSizeInBytes || program[at + 37] != 2)
                    throw new BuildError(null, 0, 0, "the signature of the program that starts Boule has hashes that are not SHA-256");
                int hashes = at + Big(at + 16),
                    pages = Big(at + 28),
                    end = Big(at + 32),
                    size = 1 << program[at + 39];
                for (int page = 0; page < pages; page++)
                    SHA256.HashData(program.AsSpan(page * size, Math.Min(size, end - page * size)), program.AsSpan(hashes + page * SHA256.HashSizeInBytes));
                found = true;
            }
            if (found)
                return;
        }
        if (signed || Little(4) != X64)
            throw new BuildError(null, 0, 0, "the program that starts Boule is not signed");

        int Little(int at) => BinaryPrimitives.ReadInt32LittleEndian(program.AsSpan(at));
        int Big(int at) => BinaryPrimitives.ReadInt32BigEndian(program.AsSpan(at));
    }
}
