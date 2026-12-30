using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The system calls and constants for lib/etc.so.rb. Windows has none of them.</summary>
static unsafe class Etc
{
    [DllImport("libc", SetLastError = true)]
    static extern nint sysconf(int name);

    [DllImport("libc", SetLastError = true)]
    static extern nuint confstr(int name, byte* to, nuint size);

    [DllImport("libc", SetLastError = true)]
    static extern nint fpathconf(int file, int name);

    [DllImport("libc", SetLastError = true)]
    static extern int uname(byte* to);

    [DllImport("libc")]
    static extern int getlogin_r(byte* to, nuint size);

    /// <summary>The names that CRuby knows, in its order, each with its number in glibc and in macOS, or - if one does not have it.</summary>
    const string Constants = """
        SC_AIO_LISTIO_MAX 23 42; SC_AIO_MAX 24 43; SC_AIO_PRIO_DELTA_MAX 25 44; SC_ARG_MAX 0 1; SC_ATEXIT_MAX 87 107; SC_BC_BASE_MAX 36 9; SC_BC_DIM_MAX 37 10;
        SC_BC_SCALE_MAX 38 11; SC_BC_STRING_MAX 39 12; SC_CHILD_MAX 1 2; SC_CLK_TCK 2 3; SC_COLL_WEIGHTS_MAX 40 13; SC_DELAYTIMER_MAX 26 45; SC_EXPR_NEST_MAX 42 14;
        SC_HOST_NAME_MAX 180 72; SC_IOV_MAX 60 56; SC_LINE_MAX 43 15; SC_LOGIN_NAME_MAX 71 73; SC_NGROUPS_MAX 3 4; SC_GETGR_R_SIZE_MAX 69 70; SC_GETPW_R_SIZE_MAX 70 71;
        SC_MQ_OPEN_MAX 27 46; SC_MQ_PRIO_MAX 28 75; SC_OPEN_MAX 4 5; SC_ADVISORY_INFO 132 65; SC_BARRIERS 133 66; SC_ASYNCHRONOUS_IO 12 28; SC_CLOCK_SELECTION 137 67;
        SC_CPUTIME 138 68; SC_FSYNC 15 38; SC_IPV6 235 118; SC_JOB_CONTROL 7 6; SC_MAPPED_FILES 16 47; SC_MEMLOCK 17 30; SC_MEMLOCK_RANGE 18 31; SC_MEMORY_PROTECTION 19 32;
        SC_MESSAGE_PASSING 20 33; SC_MONOTONIC_CLOCK 149 74; SC_PRIORITIZED_IO 13 34; SC_PRIORITY_SCHEDULING 10 35; SC_RAW_SOCKETS 236 119; SC_READER_WRITER_LOCKS 153 76;
        SC_REALTIME_SIGNALS 9 36; SC_REGEXP 155 77; SC_SAVED_IDS 8 7; SC_SEMAPHORES 21 37; SC_SHARED_MEMORY_OBJECTS 22 39; SC_SHELL 157 78; SC_SPAWN 159 79; SC_SPIN_LOCKS 154 80;
        SC_SPORADIC_SERVER 160 81; SC_SS_REPL_MAX 241 126; SC_SYNCHRONIZED_IO 14 40; SC_THREAD_ATTR_STACKADDR 77 82; SC_THREAD_ATTR_STACKSIZE 78 83; SC_THREAD_CPUTIME 139 84;
        SC_THREAD_PRIO_INHERIT 80 87; SC_THREAD_PRIO_PROTECT 81 88; SC_THREAD_PRIORITY_SCHEDULING 79 89; SC_THREAD_PROCESS_SHARED 82 90; SC_THREAD_ROBUST_PRIO_INHERIT 247 -;
        SC_THREAD_ROBUST_PRIO_PROTECT 248 -; SC_THREAD_SAFE_FUNCTIONS 68 91; SC_THREAD_SPORADIC_SERVER 161 92; SC_THREADS 67 96; SC_TIMEOUTS 164 95; SC_TIMERS 11 41;
        SC_TRACE 181 97; SC_TRACE_EVENT_FILTER 182 98; SC_TRACE_EVENT_NAME_MAX 242 127; SC_TRACE_INHERIT 183 99; SC_TRACE_LOG 184 100; SC_TRACE_NAME_MAX 243 128;
        SC_TRACE_SYS_MAX 244 129; SC_TRACE_USER_EVENT_MAX 245 130; SC_TYPED_MEMORY_OBJECTS 165 102; SC_VERSION 29 8; SC_V7_ILP32_OFF32 237 -; SC_V7_ILP32_OFFBIG 238 -;
        SC_V7_LP64_OFF64 239 -; SC_V7_LPBIG_OFFBIG 240 -; SC_V6_ILP32_OFF32 176 103; SC_V6_ILP32_OFFBIG 177 104; SC_V6_LP64_OFF64 178 105; SC_V6_LPBIG_OFFBIG 179 106;
        SC_2_C_BIND 47 18; SC_2_C_DEV 48 19; SC_2_CHAR_TERM 95 20; SC_2_FORT_DEV 49 21; SC_2_FORT_RUN 50 22; SC_2_LOCALEDEF 52 23; SC_2_PBS 168 59; SC_2_PBS_ACCOUNTING 169 60;
        SC_2_PBS_CHECKPOINT 175 61; SC_2_PBS_LOCATE 170 62; SC_2_PBS_MESSAGE 171 63; SC_2_PBS_TRACK 172 64; SC_2_SW_DEV 51 24; SC_2_UPE 97 25; SC_2_VERSION 46 17;
        SC_PAGE_SIZE 30 29; SC_PAGESIZE 30 29; SC_THREAD_DESTRUCTOR_ITERATIONS 73 85; SC_THREAD_KEYS_MAX 74 86; SC_THREAD_STACK_MIN 75 93; SC_THREAD_THREADS_MAX 76 94;
        SC_RE_DUP_MAX 44 16; SC_RTSIG_MAX 31 48; SC_SEM_NSEMS_MAX 32 49; SC_SEM_VALUE_MAX 33 50; SC_SIGQUEUE_MAX 34 51; SC_STREAM_MAX 5 26; SC_SYMLOOP_MAX 173 120;
        SC_TIMER_MAX 35 52; SC_TTY_NAME_MAX 72 101; SC_TZNAME_MAX 6 27; SC_XOPEN_CRYPT 92 108; SC_XOPEN_ENH_I18N 93 109; SC_XOPEN_REALTIME 130 111;
        SC_XOPEN_REALTIME_THREADS 131 112; SC_XOPEN_SHM 94 113; SC_XOPEN_STREAMS 246 114; SC_XOPEN_UNIX 91 115; SC_XOPEN_VERSION 89 116; SC_PHYS_PAGES 85 200;
        SC_AVPHYS_PAGES 86 -; SC_NPROCESSORS_CONF 83 57; SC_NPROCESSORS_ONLN 84 58; CS_PATH 0 1; CS_POSIX_V7_ILP32_OFF32_CFLAGS 1132 -; CS_POSIX_V7_ILP32_OFF32_LDFLAGS 1133 -;
        CS_POSIX_V7_ILP32_OFF32_LIBS 1134 -; CS_POSIX_V7_ILP32_OFFBIG_CFLAGS 1136 -; CS_POSIX_V7_ILP32_OFFBIG_LDFLAGS 1137 -; CS_POSIX_V7_ILP32_OFFBIG_LIBS 1138 -;
        CS_POSIX_V7_LP64_OFF64_CFLAGS 1140 -; CS_POSIX_V7_LP64_OFF64_LDFLAGS 1141 -; CS_POSIX_V7_LP64_OFF64_LIBS 1142 -; CS_POSIX_V7_LPBIG_OFFBIG_CFLAGS 1144 -;
        CS_POSIX_V7_LPBIG_OFFBIG_LDFLAGS 1145 -; CS_POSIX_V7_LPBIG_OFFBIG_LIBS 1146 -; CS_POSIX_V7_WIDTH_RESTRICTED_ENVS 5 -; CS_V7_ENV 1149 -;
        CS_POSIX_V6_ILP32_OFF32_CFLAGS 1116 2; CS_POSIX_V6_ILP32_OFF32_LDFLAGS 1117 3; CS_POSIX_V6_ILP32_OFF32_LIBS 1118 4; CS_POSIX_V6_ILP32_OFFBIG_CFLAGS 1120 5;
        CS_POSIX_V6_ILP32_OFFBIG_LDFLAGS 1121 6; CS_POSIX_V6_ILP32_OFFBIG_LIBS 1122 7; CS_POSIX_V6_LP64_OFF64_CFLAGS 1124 8; CS_POSIX_V6_LP64_OFF64_LDFLAGS 1125 9;
        CS_POSIX_V6_LP64_OFF64_LIBS 1126 10; CS_POSIX_V6_LPBIG_OFFBIG_CFLAGS 1128 11; CS_POSIX_V6_LPBIG_OFFBIG_LDFLAGS 1129 12; CS_POSIX_V6_LPBIG_OFFBIG_LIBS 1130 13;
        CS_POSIX_V6_WIDTH_RESTRICTED_ENVS 1 14; CS_V6_ENV 1148 -; CS_GNU_LIBC_VERSION 2 -; CS_GNU_LIBPTHREAD_VERSION 3 -; PC_FILESIZEBITS 13 18; PC_LINK_MAX 0 1; PC_MAX_CANON 1 2;
        PC_MAX_INPUT 2 3; PC_NAME_MAX 3 4; PC_PATH_MAX 4 5; PC_PIPE_BUF 5 6; PC_2_SYMLINKS 20 15; PC_ALLOC_SIZE_MIN 18 16; PC_REC_INCR_XFER_SIZE 14 20; PC_REC_MAX_XFER_SIZE 15 21;
        PC_REC_MIN_XFER_SIZE 16 22; PC_REC_XFER_ALIGN 17 23; PC_SYMLINK_MAX 19 24; PC_CHOWN_RESTRICTED 6 7; PC_NO_TRUNC 7 8; PC_VDISABLE 8 9; PC_ASYNC_IO 10 17; PC_PRIO_IO 11 19;
        PC_SYNC_IO 9 25
        """;

    /// <summary>Those that only musl has. All others have the same numbers as in glibc.</summary>
    const string OnlyMusl = "CS_POSIX_V7_THREADS_CFLAGS 1150 -; CS_POSIX_V7_THREADS_LDFLAGS 1151 -";

    /// <summary>What the C library answers. For no limit it is -1, too, but without an error.</summary>
    static Value Limit(nint answer, string function) =>
        answer != -1 ? (long)answer : Marshal.GetLastPInvokeError() is not 0 and var error ? throw SystemError(error, "- " + function) : Nil;

    static Value Text(int name)
    {
        var room = new byte[128];
        while (true)
        {
            nuint size;
            fixed (byte* to = room)
                size = confstr(name, to, (nuint)room.Length);
            if (size == 0)
                return Marshal.GetLastPInvokeError() is not 0 and var error ? throw SystemError(error, "- confstr") : Nil;
            if (size <= (nuint)room.Length)
                return new RString(room, (int)size - 1) { Enc = REnc.Binary };
            room = new byte[size];
        }
    }

    /// <summary>The name of the system, that of the machine, the release, the version and the processor.</summary>
    static RArray System()
    {
        // struct utsname has arrays of this size, and Linux one more at the end
        int size = OperatingSystem.IsMacOS() ? 256 : 65;
        var all = new byte[6 * size];
        fixed (byte* to = all)
            if (uname(to) != 0)
                throw SystemError(Marshal.GetLastPInvokeError(), "- uname");
        return new([.. Enumerable.Range(0, 5).Select(i =>
        {
            var part = all.AsSpan(i * size, size);
            return new Value(new RString(part[..part.IndexOf((byte)0)].ToArray()) { Enc = REnc.Binary });
        })]);
    }

    /// <summary>Who has logged in at the terminal of this process, or nil.</summary>
    static Value Login()
    {
        const int size = 1024;
        var name = stackalloc byte[size];
        return getlogin_r(name, size) == 0 ? new RString(Marshal.PtrToStringUTF8((nint)name)) : Nil;
    }

    public static void Define()
    {
        var etc = (RClass)CObject.K["Etc"].O;
        var own = Sing(etc);
        if (OperatingSystem.IsWindows())
        {
            Impossible(own, "Windows does not have it", "sysconf", "confstr");
            Impossible(CIO, "Windows does not have it", "pathconf");
            return;
        }
        foreach (var constant in (ThisSystem.Musl ? $"{Constants}; {OnlyMusl}" : Constants).Split(';'))
            if (constant.Trim().Split(' ') is [var name, var linux, var mac] && (OperatingSystem.IsMacOS() ? mac : linux) is not "-" and var number)
                etc.K[name] = long.Parse(number);
        D0(own, "__uname", s => System());
        D0(own, "__login", s => Login());
        D1(own, "__name", (s, name) => NoNull(ToStr(name)));
        D1(own, "__id", (s, number) => (long)ToUInt(number));
        D1(own, "sysconf", (s, name) => Limit(sysconf(ToInt(name)), "sysconf"));
        D1(own, "confstr", (s, name) => Text(ToInt(name)));
        D1(CIO, "pathconf", (s, name) => Limit(fpathconf((int)ToLong(Send(s, "fileno")), ToInt(name)), "fpathconf"));
    }
}
