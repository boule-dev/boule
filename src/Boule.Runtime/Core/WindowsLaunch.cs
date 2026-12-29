using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>How a program is started on Windows: with .NET's Process, which gives it only the standard streams.</summary>
sealed unsafe partial class Launch
{
    /// <summary>The programs that were started and not waited for, as the system keeps no list.</summary>
    [SupportedOSPlatform("windows")]
    static readonly Dictionary<int, Process> children = [];

    // what cmd.exe does itself, except for what is a program too
    static readonly HashSet<string> cmdWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "assoc", "break", "call", "cd", "chcp", "chdir", "cls", "color", "copy", "ctty", "date", "del", "dir", "echo", "endlocal", "erase",
        "exit", "for", "ftype", "goto", "if", "lfnfor", "lh", "lock", "md", "mkdir", "move", "path", "pause", "popd", "prompt", "pushd",
        "rd", "rem", "ren", "rename", "rmdir", "set", "setlocal", "shift", "start", "time", "title", "truename", "type", "unlock", "ver",
        "verify", "vol",
    };

    string line; // the command line of a single string, for programs to take apart themselves

    /// <summary>The rules of CRuby: cmd.exe runs what it does itself, and lines with its special characters outside of quotes.</summary>
    static bool NeedsCmd(string line, string first)
    {
        if (cmdWords.Contains(first))
            return true;
        bool quoted = false;
        foreach (char c in line)
            if (c == '"')
                quoted = !quoted;
            else if (c is '%' or '\n' || !quoted && c is '|' or '<' or '>' or '&' or '^')
                return true;
        return false;
    }

    /// <summary>The first word of a command line, without quotes, and what follows it.</summary>
    static (string First, string After) Divide(string line)
    {
        line = line.TrimStart(' ', '\t');
        int end;
        if (line.StartsWith('"'))
        {
            end = line.IndexOf('"', 1);
            return end < 0 ? (line[1..], "") : (line[1..end], line[(end + 1)..]);
        }
        end = line.IndexOfAny([' ', '\t']);
        return end < 0 ? (line, "") : (line[..end], line[end..]);
    }

    static readonly string[] extensions = (Environment.GetEnvironmentVariable("PATHEXT") is { Length: > 0 } given ? given : ".COM;.EXE;.BAT;.CMD").Split(';');

    /// <summary>The file that a name stands for, or null.</summary>
    string FindOnWindows(string name)
    {
        if (name == "")
            return null;
        string With(string path)
        {
            if (Path.HasExtension(path) && File.Exists(path))
                return Path.GetFullPath(path);
            foreach (var extension in extensions)
                if (File.Exists(path + extension))
                    return Path.GetFullPath(path + extension);
            return null;
        }
        if (name.IndexOfAny(['/', '\\', ':']) >= 0)
            return With(directory == null ? name : Path.Combine(directory, name));
        var places = FromEnvironment("PATH") is { } path ? Encoding.UTF8.GetString(path).Split(';') : [];
        // the current directory comes first, as for cmd.exe
        return With(name) ?? places.Where(p => p != "").Select(p => With(Path.Combine(p.Trim('"'), name))).FirstOrDefault(p => p != null);
    }

    /// <summary>A word for a command of cmd.exe itself, which must not see its special characters. As join_argv in CRuby, which forgets the &amp;.</summary>
    static string ForCmd(string word)
    {
        bool quotes = word == "" || word.IndexOfAny([' ', '\t', '"', '\'']) >= 0,
            quoted = quotes; // as cmd.exe sees it, which does not know \"
        var to = new StringBuilder(quotes ? "\"" : "");
        int slashes = 0;
        foreach (char c in word)
        {
            if (c == '"')
            {
                to.Append('\\', slashes + 1);
                quoted = !quoted;
            }
            else if (!quoted && c is '<' or '>' or '|' or '^' or '&')
                to.Append('^');
            slashes = c == '\\' ? slashes + 1 : 0;
            to.Append(c);
        }
        return quotes ? to.Append('\\', slashes).Append('"').ToString() : to.ToString();
    }

    [SupportedOSPlatform("windows")]
    Outcome StartOnWindows()
    {
        if (limits.Count > 0)
            throw RT.NotHere("setrlimit");
        // the umask is one of the C library there, which other programs do not get to know, so as in CRuby it changes nothing
        var info = new ProcessStartInfo { UseShellExecute = false, CreateNewProcessGroup = group != null };
        string name;
        if (line != null)
        {
            (name, var rest) = Divide(line);
            if (NeedsCmd(line, name))
            {
                info.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
                info.Arguments = $"/c \"{line}\""; // cmd takes the outer quotes away
            }
            else
                info.Arguments = rest.TrimStart(' ', '\t');
        }
        else
        {
            name = Encoding.UTF8.GetString(program);
            var words = arguments.Skip(1).Select(Encoding.UTF8.GetString);
            // system("echo", "a") works as well
            if (cmdWords.Contains(name) && FindOnWindows(name) == null)
            {
                info.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
                info.Arguments = string.Join(' ', words.Select(ForCmd).Prepend("/c " + name));
            }
            else
                foreach (var word in words)
                    info.ArgumentList.Add(word);
        }
        if (info.FileName == "")
        {
            if (FindOnWindows(name) is not { } file)
                return Failure(Directory.Exists(name) ? NotAllowed : NotFound);
            info.FileName = file;
        }
        if (directory != null)
        {
            if (!Directory.Exists(directory))
                return new(-1, File.Exists(directory) ? 20 : NotFound, directory); // ENOTDIR
            info.WorkingDirectory = Path.GetFullPath(directory);
        }
        if (cleanEnvironment)
        {
            var root = Environment.GetEnvironmentVariable("SystemRoot"); // hardly any program starts without it
            info.Environment.Clear();
            if (root != null)
                info.Environment["SystemRoot"] = root;
        }
        foreach (var (key, value) in changes ?? [])
            if (value == null)
                info.Environment.Remove(key);
            else
                info.Environment[key] = Encoding.UTF8.GetString(value);

        // the standard streams of the program
        var numbers = new[] { 0, 1, 2 };
        foreach (var (target, source) in copies)
            numbers[Standard(target)] = source;
        foreach (int target in closed)
            if (target <= 2)
                numbers[target] = -1;
        foreach (var (target, source) in childCopies)
            numbers[Standard(target)] = numbers[Standard(source)];
        var nothing = new SafeFileHandle[1];
        SafeFileHandle Stream(int number)
        {
            var handle = number < 0 ? -1 : WindowsCalls.HandleOf(number);
            // a program without one of them gets something empty
            return handle != -1 ? new(handle, false) : nothing[0] ??= File.OpenNullHandle();
        }
        foreach (var (_, source) in copies)
            if (WindowsCalls.HandleOf(source) == -1)
                return new(-1, BadFile, "dup2");
            else if (WindowsCalls.SocketOf(source) != null)
                throw RT.Err(RT.CNotImpl, "a program cannot get a socket on this machine");
        try
        {
            (info.StandardInputHandle, info.StandardOutputHandle, info.StandardErrorHandle) = (Stream(numbers[0]), Stream(numbers[1]), Stream(numbers[2]));
            var process = Process.Start(info);
            int id = process.Id;
            lock (children)
                children[id] = process;
            return new(id, 0, null);
        }
        catch (Win32Exception e)
        {
            return Failure(
                e.NativeErrorCode switch
                {
                    5 or 740 => NotAllowed, // ERROR_ACCESS_DENIED, ERROR_ELEVATION_REQUIRED
                    193 or 216 => NotExecutable, // ERROR_BAD_EXE_FORMAT
                    _ => NotFound,
                }
            );
        }
        finally
        {
            nothing[0]?.Dispose();
        }
    }

    static int Standard(int target) =>
        target <= 2 ? target : throw RT.Err(RT.CNotImpl, $"a program only gets the descriptors 0 to 2 on this machine, and not {target}");

    /// <summary>waitpid. The number is 0 if there is nothing yet, and -1 after an error.</summary>
    /// <param name="pid">-1 for any.</param>
    [SupportedOSPlatform("windows")]
    public static (int Pid, int Status, int Error) Wait(int pid, bool waits)
    {
        const int noChild = 10; // ECHILD
        while (true)
        {
            KeyValuePair<int, Process>[] wanted;
            lock (children)
                wanted = [.. children.Where(c => pid <= 0 || c.Key == pid)];
            if (wanted.Length == 0)
                return (-1, 0, noChild);
            foreach (var (id, process) in wanted)
                if (process.HasExited)
                {
                    lock (children)
                        if (!children.Remove(id))
                            continue; // another thread was first
                    int code = process.ExitCode;
                    process.Dispose();
                    return (id, (code & 0xff) << 8, 0);
                }
            if (!waits)
                return (0, 0, 0);
            const int most = 64; // that WaitAny takes
            var ends = wanted.Take(most).Select(c => (WaitHandle)new ProcessEnd(c.Value)).ToArray();
            bool Look(int milliseconds) => WaitHandle.WaitAny(ends, milliseconds) != WaitHandle.WaitTimeout;
            if (ThreadObj.Known is { } me)
                me.WaitUntil(Look);
            else
                Look(-1);
        }
    }

    [SupportedOSPlatform("windows")]
    sealed class ProcessEnd : WaitHandle
    {
        public ProcessEnd(Process process) => SafeWaitHandle = new(process.SafeHandle.DangerousGetHandle(), false);
    }

    /// <summary>exec: Windows cannot replace a process, so this one waits for the other, and ends with its status, as in CRuby.</summary>
    [SupportedOSPlatform("windows")]
    Outcome ReplaceOnWindows()
    {
        var outcome = StartOnWindows();
        if (outcome.Pid < 0)
            return outcome;
        Process process;
        lock (children)
            process = children[outcome.Pid];
        using var ignored = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => c.Cancel = true); // it is for the other one
        process.WaitForExit();
        Environment.Exit(process.ExitCode);
        return outcome;
    }
}
