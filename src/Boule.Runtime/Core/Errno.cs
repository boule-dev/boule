using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Errno and SystemCallError, and what failures of .NET's file methods become.</summary>
public static partial class RT
{
    /// <summary>The error numbers of Linux. The first of several names is the class, the others are the same one.</summary>
    const string ErrnoNames = """
        0:NOERROR 1:EPERM 2:ENOENT 3:ESRCH 4:EINTR 5:EIO 6:ENXIO 7:E2BIG 8:ENOEXEC 9:EBADF 10:ECHILD
        11:EAGAIN/EWOULDBLOCK 12:ENOMEM 13:EACCES 14:EFAULT 15:ENOTBLK 16:EBUSY 17:EEXIST 18:EXDEV 19:ENODEV
        20:ENOTDIR 21:EISDIR 22:EINVAL 23:ENFILE 24:EMFILE 25:ENOTTY 26:ETXTBSY 27:EFBIG 28:ENOSPC 29:ESPIPE 30:EROFS
        31:EMLINK 32:EPIPE 33:EDOM 34:ERANGE 35:EDEADLK/EDEADLOCK 36:ENAMETOOLONG 37:ENOLCK 38:ENOSYS 39:ENOTEMPTY
        40:ELOOP 42:ENOMSG 43:EIDRM 44:ECHRNG 45:EL2NSYNC 46:EL3HLT 47:EL3RST 48:ELNRNG 49:EUNATCH 50:ENOCSI
        51:EL2HLT 52:EBADE 53:EBADR 54:EXFULL 55:ENOANO 56:EBADRQC 57:EBADSLT 59:EBFONT 60:ENOSTR 61:ENODATA 62:ETIME
        63:ENOSR 64:ENONET 65:ENOPKG 66:EREMOTE 67:ENOLINK 68:EADV 69:ESRMNT 70:ECOMM 71:EPROTO 72:EMULTIHOP
        73:EDOTDOT 74:EBADMSG 75:EOVERFLOW 76:ENOTUNIQ 77:EBADFD 78:EREMCHG 79:ELIBACC 80:ELIBBAD 81:ELIBSCN
        82:ELIBMAX 83:ELIBEXEC 84:EILSEQ 85:ERESTART 86:ESTRPIPE 87:EUSERS 88:ENOTSOCK 89:EDESTADDRREQ 90:EMSGSIZE
        91:EPROTOTYPE 92:ENOPROTOOPT 93:EPROTONOSUPPORT 94:ESOCKTNOSUPPORT 95:ENOTSUP/EOPNOTSUPP 96:EPFNOSUPPORT
        97:EAFNOSUPPORT 98:EADDRINUSE 99:EADDRNOTAVAIL 100:ENETDOWN 101:ENETUNREACH 102:ENETRESET 103:ECONNABORTED
        104:ECONNRESET 105:ENOBUFS 106:EISCONN 107:ENOTCONN 108:ESHUTDOWN 109:ETOOMANYREFS 110:ETIMEDOUT
        111:ECONNREFUSED 112:EHOSTDOWN 113:EHOSTUNREACH 114:EALREADY 115:EINPROGRESS 116:ESTALE 117:EUCLEAN
        118:ENOTNAM 119:ENAVAIL 120:EISNAM 121:EREMOTEIO 122:EDQUOT 123:ENOMEDIUM 124:EMEDIUMTYPE 125:ECANCELED
        126:ENOKEY 127:EKEYEXPIRED 128:EKEYREVOKED 129:EKEYREJECTED 130:EOWNERDEAD 131:ENOTRECOVERABLE 132:ERFKILL
        133:EHWPOISON 134:EFTYPE
        """;

    /// <summary>The same for macOS.</summary>
    const string BrowserErrnoNames = """
        0:NOERROR 63:EPERM 44:ENOENT 71:ESRCH 27:EINTR 29:EIO 60:ENXIO 1:E2BIG 45:ENOEXEC 8:EBADF 12:ECHILD 6:EAGAIN/EWOULDBLOCK 48:ENOMEM 2:EACCES 21:EFAULT 105:ENOTBLK 10:EBUSY 20:EEXIST 75:EXDEV 43:ENODEV 54:ENOTDIR 31:EISDIR 28:EINVAL 41:ENFILE 33:EMFILE 59:ENOTTY 74:ETXTBSY 22:EFBIG 51:ENOSPC 70:ESPIPE 69:EROFS 34:EMLINK 64:EPIPE 18:EDOM 68:ERANGE 16:EDEADLK/EDEADLOCK 37:ENAMETOOLONG 46:ENOLCK 52:ENOSYS 55:ENOTEMPTY 32:ELOOP 49:ENOMSG 24:EIDRM 106:ECHRNG 156:EL2NSYNC 107:EL3HLT 108:EL3RST 109:ELNRNG 110:EUNATCH 111:ENOCSI 112:EL2HLT 113:EBADE 114:EBADR 115:EXFULL 104:ENOANO 103:EBADRQC 102:EBADSLT 101:EBFONT 100:ENOSTR 116:ENODATA 117:ETIME 118:ENOSR 119:ENONET 120:ENOPKG 121:EREMOTE 47:ENOLINK 122:EADV 123:ESRMNT 124:ECOMM 65:EPROTO 36:EMULTIHOP 125:EDOTDOT 9:EBADMSG 61:EOVERFLOW 126:ENOTUNIQ 127:EBADFD 128:EREMCHG 129:ELIBACC 130:ELIBBAD 131:ELIBSCN 132:ELIBMAX 133:ELIBEXEC 25:EILSEQ 134:ERESTART 135:ESTRPIPE 136:EUSERS 57:ENOTSOCK 17:EDESTADDRREQ 35:EMSGSIZE 67:EPROTOTYPE 50:ENOPROTOOPT 66:EPROTONOSUPPORT 137:ESOCKTNOSUPPORT 138:ENOTSUP/EOPNOTSUPP 139:EPFNOSUPPORT 5:EAFNOSUPPORT 3:EADDRINUSE 4:EADDRNOTAVAIL 38:ENETDOWN 40:ENETUNREACH 39:ENETRESET 13:ECONNABORTED 15:ECONNRESET 42:ENOBUFS 30:EISCONN 53:ENOTCONN 140:ESHUTDOWN 141:ETOOMANYREFS 73:ETIMEDOUT 14:ECONNREFUSED 142:EHOSTDOWN 23:EHOSTUNREACH 7:EALREADY 26:EINPROGRESS 72:ESTALE 143:EUCLEAN 144:ENOTNAM 145:ENAVAIL 146:EISNAM 147:EREMOTEIO 19:EDQUOT 148:ENOMEDIUM 149:EMEDIUMTYPE 11:ECANCELED 150:ENOKEY 151:EKEYEXPIRED 152:EKEYREVOKED 153:EKEYREJECTED 62:EOWNERDEAD 56:ENOTRECOVERABLE 154:ERFKILL 155:EHWPOISON
        """;

    const string MacErrnoNames = """
        0:NOERROR 1:EPERM 2:ENOENT 3:ESRCH 4:EINTR 5:EIO 6:ENXIO 7:E2BIG 8:ENOEXEC 9:EBADF 10:ECHILD 11:EDEADLK
        12:ENOMEM 13:EACCES 14:EFAULT 15:ENOTBLK 16:EBUSY 17:EEXIST 18:EXDEV 19:ENODEV 20:ENOTDIR 21:EISDIR 22:EINVAL
        23:ENFILE 24:EMFILE 25:ENOTTY 26:ETXTBSY 27:EFBIG 28:ENOSPC 29:ESPIPE 30:EROFS 31:EMLINK 32:EPIPE 33:EDOM
        34:ERANGE 35:EAGAIN/EWOULDBLOCK 36:EINPROGRESS 37:EALREADY 38:ENOTSOCK 39:EDESTADDRREQ 40:EMSGSIZE 41:EPROTOTYPE
        42:ENOPROTOOPT 43:EPROTONOSUPPORT 44:ESOCKTNOSUPPORT 45:ENOTSUP 46:EPFNOSUPPORT 47:EAFNOSUPPORT 48:EADDRINUSE
        49:EADDRNOTAVAIL 50:ENETDOWN 51:ENETUNREACH 52:ENETRESET 53:ECONNABORTED 54:ECONNRESET 55:ENOBUFS 56:EISCONN
        57:ENOTCONN 58:ESHUTDOWN 59:ETOOMANYREFS 60:ETIMEDOUT 61:ECONNREFUSED 62:ELOOP 63:ENAMETOOLONG 64:EHOSTDOWN
        65:EHOSTUNREACH 66:ENOTEMPTY 67:EPROCLIM 68:EUSERS 69:EDQUOT 70:ESTALE 71:EREMOTE 72:EBADRPC 73:ERPCMISMATCH
        74:EPROGUNAVAIL 75:EPROGMISMATCH 76:EPROCUNAVAIL 77:ENOLCK 78:ENOSYS 79:EFTYPE 80:EAUTH 81:ENEEDAUTH 82:EPWROFF
        83:EDEVERR 84:EOVERFLOW 85:EBADEXEC 86:EBADARCH 87:ESHLIBVERS 88:EBADMACHO 89:ECANCELED 90:EIDRM 91:ENOMSG
        92:EILSEQ 93:ENOATTR 94:EBADMSG 95:EMULTIHOP 96:ENODATA 97:ENOLINK 98:ENOSR 99:ENOSTR 100:EPROTO 101:ETIME
        102:EOPNOTSUPP 103:ENOPOLICY 104:ENOTRECOVERABLE 105:EOWNERDEAD 106:EQFULL 107:ENOTCAPABLE/ELAST
        """;

    /// <summary>
    /// The same for Windows: those of its C library, as in CRuby, and Windows' own numbers for what only sockets have. The library has a number of its own for EWOULDBLOCK, and CRuby a class.
    /// Here it is the class of EAGAIN as on other systems, because Ruby code rescues either of them.
    /// </summary>
    const string WindowsErrnoNames = """
        0:NOERROR 1:EPERM 2:ENOENT 3:ESRCH 4:EINTR 5:EIO 6:ENXIO 7:E2BIG 8:ENOEXEC 9:EBADF 10:ECHILD
        11:EAGAIN/EWOULDBLOCK 12:ENOMEM 13:EACCES 14:EFAULT 16:EBUSY 17:EEXIST 18:EXDEV 19:ENODEV 20:ENOTDIR 21:EISDIR
        22:EINVAL 23:ENFILE 24:EMFILE 25:ENOTTY 27:EFBIG 28:ENOSPC 29:ESPIPE 30:EROFS 31:EMLINK 32:EPIPE 33:EDOM 34:ERANGE
        36:EDEADLK/EDEADLOCK 38:ENAMETOOLONG 39:ENOLCK 40:ENOSYS 41:ENOTEMPTY 42:EILSEQ 100:EADDRINUSE 101:EADDRNOTAVAIL
        102:EAFNOSUPPORT 103:EALREADY 104:EBADMSG 105:ECANCELED 106:ECONNABORTED 107:ECONNREFUSED 108:ECONNRESET 109:EDESTADDRREQ
        110:EHOSTUNREACH 111:EIDRM 112:EINPROGRESS 113:EISCONN 114:ELOOP 115:EMSGSIZE 116:ENETDOWN 117:ENETRESET 118:ENETUNREACH
        119:ENOBUFS 120:ENODATA 121:ENOLINK 122:ENOMSG 123:ENOPROTOOPT 124:ENOSR 125:ENOSTR 126:ENOTCONN 127:ENOTRECOVERABLE
        128:ENOTSOCK 129:ENOTSUP 130:EOPNOTSUPP 132:EOVERFLOW 133:EOWNERDEAD 134:EPROTO 135:EPROTONOSUPPORT 136:EPROTOTYPE
        137:ETIME 138:ETIMEDOUT 139:ETXTBSY 10044:ESOCKTNOSUPPORT 10046:EPFNOSUPPORT 10058:ESHUTDOWN 10059:ETOOMANYREFS
        10064:EHOSTDOWN 10067:EPROCLIM 10068:EUSERS 10069:EDQUOT 10070:ESTALE 10071:EREMOTE
        """;

    /// <summary>Those that Linux does not have.</summary>
    const string ForeignErrnoNames = """
        EAUTH EBADARCH EBADEXEC EBADMACHO EBADRPC ECAPMODE EDEVERR EDOOFUS EIPSEC ELAST ENEEDAUTH ENOATTR ENOPOLICY
        ENOTCAPABLE EPROCLIM EPROCUNAVAIL EPROGMISMATCH EPROGUNAVAIL EPWROFF EQFULL ERPCMISMATCH ESHLIBVERS
        """;

    static readonly Dictionary<long, RClass> errnoClasses = [];

    static void BootErrno()
    {
        errnoClasses.Clear();
        var errno = Cl("Errno", null, true);
        var sys = Cl("SystemCallError", CStandardError);
        foreach (var entry in (OperatingSystem.IsMacOS() ? MacErrnoNames : OperatingSystem.IsBrowser() ? BrowserErrnoNames : OperatingSystem.IsWindows() ? WindowsErrnoNames : ErrnoNames).Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':');
            long number = long.Parse(parts[0]);
            var names = parts[1].Split('/');
            var c = errnoClasses[number] = new RClass("Errno::" + names[0], sys);
            c.K["Errno"] = number;
            foreach (var n in names)
                errno.K[n] = c;
        }
        if (OperatingSystem.IsWindows())
            errnoClasses[WindowsCalls.WouldBlock] = errnoClasses[SystemCalls.Again];
        // every name exists everywhere: those that the system does not have are Errno::NOERROR
        foreach (var n in ForeignErrnoNames.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            if (!errno.K.ContainsKey(n))
                errno.K[n] = errnoClasses[0];
        if (!ThisSystem.LikeLinux)
            foreach (var entry in ErrnoNames.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                foreach (var n in entry[(entry.IndexOf(':') + 1)..].Split('/'))
                    if (!errno.K.ContainsKey(n))
                        errno.K[n] = errnoClasses[0];

        // SystemCallError.new(2) makes an Errno::ENOENT
        DN(Sing(sys), "new", (s, b, a) =>
        {
            if (s.O == sys)
            {
                if (a.Length is 0 or > 3)
                    throw ArgErr(a.Length, "1..3");
                if (a.Length == 1 && !a[0].IsNil && TryStr(a[0]) == null)
                    a = [Nil, a[0]];
                if (a.Length > 1 && !a[1].IsNil && errnoClasses.TryGetValue(ToLong(a[1]), out var c))
                    return Send(c, "new", a.Length > 2 ? [a[0], a[2]] : [a[0]]);
            }
            return CClass.M["new"].CallN(s, b, a);
        });
        D1(Sing(sys), "===", (s, a) =>
            ClassOf(a).Is((RClass)s.O)
            || s.O != sys
                && ClassOf(a).Is(sys)
                && TryConst((RClass)s.O, "Errno", out var mine)
                && Eq(mine, IvAt(a, "@__errno"))
        );
        DN(sys, "initialize", (s, b, a) =>
        {
            Value number = Nil;
            if (TryConst(ClassOf(s).Real(), "Errno", out var known) && IsI(known))
                number = a.Length <= 2 ? known : throw ArgErr(a.Length, "0..2");
            else if (a.Length > 1)
            {
                number = a[1].IsNil ? Nil : ToLong(a[1]);
                a = [a[0], .. a[2..]];
            }
            var text = new RString(number.IsNil ? "unknown error" : SystemCalls.Message((int)number.N));
            if (a.Length > 1 && !a[1].IsNil)
                Add(" @ ", a[1].O as RString ?? new RString(ToS(a[1])));
            if (a.Length > 0 && !a[0].IsNil)
                Add(" - ", ToStr(a[0]));
            IvPut((RObject)s.O, "@__msg", text);
            IvPut((RObject)s.O, "@__errno", number);
            return s;

            void Add(string between, RString part)
            {
                var both = REnc.Compatible(text, part) ?? part.Enc;
                text = new RString([.. text.Sp, .. System.Text.Encoding.ASCII.GetBytes(between), .. part.Sp]) { Enc = both };
            }
        });
        D0(sys, "errno", s => IvAt(s, "@__errno"));
    }

    /// <summary>The Errno exception for an error number.</summary>
    /// <param name="detail">Where it happened, in CRuby's words: the function, " - " and the file name.</param>
    internal static RubyError SystemError(int number, string detail)
    {
        var type = errnoClasses.GetValueOrDefault(number, (RClass)CObject.K["SystemCallError"].O);
        var e = Err(type, "");
        var text = new RString(SystemCalls.Message(number) + (detail == "" ? "" : " " + detail));
        if (rareEncoding is { } rare && !text.Ascii)
            if (rareInUnicode)
                text = Converted(text, rare);
            else
                text.Enc = rare;
        IvPut(e.Exc, "@__msg", text);
        IvPut(e.Exc, "@__errno", (long)number);
        return e;
    }

    static Dictionary<int, string> linuxErrors;

    /// <summary>For code in C, which has the error numbers of Linux on every system: the exception for one.</summary>
    internal static Value LinuxError(int number, Value message)
    {
        if (ThisSystem.LikeLinux)
            return Send(CObject.K["SystemCallError"], "new", message, number);
        linuxErrors ??= ErrnoNames.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':', '/')).ToDictionary(e => int.Parse(e[0]), e => e[1]);
        return linuxErrors.TryGetValue(number, out var name) ? Send(((RClass)CObject.K["Errno"].O).K[name], "new", message) : Send(CObject.K["SystemCallError"], "new", message);
    }

    internal static RubyError SystemError(Exception e, string detail) => SystemError(ErrorNumber(e), detail);

    /// <summary>The number of the system error that an exception of .NET's file methods stands for.</summary>
    internal static int ErrorNumber(Exception e) =>
        e switch
        {
            System.ComponentModel.Win32Exception known when OperatingSystem.IsWindows() => FromWindows(known.NativeErrorCode),
            FileNotFoundException or DirectoryNotFoundException or ArgumentException => OperatingSystem.IsBrowser() ? 44 : 2, // ENOENT; the argument is an empty name
            PathTooLongException => SystemCalls.NameTooLong,
            IOException { HResult: > 0 } => e.HResult,
            UnauthorizedAccessException => e.InnerException is IOException { HResult: > 0 } cause ? cause.HResult : 13, // EACCES
            IOException when OperatingSystem.IsWindows() => FromWindows(e.HResult & 0xFFFF),
            _ => 5, // EIO
        };

    static int FromWindows(int error) =>
        error switch
        {
            2 or 3 or 161 => 2, // ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND, ERROR_BAD_PATHNAME: ENOENT
            5 => 13, // ERROR_ACCESS_DENIED: EACCES
            4 => 24, // ERROR_TOO_MANY_OPEN_FILES: EMFILE
            6 => 9, // ERROR_INVALID_HANDLE: EBADF
            17 => 18, // ERROR_NOT_SAME_DEVICE: EXDEV
            32 or 33 => 13, // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION: EACCES
            53 or 67 => 2, // ERROR_BAD_NETPATH, ERROR_BAD_NET_NAME: ENOENT
            80 or 183 => 17, // ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS: EEXIST
            109 or 232 or 233 => 32, // ERROR_BROKEN_PIPE, ERROR_NO_DATA, ERROR_PIPE_NOT_CONNECTED: EPIPE
            112 => 28, // ERROR_DISK_FULL: ENOSPC
            87 or 123 => 22, // ERROR_INVALID_PARAMETER, ERROR_INVALID_NAME: EINVAL
            145 => 41, // ERROR_DIR_NOT_EMPTY: ENOTEMPTY
            206 => SystemCalls.NameTooLong, // ERROR_FILENAME_EXCED_RANGE
            267 => 20, // ERROR_DIRECTORY: ENOTDIR
            1314 => 1, // ERROR_PRIVILEGE_NOT_HELD: EPERM
            1921 => SystemCalls.TooManyLinks, // ERROR_CANT_RESOLVE_FILENAME
            _ => 5, // EIO
        };

    /// <summary>Runs something that uses files, and turns its failure into an Errno exception.</summary>
    static T Files<T>(string detail, Func<T> f)
    {
        try
        {
            return f();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            throw SystemError(e, detail);
        }
    }

    static void Files(string detail, Action f) =>
        Files(detail, () =>
        {
            f();
            return 0;
        });
}
