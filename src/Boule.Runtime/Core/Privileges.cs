using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Users and groups that a process runs as: Process.uid= and the like, Process::Sys, Process::UID and Process::GID.</summary>
public static partial class RT
{
    static class NativeIds
    {
        [DllImport("libc", SetLastError = true)]
        public static extern int setuid(uint id);

        [DllImport("libc", SetLastError = true)]
        public static extern int setgid(uint id);

        [DllImport("libc", SetLastError = true)]
        public static extern int seteuid(uint id);

        [DllImport("libc", SetLastError = true)]
        public static extern int setegid(uint id);

        [DllImport("libc", SetLastError = true)]
        public static extern int setreuid(uint real, uint effective);

        [DllImport("libc", SetLastError = true)]
        public static extern int setregid(uint real, uint effective);

        [DllImport("libc", SetLastError = true)]
        public static extern int setresuid(uint real, uint effective, uint saved);

        [DllImport("libc", SetLastError = true)]
        public static extern int setresgid(uint real, uint effective, uint saved);

        /// <summary>Not on Linux.</summary>
        [DllImport("libc", SetLastError = true)]
        public static extern int setruid(uint id);

        /// <summary>Not on Linux.</summary>
        [DllImport("libc", SetLastError = true)]
        public static extern int setrgid(uint id);

        /// <summary>Not on Linux.</summary>
        [DllImport("libc")]
        public static extern int issetugid();

        [DllImport("libc")]
        public static extern int getresuid(out uint real, out uint effective, out uint saved);

        [DllImport("libc")]
        public static extern int getresgid(out uint real, out uint effective, out uint saved);

        [DllImport("libc", SetLastError = true)]
        public static extern int getgroups(int count, [Out] uint[] groups);

        [DllImport("libc", SetLastError = true)]
        public static extern int setgroups(nuint count, uint[] groups);

        [DllImport("libc", SetLastError = true)]
        public static extern int initgroups([MarshalAs(UnmanagedType.LPUTF8Str)] string user, uint group);

        [DllImport("libc")]
        public static extern nint getpwnam([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport("libc")]
        public static extern nint getgrnam([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    }

    static readonly Lock nameLock = new(); // the C library has one buffer for getpwnam
    static readonly int mostGroups = ThisSystem.Musl ? 32 : 65536; // NGROUPS_MAX
    static long maxGroups = mostGroups;

    static uint IdNamed(string name, bool group)
    {
        lock (nameLock)
        {
            var found = group ? NativeIds.getgrnam(name) : NativeIds.getpwnam(name);
            const int number = 16; // of pw_uid and gr_gid, after two pointers
            return found != 0
                ? (uint)Marshal.ReadInt32(found, number)
                : throw Err(CArgumentError, $"can't find {(group ? "group" : "user")} for {name}");
        }
    }

    /// <summary>A user or group given as a number or a name.</summary>
    static uint IdFrom(Value v, bool group) => TryStr(v) is { } name ? IdNamed(NoNull(name).ToString(), group) : ToUInt(v);

    /// <summary>What CRuby takes for the saved ids on macOS, which has no call that tells them: those at the start, or the last that change_privilege set.</summary>
    static uint savedUser,
        savedGroup;

    /// <summary>change_privilege on macOS, step by step as CRuby does it: changes the real, the effective and the saved id.</summary>
    static void ChangeAll(uint id, ref uint saved, Func<int> real, Func<int> effective, Func<uint, int> setAll, Func<uint, int> setEffective, Func<uint, int> setReal)
    {
        const int notPermitted = 1; // EPERM
        void Set(Func<uint, int> how, uint to) => Checked(how(to), "");
        if (NativeProcess.geteuid() == 0)
        {
            Set(setAll, id);
            saved = id;
        }
        else if (saved == id)
        {
            if ((uint)effective() != id)
                Set(setEffective, id);
            if ((uint)real() != id)
                Set(setReal, id);
        }
        else if ((uint)effective() == id && (uint)real() != id)
        {
            Set(setReal, id);
            saved = id;
        }
        else if ((uint)real() == id)
        {
            if ((uint)effective() != id)
                Set(setEffective, id);
            Set(setReal, saved);
            saved = id;
            Set(setReal, id);
        }
        else
            throw SystemError(notPermitted, "");
    }

    /// <summary>Windows has no numbers for users. In CRuby they are all 0 there, and cannot be changed.</summary>
    static void BootPrivilegesOnWindows(RClass process)
    {
        var system = new RClass("Process::Sys", null, true);
        process.K["Sys"] = system;
        var sys = Sing(system);
        foreach (var name in new[] { "getuid", "geteuid", "getgid", "getegid" })
            D0(sys, name, s => 0L);
        foreach (var kind in new[] { "uid", "gid" })
            foreach (var part in new[] { "set", "setr", "sete", "setre", "setres" })
            {
                var name = part + kind;
                DN(sys, name, (s, b, a) => throw NotHere(name));
                sys.M[name].Unimplemented = true;
            }
        // for Process::UID.from_name and Process::GID.from_name
        foreach (var name in new[] { "__user", "__group" })
            D1(Sing(process), name, (s, a) => throw NotHere("from_name"));
        DN(sys, "issetugid", (s, b, a) => throw NotHere("issetugid"));
        sys.M["issetugid"].Unimplemented = true;
    }

    static void BootPrivileges(RClass process)
    {
        var p = Sing(process);
        var system = new RClass("Process::Sys", null, true);
        process.K["Sys"] = system;
        var sys = Sing(system);
        void Get(string name, Func<int> read) => D0(sys, name, s => (long)(uint)read());
        Get("getuid", NativeProcess.getuid);
        Get("geteuid", NativeProcess.geteuid);
        Get("getgid", NativeProcess.getgid);
        Get("getegid", NativeProcess.getegid);
        void Set(string name, int count, bool group, Func<uint[], int> change) =>
            DA(sys, name, count, count, (s, b, a) =>
            {
                Checked(change(Array.ConvertAll(a, v => IdFrom(v, group))), "");
                return Nil;
            });
        Set("setuid", 1, false, a => NativeIds.setuid(a[0]));
        Set("setgid", 1, true, a => NativeIds.setgid(a[0]));
        Set("seteuid", 1, false, a => NativeIds.seteuid(a[0]));
        Set("setegid", 1, true, a => NativeIds.setegid(a[0]));
        Set("setreuid", 2, false, a => NativeIds.setreuid(a[0], a[1]));
        Set("setregid", 2, true, a => NativeIds.setregid(a[0], a[1]));
        bool saves = OperatingSystem.IsLinux(); // macOS does not let programs see or set the saved ones
        string[] others = ["setruid", "setrgid", "issetugid"];
        foreach (var name in saves ? others : ["setresuid", "setresgid"])
        {
            DN(sys, name, (s, b, a) => throw NotHere(name));
            sys.M[name].Unimplemented = true;
        }
        if (!saves)
        {
            Set("setruid", 1, false, a => NativeIds.setruid(a[0]));
            Set("setrgid", 1, true, a => NativeIds.setrgid(a[0]));
            D0(sys, "issetugid", s => NativeIds.issetugid() != 0);
        }
        else
        {
            Set("setresuid", 3, false, a => NativeIds.setresuid(a[0], a[1], a[2]));
            Set("setresgid", 3, true, a => NativeIds.setresgid(a[0], a[1], a[2]));
        }

        const uint same = uint.MaxValue;
        void Own(string name, bool group, Func<uint, int> change) =>
            D1(p, name, (s, a) =>
            {
                Checked(change(IdFrom(a, group)), "");
                return a;
            });
        Own("uid=", false, id => saves ? NativeIds.setresuid(id, same, same) : NativeIds.setreuid(id, same));
        Own("euid=", false, id => saves ? NativeIds.setresuid(same, id, same) : NativeIds.seteuid(id));
        Own("gid=", true, id => saves ? NativeIds.setresgid(id, same, same) : NativeIds.setregid(id, same));
        Own("egid=", true, id => saves ? NativeIds.setresgid(same, id, same) : NativeIds.setegid(id));

        D1(p, "__change_uid", (s, a) =>
        {
            uint id = IdFrom(a, false);
            if (saves)
                Checked(NativeIds.setresuid(id, id, id), "");
            else
                ChangeAll(id, ref savedUser, NativeProcess.getuid, NativeProcess.geteuid, NativeIds.setuid, NativeIds.seteuid, NativeIds.setruid);
            return a;
        });
        D1(p, "__change_gid", (s, a) =>
        {
            uint id = IdFrom(a, true);
            if (saves)
                Checked(NativeIds.setresgid(id, id, id), "");
            else
                ChangeAll(id, ref savedGroup, NativeProcess.getgid, NativeProcess.getegid, NativeIds.setgid, NativeIds.setegid, NativeIds.setrgid);
            return a;
        });

        // the user and the group that the process may go back to
        if (!saves)
            (savedUser, savedGroup) = ((uint)NativeProcess.geteuid(), (uint)NativeProcess.getegid());
        D0(p, "__saved_uid", s =>
        {
            if (!saves)
                return (long)savedUser;
            Checked(NativeIds.getresuid(out _, out _, out uint saved), "");
            return (long)saved;
        });
        D0(p, "__saved_gid", s =>
        {
            if (!saves)
                return (long)savedGroup;
            Checked(NativeIds.getresgid(out _, out _, out uint saved), "");
            return (long)saved;
        });
        D1(p, "__user", (s, a) => (long)IdFrom(a, false));
        D1(p, "__group", (s, a) => (long)IdFrom(a, true));

        static RArray Groups()
        {
            var all = new uint[Checked(NativeIds.getgroups(0, null), "")];
            int count = Checked(NativeIds.getgroups(all.Length, all), "");
            return new(Array.ConvertAll(all[..count], g => (Value)(long)g));
        }
        D0(p, "groups", s => Groups());
        D1(p, "groups=", (s, a) =>
        {
            var groups = Array.ConvertAll(ToAry(a).ToArray(), g => IdFrom(g, true));
            if (groups.Length > maxGroups)
                throw Err(CArgumentError, $"too many groups, {maxGroups} max");
            Checked(NativeIds.setgroups((nuint)groups.Length, groups), "");
            return Groups();
        });
        DA(p, "initgroups", 2, 2, (s, b, a) =>
        {
            Checked(NativeIds.initgroups(NoNull(ToStr(a[0])).ToString(), IdFrom(a[1], true)), "");
            return Groups();
        });
        D0(p, "maxgroups", s => maxGroups);
        D1(p, "maxgroups=", (s, a) =>
        {
            int most = ToInt(a);
            if (most <= 0)
                throw Err(CArgumentError, $"maxgroups {most} should be positive");
            maxGroups = Math.Min(most, mostGroups);
            return maxGroups;
        });
    }
}
