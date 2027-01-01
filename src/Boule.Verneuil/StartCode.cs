using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Lets .NET make the machine code for the start of a large program on other threads. The files in the compile cache are IL, and each method costs time when it runs for the
/// first time: half of the start of Rails. So a run leaves a list of what it has used of those files, and the next run of the same command prepares it all from the beginning,
/// ahead of the program. The list has no code, and nothing depends on it: what is wrong in it is prepared for nothing, and what is missing takes the time that it always did.
/// </summary>
static class StartCode
{
    /// <summary>Fewer files are not worth a list.</summary>
    const int MinFiles = 50;

    /// <summary>In one cache. A program whose first argument is a name or the like would leave ever more.</summary>
    const int MaxLists = 30;

    /// <summary>A server may be killed long after its start, so its list is not left for the end.</summary>
    static readonly TimeSpan watched = TimeSpan.FromMinutes(1);
    static readonly long started = Environment.TickCount64;
    static int files;
    static Timer timer;

    static string directory,
        place;
    static string[] known = [];
    static int next = -1;
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> stepping = new();

    /// <summary>Threads count them, so it may be a little behind.</summary>
    public static int Prepared;

    /// <summary>`rails server` and `rails routes` have a list each, as have the programs after `bundle exec`, but not `rspec a_spec.rb` and `rspec b_spec.rb`.</summary>
    public static string CommandIn(string[] arguments) =>
        string.Join(' ', arguments.TakeWhile(IsWord).Take(arguments is ["exec", ..] ? 3 : 1));

    static bool IsWord(string argument) =>
        argument is { Length: > 0 and <= 40 } && char.IsAsciiLetter(argument[0]) && argument.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    public static void Begin(string cache, string name, int stackSize)
    {
        directory = cache;
        place = Path.Combine(cache, $"start_{name}.txt");
        UsedCode.Watch(watched * 1.2);
        // a third thread makes it slower: they wait for each other in .NET
        int threads = Math.Min(Environment.ProcessorCount / 2, 2);
        if (threads == 0 || !File.Exists(place))
            return;
        try
        {
            known = File.ReadAllLines(place);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        for (int i = 0; i < threads; i++)
            new Thread(Prepare, stackSize) { IsBackground = true, Name = "start code" }.Start();
    }

    /// <summary>
    /// Whether the files may run step by step. In a large program the DLLs are ready when it needs them, or they will be in the next run, which has the list.
    /// </summary>
    public static bool IsSmall => known.Length == 0 && files < MinFiles;

    /// <summary>A file came from the cache.</summary>
    /// <param name="steps">Its DLL, if it runs step by step without that.</param>
    public static void Loaded(string steps)
    {
        if (steps != null && place != null)
            stepping.Enqueue(Path.GetFileName(steps));
        if (Interlocked.Increment(ref files) == MinFiles && place != null)
            timer = new(_ => CompileCache.SaveStart(), null, Math.Max(0, (long)watched.TotalMilliseconds - (Environment.TickCount64 - started)), Timeout.Infinite);
    }

    static void Prepare()
    {
        int i;
        while ((i = Interlocked.Increment(ref next)) < known.Length)
            try
            {
                Prepare(known[i]);
            }
            catch (Exception) { } // a file that was removed or damaged. The program finds out itself if it needs it
    }

    /// <param name="line">The name of a DLL and the numbers of classes in it.</param>
    static void Prepare(string line)
    {
        var parts = line.Split(' ');
        if (parts[0] != Path.GetFileName(parts[0]))
            return;
        var module = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, parts[0])).ManifestModule;
        foreach (var part in parts.AsSpan(1))
        {
            int token = Convert.ToInt32(part, 16);
            var type = module.ResolveType(token);
            // the class with its literals and call sites was defined just before it
            if (module.ResolveType(token - 1) is { TypeInitializer: { } initializer })
                Prepare(initializer);
            const BindingFlags own = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public;
            foreach (var method in (MethodBase[])[.. type.GetConstructors(own), .. type.GetMethods(own)])
                if ((method.MethodImplementationFlags & MethodImplAttributes.Async) == 0) // those are for Fibers
                    Prepare(method);
        }
    }

    static void Prepare(MethodBase method)
    {
        RuntimeHelpers.PrepareMethod(method.MethodHandle); // which does not run anything
        Prepared++;
    }

    /// <summary>After a minute, or when the program ends before that. Whatever goes wrong, the next run only takes longer.</summary>
    public static void Save()
    {
        if (files < MinFiles) // sorting nothing would still cost a small program 2 ms, for the JIT
            return;
        if (UsedCode.Take() is not { } used)
            return;
        var names = new Dictionary<Assembly, string>();
        var list = new StringBuilder();
        Assembly last = null;
        int more = 0;
        foreach (var type in used)
        {
            var assembly = type.Assembly;
            if (!names.TryGetValue(assembly, out var file))
                names[assembly] = file = !assembly.IsDynamic && Path.GetDirectoryName(assembly.Location) == directory ? Path.GetFileName(assembly.Location) : null;
            if (file == null)
                continue;
            if (assembly != last)
                list.Append(last == null ? "" : "\n").Append(file);
            last = assembly;
            list.Append(' ').Append(type.MetadataToken.ToString("x"));
        }
        // the next run is to have all from the DLLs, and then knows what it uses of these
        foreach (var file in stepping.Except(names.Values).ToArray())
        {
            list.Append(list.Length == 0 ? "" : "\n").Append(file);
            more++;
        }
        if (names.Values.Count(f => f != null) + more < MinFiles)
            return;
        var text = list.ToString();
        var written = $"{place}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (new FileInfo(place) is { Exists: true } old)
            {
                var age = DateTime.UtcNow - old.LastWriteTimeUtc;
                // a run that failed early or only printed a help text. After a week the program may really have become so much smaller
                if (text.Length < old.Length / 2 && age < TimeSpan.FromDays(7))
                    return;
                if (text.Length == old.Length && File.ReadAllText(place) == text)
                {
                    if (age > TimeSpan.FromDays(1))
                        old.LastWriteTimeUtc = DateTime.UtcNow; // it is still in use
                    return;
                }
            }
            else
                foreach (var one in new DirectoryInfo(directory).EnumerateFiles("start_*.txt").OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxLists - 1))
                    one.Delete();
            File.WriteAllText(written, text);
            File.Move(written, place, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) // as in CompileCache.Write
        {
            try
            {
                File.Delete(written);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
        }
    }
}
