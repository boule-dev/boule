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
        foreach (var entry in ErrnoNames.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':');
            long number = long.Parse(parts[0]);
            var names = parts[1].Split('/');
            var c = errnoClasses[number] = new RClass("Errno::" + names[0], sys);
            c.K["Errno"] = number;
            foreach (var n in names)
                errno.K[n] = c;
        }
        foreach (var n in ForeignErrnoNames.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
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
            var text = number.IsNil ? "unknown error" : Marshal.GetPInvokeErrorMessage((int)number.N);
            if (a.Length > 1 && !a[1].IsNil)
                text += " @ " + ToS(a[1]);
            if (a.Length > 0 && !a[0].IsNil)
                text += " - " + ToStr(a[0]);
            IvPut((RObject)s.O, "@__msg", text);
            IvPut((RObject)s.O, "@__errno", number);
            return Nil;
        });
        D0(sys, "errno", s => IvAt(s, "@__errno"));
    }

    /// <summary>The Errno exception for an error number.</summary>
    /// <param name="detail">Where it happened, in CRuby's words: the function, " - " and the file name.</param>
    internal static RubyError SystemError(int number, string detail)
    {
        var type = errnoClasses.GetValueOrDefault(number, (RClass)CObject.K["SystemCallError"].O);
        var e = Err(type, Marshal.GetPInvokeErrorMessage(number) + (detail == "" ? "" : " " + detail));
        IvPut(e.Exc, "@__errno", (long)number);
        return e;
    }

    internal static RubyError SystemError(Exception e, string detail) => SystemError(ErrorNumber(e), detail);

    /// <summary>The number of the system error that an exception of .NET's file methods stands for.</summary>
    static int ErrorNumber(Exception e) =>
        e switch
        {
            FileNotFoundException or DirectoryNotFoundException or ArgumentException => 2, // ENOENT; the argument is an empty name
            PathTooLongException => 36, // ENAMETOOLONG
            IOException { HResult: > 0 and < 200 } => e.HResult,
            UnauthorizedAccessException => e.InnerException is IOException { HResult: > 0 and < 200 } cause ? cause.HResult : 13, // EACCES
            IOException when OperatingSystem.IsWindows() => (e.HResult & 0xFFFF) switch
            {
                17 => 18, // ERROR_NOT_SAME_DEVICE: EXDEV
                32 or 33 => 13, // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION: EACCES
                80 or 183 => 17, // ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS: EEXIST
                112 => 28, // ERROR_DISK_FULL: ENOSPC
                123 => 22, // ERROR_INVALID_NAME: EINVAL
                145 => 39, // ERROR_DIR_NOT_EMPTY: ENOTEMPTY
                267 => 20, // ERROR_DIRECTORY: ENOTDIR
                _ => 5,
            },
            _ => 5, // EIO
        };

    /// <summary>Runs something that uses files, and turns its failure into an Errno exception.</summary>
    static T Files<T>(string detail, Func<T> f)
    {
        try
        {
            return f();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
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
