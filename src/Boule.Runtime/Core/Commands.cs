using System.ComponentModel;
using System.Diagnostics;

namespace Boule.Runtime;

/// <summary>`command` and the Process::Status it leaves in $?.</summary>
public static partial class RT
{
    static RClass CStatus;

    [ThreadStatic]
    static RBasic lastStatus; // $?

    sealed class StatusObj(RClass c, int pid, int code) : RObject(c)
    {
        public int Pid = pid,
            Code = code; // Marshal.load sets them later
    }

    static void BootCommands()
    {
        CStatus = new RClass("Process::Status", CObject) { Allocator = c => new StatusObj(c, 0, 0) };
        ((RClass)CObject.K["Process"].O).K["Status"] = CStatus;
        StatusObj S(Value v) => (StatusObj)v.O;
        D0(CStatus, "exitstatus", s => (long)S(s).Code);
        D0(CStatus, "to_i", s => (long)S(s).Code << 8);
        D0(CStatus, "pid", s => (long)S(s).Pid);
        D0(CStatus, "success?", s => S(s).Code == 0);
        D0(CStatus, "exited?", s => true);
        D0(CStatus, "signaled?", s => false);
        D0(CStatus, "to_s", s => V($"pid {S(s).Pid} exit {S(s).Code}"));
        D0(CStatus, "inspect", s => V($"#<Process::Status: pid {S(s).Pid} exit {S(s).Code}>"));
        D1(CStatus, "==", (s, a) => a.O is StatusObj o ? o.Code == S(s).Code : Eq(a, (long)S(s).Code << 8));
        foreach (var kernel in new[] { CKernel, Sing(CKernel) })
            DA(kernel, "`", 1, 1, (s, b, a) => Command(ToStr(a[0]).ToString()));
        CKernel.M["`"].V = Vis.Private;
    }

    /// <summary>What a command prints. Its input and standard error are those of this process.</summary>
    static Value Command(string command)
    {
        Out.TryFlush();
        if (command.Contains('\0'))
            throw Err(CArgumentError, "string contains null byte");
        if (string.IsNullOrWhiteSpace(command))
            throw Failed("ENOENT", "");
        if (OperatingSystem.IsWindows())
            return Run("cmd.exe", [], "/c " + command);
        // like CRuby, without a shell unless the command needs one, so that a program that is not there is an error
        if (
            command.AsSpan().IndexOfAny("*?{}[]<>()~&|\\$;'`\"\n#=%") >= 0
            || command.Split((char[])null, StringSplitOptions.RemoveEmptyEntries) is not [var name, .. var arguments]
            || shellWords.Contains(name)
        )
            return Run("/bin/sh", ["-c", command]);
        var program = FindProgram(name);
        try
        {
            return Run(program, arguments);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 8) // ENOEXEC: a script that does not say what runs it
        {
            return Run("/bin/sh", [program, .. arguments]);
        }
        catch (Win32Exception e) // another user's program, or a script for an interpreter that is not there
        {
            throw Failed(e.NativeErrorCode == 13 ? "EACCES" : "ENOENT", name);
        }
    }

    static RString Run(string program, string[] arguments, string line = null)
    {
        var info = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, UseShellExecute = false };
        if (line != null)
            info.Arguments = line;
        using var process = Process.Start(info);
        var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        lastStatus = new StatusObj(CStatus, process.Id, process.ExitCode);
        return new RString(output.ToArray());
    }

    /// <summary>
    /// The file that a command names. Process.Start would also look beside this program and in the current directory, and before the PATH.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    static string FindProgram(string name)
    {
        string error = "ENOENT";
        var places = name.Contains('/')
            ? [name]
            : (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin")
                .Split(':')
                .Select(d => Path.Combine(d == "" ? "." : d, name));
        const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        foreach (var path in places)
            if (File.Exists(path) && (File.GetUnixFileMode(path) & executable) != 0)
                return Path.GetFullPath(path);
            else if (name.Contains('/') && Path.Exists(path))
                error = "EACCES";
        throw Failed(error, name);
    }

    static RubyError Failed(string error, string program)
    {
        lastStatus = new StatusObj(CStatus, 0, 127);
        return Err(
            (RClass)((RClass)CObject.K["Errno"].O).K[error].O,
            $"{(error == "ENOENT" ? "No such file or directory" : "Permission denied")} - {program}"
        );
    }

    // commands of the shell itself
    static readonly HashSet<string> shellWords =
    [
        ".", ":", "break", "case", "cd", "continue", "do", "done", "elif", "else", "esac", "eval", "exec", "exit", "export", "fi",
        "for", "if", "in", "read", "readonly", "return", "set", "shift", "then", "times", "trap", "umask", "unset", "until", "wait",
        "while",
    ];
}
