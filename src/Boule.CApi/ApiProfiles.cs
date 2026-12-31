using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Profilers: jobs that run soon, the frames of a stack, and what each thread has for an extension. The rest is in c/profile.c
public static unsafe partial class Api
{
    /// <summary>The numbers of all threads of Ruby and more, which C can read at any time: see SharedMemory.</summary>
    public static long boule_shared() => (long)SharedMemory.Start();

    /// <summary>The jobs of one extension.</summary>
    sealed class Jobs(Extension code, nint run)
    {
        ThreadObj on; // where they are about to run

        /// <summary>Runs them soon in the thread with this number, or in the main thread if Ruby has none with it. Any thread may call this.</summary>
        internal void Want(long number)
        {
            var thread = ThreadObj.Numbered(number);
            lock (this)
            {
                if (on is { Ended: false })
                    return;
                on = thread;
            }
            thread.Interrupt(new ThreadObj.Job(Run, ends =>
            {
                if (!ends)
                    Want(0); // the jobs after the one that raised something
            }));
        }

        void Run()
        {
            lock (this)
                on = null;
            code.Run(run);
        }
    }

    static readonly List<Jobs> jobs = [];

    /// <param name="run">A function that runs all jobs that are wanted.</param>
    /// <returns>A number for boule_want_jobs.</returns>
    public static int boule_add_jobs(long run)
    {
        lock (jobs)
        {
            jobs.Add(new((Extension)Handles.Code, (nint)run));
            return jobs.Count - 1;
        }
    }

    /// <param name="thread">What the system calls it, or 0 for the one that calls this.</param>
    public static void boule_want_jobs(int number, long thread)
    {
        Jobs wanted;
        lock (jobs)
            wanted = jobs[number];
        wanted.Want(thread);
    }

    static readonly Dictionary<ProfiledCode, FrameObj> frames = [];

    /// <summary>A method or other code as C sees it. There is only one for each, which stays, since profilers count with their addresses.</summary>
    sealed class FrameObj(ProfiledCode code) : RObject(CObject)
    {
        internal readonly ProfiledCode Code = code;
    }

    static int Frames(IReadOnlyList<RubyFrame> all, int start, int limit, long buffer, long lines)
    {
        int n = 0;
        for (int i = Math.Max(start, 0); i < all.Count && n < limit; i++, n++)
        {
            var code = ProfiledCode.Of(all[i]);
            FrameObj frame;
            lock (frames)
                if (!frames.TryGetValue(code, out frame))
                    Handles.KeepForever(frames[code] = frame = new(code));
            ((long*)buffer)[n] = ToC(frame);
            if (lines != 0)
                ((int*)lines)[n] = code.BuiltIn ? 0 : all[i].Line;
        }
        return n;
    }

    public static int rb_profile_frames(int start, int limit, long buffer, long lines) => ThreadObj.Known == null ? 0 : Frames(Backtrace.Current(0), start, limit, buffer, lines);

    public static int rb_profile_thread_frames(long thread, int start, int limit, long buffer, long lines)
    {
        var t = (ThreadObj)ToRuby(thread).O;
        List<RubyFrame> all;
        using (new Outside())
            all = t.Ended ? [] : t.Frames() ?? [];
        return Frames(all, start, limit, buffer, lines);
    }

    /// <param name="what">In the order of profile.c.</param>
    public static long boule_profile_frame(long frame, int what)
    {
        if (ToRuby(frame).O is not FrameObj { Code: var c })
            return Qnil;
        static long Named(string s) => s == null ? Qnil : ToC(V(s));
        return what switch
        {
            0 => c.BuiltIn ? Qnil : Named(c.File),
            1 => c.BuiltIn ? Named("<cfunc>") : Named(c.AbsoluteFile),
            2 => c.BuiltIn ? Qnil : Named(c.ShortLabel),
            3 => c.BuiltIn ? Qnil : Named(c.BaseLabel),
            4 => Named(c.Label),
            5 => c.FirstLine is { } line ? ToC(line) : Qnil,
            6 => Named(c.ClassPath),
            7 => c.OfSingleton ? Qtrue : Qfalse,
            8 => Named(c.Method),
            _ => Named(c.QualifiedMethod),
        };
    }

    const int MostSpecificKeys = 8; // as in CRuby
    static int specificKeys;
    static readonly ConditionalWeakTable<RBasic, long[]> specifics = [];

    public static int rb_internal_thread_specific_key_create() =>
        Interlocked.Increment(ref specificKeys) is var n && n <= MostSpecificKeys ? n - 1
        : throw Err((RClass)CObject.K["ThreadError"].O, $"rb_internal_thread_specific_key_create() is called more than {MostSpecificKeys} times");

    static ref long Specific(long thread, int key) => ref specifics.GetValue(ToRuby(thread).O, _ => new long[MostSpecificKeys])[key];

    public static long rb_internal_thread_specific_get(long thread, int key) => Specific(thread, key);

    public static void rb_internal_thread_specific_set(long thread, int key, long data) => Specific(thread, key) = data;
}

/// <summary>
/// Memory that C reads in the handler of a signal, where it can call nothing of .NET: first the number of the thread that runs a dfree or 0, then the
/// address of more memory like this or 0, then the numbers of threads, with 0 in the free places.
/// </summary>
static unsafe class SharedMemory
{
    const int Length = 512; // as in profile.c
    static readonly Lock changes = new();
    static long* first;

    [ThreadStatic]
    static long own;

    internal static long* Start()
    {
        lock (changes)
        {
            if (first != null)
                return first;
            first = New();
        }
        ThreadObj.Watch(Change); // without the lock, since a thread that begins has them in the other order
        return first;
    }

    /// <summary>Says in which thread a dfree begins, or that it has ended.</summary>
    internal static void SetFreeing(bool begins)
    {
        if (first != null)
            Volatile.Write(ref *first, begins ? own != 0 ? own : own = ThreadObj.OwnId() : 0);
    }

    static long* New() => (long*)NativeMemory.AllocZeroed(Length, sizeof(long));

    static void Change(long number, bool begins)
    {
        lock (changes)
            for (var part = first; ; part = (long*)part[1])
            {
                for (int i = 2; i < Length; i++)
                    if (part[i] == (begins ? 0 : number))
                    {
                        Volatile.Write(ref part[i], begins ? number : 0);
                        return;
                    }
                if (part[1] == 0)
                {
                    if (!begins)
                        return;
                    Volatile.Write(ref part[1], (long)New());
                }
            }
    }
}
