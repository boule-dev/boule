using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// The command that tools such as ps show for this process. The system reads it from where it put the arguments of the program, so a new one is
/// written over them, and over the environment variables after them if it is longer. These move elsewhere before that. CRuby does the same
/// (missing/setproctitle.c), but moves them when it starts.
/// </summary>
static unsafe class ProcessTitle
{
    const int Longest = 1023; // as in CRuby

    static readonly Lock access = new();
    static bool prepared;
    static byte* start; // null if the place is not known
    static nint arguments, // the length without the last \0
        all; // the same with the environment variables

    [DllImport("libc")]
    static extern byte*** _NSGetArgv();

    [DllImport("libc")]
    static extern int* _NSGetArgc();

    [DllImport("libc")]
    static extern byte*** _NSGetEnviron();

    public static void Set(ReadOnlySpan<byte> title)
    {
        lock (access)
        {
            if (!prepared)
            {
                prepared = true;
                if (OperatingSystem.IsLinux())
                    FindOnLinux();
                else if (OperatingSystem.IsMacOS())
                    FindOnMac();
            }
            if (start == null)
                return;
            int length = (int)Math.Min(Math.Min(title.Length, Longest), all);
            title[..length].CopyTo(new Span<byte>(start, length));
            // There is always a \0 after the title. Linux reads on after the arguments, up to the first \0, if their last byte is something else.
            new Span<byte>(start + length, checked((int)Math.Max((length > arguments ? all : arguments) - length, 1))).Clear();
        }
    }

    /// <summary>
    /// What this process was started with, in the form of <see cref="RawText"/>, and before that what started .NET. Empty if the system does not tell.
    /// Only right until there is a new title.
    /// </summary>
    public static List<string> Arguments()
    {
        var all = new List<string>();
        if (OperatingSystem.IsMacOS())
        {
            byte** arg = *_NSGetArgv();
            for (int i = 0, count = *_NSGetArgc(); i < count && arg[i] != null; i++)
                all.Add(RawText.Of(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(arg[i])));
        }
        else if (OperatingSystem.IsLinux())
        {
            ReadOnlySpan<byte> bytes;
            try
            {
                bytes = File.ReadAllBytes("/proc/self/cmdline");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return all;
            }
            while (bytes.IndexOf((byte)0) is >= 0 and var end) // each ends in \0
            {
                all.Add(RawText.Of(bytes[..end]));
                bytes = bytes[(end + 1)..];
            }
        }
        return all;
    }

    static void FindOnLinux()
    {
        string stat;
        try
        {
            stat = File.ReadAllText("/proc/self/stat");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        // proc_pid_stat(5): the name of the program is the second field and can have spaces; these are 48 to 51
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        if (fields.Length < 49)
            return;
        var places = Array.ConvertAll(fields[45..49], f => (nint)ulong.Parse(f));
        if (places is not [> 0 and var from, var to, var variables, var end] || to <= from)
            return;
        if (variables == to && end > to && NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "environ", out var environ))
            MoveVariables(*(byte***)environ, (byte*)to, (byte*)end);
        else
            end = to;
        arguments = to - from - 1;
        all = end - from - 1;
        start = (byte*)from;
    }

    static void FindOnMac()
    {
        byte** arg = *_NSGetArgv();
        int count = *_NSGetArgc();
        if (count == 0 || arg[0] == null)
            return;
        byte* last = After(arg[0]);
        for (int i = 1; i < count && arg[i] == last; i++)
            last = After(last);
        arguments = (nint)(last - arg[0]) - 1;
        byte* end = last;
        byte** variables = *_NSGetEnviron();
        for (int i = 0; variables[i] != null; i++)
            if (variables[i] == end)
                end = After(end);
        MoveVariables(variables, last, end);
        all = (nint)(end - arg[0]) - 1;
        start = arg[0];
    }

    static byte* After(byte* text) => text + MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text).Length + 1;

    /// <summary>Copies the environment variables that are in this part of the memory, for the C libraries that read them.</summary>
    static void MoveVariables(byte** variables, byte* from, byte* to)
    {
        for (; *variables != null; variables++)
        {
            if (*variables < from || *variables >= to)
                continue;
            var text = new ReadOnlySpan<byte>(*variables, (int)(After(*variables) - *variables));
            var copy = (byte*)NativeMemory.Alloc((nuint)text.Length); // never freed, as with setenv
            text.CopyTo(new Span<byte>(copy, text.Length));
            *variables = copy;
        }
    }
}
