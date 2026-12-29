using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// Users and groups as the C library of macOS knows them. Only a few of them are in /etc/passwd and /etc/group there, which is where they come
/// from on other systems.
/// </summary>
static class Users
{
    [DllImport("libc")]
    static extern nint getpwnam([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("libc")]
    static extern nint getpwuid(uint id);

    [DllImport("libc")]
    static extern nint getpwent();

    [DllImport("libc")]
    static extern void setpwent();

    [DllImport("libc")]
    static extern void endpwent();

    [DllImport("libc")]
    static extern nint getgrnam([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("libc")]
    static extern nint getgrgid(uint id);

    [DllImport("libc")]
    static extern nint getgrent();

    [DllImport("libc")]
    static extern void setgrent();

    [DllImport("libc")]
    static extern void endgrent();

    [DllImport("libc")]
    static extern nuint confstr(int name, ref byte value, nuint size);

    static readonly Lock one = new(); // the C library has one buffer for all answers

    /// <summary>One user with the members of Etc::Passwd, or one group with those of Etc::Group. Nil if there is none.</summary>
    /// <param name="who">A name or a number.</param>
    public static Value Find(Value who, bool group)
    {
        var name = who.O?.ToString();
        lock (one)
            return Read(
                name != null ? group ? getgrnam(name) : getpwnam(name)
                    : group ? getgrgid((uint)who.N)
                    : getpwuid((uint)who.N),
                group
            );
    }

    public static Value All(bool group)
    {
        var all = new List<Value>();
        lock (one)
        {
            (group ? (Action)setgrent : setpwent)();
            while (Read(group ? getgrent() : getpwent(), group) is { IsNil: false } next)
                all.Add(next);
            (group ? (Action)endgrent : endpwent)();
        }
        return new RArray([.. all]);
    }

    static Value Read(nint found, bool group)
    {
        // struct passwd has the name, the password, two numbers, a time, a class, the full name, the home directory and the shell; struct group
        // the name, the password, a number and the members
        const int password = 8,
            id = 16,
            members = 24,
            userGroup = 20,
            change = 24,
            type = 32,
            fullName = 40,
            home = 48,
            shell = 56,
            expire = 64;
        if (found == 0)
            return RT.Nil;
        Value Text(int at) => new RString(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(found, at)) ?? "");
        Value Time(int at) => (long)(int)Marshal.ReadInt64(found, at); // CRuby takes an int, too
        Value Number(int at) => (long)(uint)Marshal.ReadInt32(found, at);
        if (!group)
            return new RArray([Text(0), Text(password), Number(id), Number(userGroup), Text(fullName), Text(home), Text(shell), Time(change), Text(type), Time(expire)]);
        var names = new List<Value>();
        for (nint at = Marshal.ReadIntPtr(found, members); at != 0 && Marshal.ReadIntPtr(at) is not 0 and var member; at += nint.Size)
            names.Add(new RString(Marshal.PtrToStringUTF8(member)));
        return new RArray([Text(0), Text(password), Number(id), new RArray([.. names])]);
    }

    /// <summary>The user's own directory for temporary files, or null.</summary>
    public static string TemporaryDirectory()
    {
        const int what = 65537; // _CS_DARWIN_USER_TEMP_DIR
        var path = new byte[1024];
        var size = confstr(what, ref path[0], (nuint)path.Length);
        return size == 0 || size > (nuint)path.Length ? null : System.Text.Encoding.UTF8.GetString(path, 0, (int)size - 1);
    }
}
