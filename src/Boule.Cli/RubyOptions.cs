using System.Text;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Cli;

/// <summary>The options of CRuby's `ruby`, from the command line, RUBYOPT, and the first line of a script</summary>
sealed class RubyOptions
{
    /// <summary>What Prism calls the options that change the program, for its field command_line</summary>
    [Flags]
    public enum Wrap : byte
    {
        Split = 1, // -a
        Code = 2, // -e
        Lines = 4, // -l
        Loop = 8, // -n
        Print = 16, // -p
    }

    public sealed class Mistake(string message, string kind = "RuntimeError", string place = "boule") : Exception($"{place}: {message} ({kind})")
    {
        public string Problem => message;
        public string Kind => kind;
        public string Place => place;
    }

    public readonly List<string> Directories = []; // -I
    public readonly List<string> Libraries = []; // -r
    readonly Dictionary<string, bool> categories = []; // of warnings
    public StringBuilder Code; // -e
    public Wrap Wrapped;
    int? warnings; // the level of -W
    bool hasK; // -K
    bool hasWarnings; // -w or -W came in an earlier place, which counts more
    public bool ShowVersion,
        OnlyVersion,
        Help,
        OnlyCheck, // -c
        Search, // -S
        Skip, // -x
        Switches, // -s
        ForDebugger, // Boule's own --debug
        AllowDaemon, // Boule's own --allow-daemon
        Debug; // -d
    bool? frozenStrings,
        gems;
    int? backtraceLimit;
    public string Source, // encodings
        External,
        Internal,
        FieldSeparator, // -F
        InPlace; // -i: what the names of the originals get at the end
    byte[] separator = lineFeed, // $/, by -0; null for the whole file
        endOfLines; // $\, by -l
    static readonly byte[] lineFeed = [(byte)'\n'];
    bool fromEnvironment,
        verbose,
        readsEnvironment = true;

    /// <summary>Reads the options in front of the program's name.</summary>
    /// <returns>What is left</returns>
    public string[] Read(string[] args)
    {
        bool had = hasWarnings;
        try
        {
            return ReadAll(args);
        }
        finally
        {
            hasWarnings = had || warned;
        }
    }

    bool warned;

    /// <summary>-w, -W and -v. Of several, the last one counts, but one in RUBYOPT less than one of the command line.</summary>
    void Warn(int level)
    {
        if (!hasWarnings)
            (warnings, warned) = (level, true);
        categories["deprecated"] = level > 1;
        if (level != 1)
            categories["experimental"] = level > 1;
    }

    string[] ReadAll(string[] args)
    {
        int at = 0;
        for (; at < args.Length && args[at] is ['-', _, ..] and var arg; at++)
        {
            if (arg == "--")
                return args[(at + 1)..];
            if (arg.StartsWith("--"))
                Long(arg[2..], args, ref at);
            else
                Short(arg, args, ref at);
        }
        return args[Math.Min(at, args.Length)..];
    }

    public void ReadEnvironment()
    {
        if (!readsEnvironment || Environment.GetEnvironmentVariable("RUBYOPT") is not { } text)
            return;
        fromEnvironment = true;
        var (before, frozen, withGems, limit) = (categories.ToArray(), frozenStrings, gems, backtraceLimit);
        var given = new Dictionary<string, bool>(helpers);
        var encodings = (Source, External, Internal);
        Source = External = Internal = null;
        var words = text.Split([' ', '\t', '\n', '\v', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
        // where an option starts, the hyphen can be left out
        for (string[] left = words; left.Length > 0; )
        {
            if (!left[0].StartsWith('-'))
                left[0] = "-" + left[0];
            var rest = Read(left);
            if (rest.Length == left.Length)
                break;
            left = rest;
        }
        fromEnvironment = false;
        // the command line counts more
        foreach (var (category, on) in before)
            categories[category] = on;
        foreach (var (library, on) in given)
            helpers[library] = on;
        (frozenStrings, gems, backtraceLimit) = (frozen ?? frozenStrings, withGems ?? gems, limit ?? backtraceLimit);
        (Source, External, Internal) = (encodings.Source ?? Source, encodings.External ?? External, encodings.Internal ?? Internal);
    }

    void Short(string arg, string[] args, ref int at)
    {
        for (int i = 1; i < arg.Length; i++)
        {
            char c = arg[i];
            if (fromEnvironment && "anplchSxeCXF0si".Contains(c))
                throw new Mistake($"invalid switch in RUBYOPT: -{c}");
            string rest = arg[(i + 1)..];
            switch (c)
            {
                case 'a':
                    Wrapped |= Wrap.Split;
                    break;
                case 'n':
                    Wrapped |= Wrap.Loop;
                    break;
                case 'p':
                    Wrapped |= Wrap.Loop | Wrap.Print;
                    break;
                case 'l':
                    Wrapped |= Wrap.Lines;
                    endOfLines = separator;
                    break;
                case 'd':
                    Debug = true;
                    warnings = 2;
                    break;
                case 'v':
                    if (verbose)
                        break;
                    ShowVersion = verbose = true;
                    goto case 'w';
                case 'w':
                    Warn(2);
                    break;
                case 'W' when rest.StartsWith(':'):
                    Category(rest[1..]);
                    return;
                case 'W':
                    bool given = rest is [>= '0' and <= '7', ..];
                    Warn(given ? Math.Min(rest[0] - '0', 2) : 2);
                    i += given ? 1 : 0;
                    break;
                case 'c':
                    OnlyCheck = true;
                    break;
                case 'h':
                    Help = true;
                    return;
                case 'S':
                    Search = true;
                    break;
                case 'x':
                    Skip = true;
                    if (rest != "")
                        ChangeDirectory(rest);
                    return;
                case 'e':
                    Wrapped |= Wrap.Code;
                    (Code ??= new()).Append(Argument(rest, args, ref at) ?? throw new Mistake("no code specified for -e")).Append('\n');
                    return;
                case 'r':
                    if (Argument(rest, args, ref at) is { } library)
                        Libraries.Add(library);
                    return;
                case 'I':
                    if (Argument(rest, args, ref at) is { } directories)
                        // now, because -C can come later
                        Directories.AddRange(directories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(Path.GetFullPath));
                    return;
                case 'C' or 'X':
                    ChangeDirectory(Argument(rest, args, ref at));
                    return;
                case 'F':
                    if (rest != "")
                        FieldSeparator = rest;
                    return;
                case 'E':
                    Encodings(Argument(rest, args, ref at) ?? throw new Mistake("missing argument for -E"));
                    return;
                case 'U':
                    SetInternal("UTF-8");
                    break;
                case 'K':
                    if (rest == "")
                        return;
                    Source ??= char.ToLowerInvariant(rest[0]) switch
                    {
                        'u' => "UTF-8",
                        'e' => "EUC-JP",
                        's' => "Windows-31J",
                        'n' or 'a' => "ASCII-8BIT",
                        _ => null,
                    };
                    External ??= Source;
                    hasK = true;
                    i++;
                    break;
                case '0':
                    i += RecordSeparatorOf(rest);
                    break;
                case '\r': // of a line that ends as in Windows
                    break;
                case 's':
                    Switches = true;
                    break;
                case 'i':
                    InPlace = rest;
                    return;
                case 'y':
                    throw new Mistake($"-{c} is not in Boule yet");
                default:
                    throw new Mistake($"invalid option -{c}  (-h will show valid options)");
            }
        }
    }

    static string Argument(string rest, string[] args, ref int at) => rest != "" ? rest : at + 1 < args.Length ? args[++at] : null;

    static void ChangeDirectory(string to)
    {
        if (string.IsNullOrEmpty(to))
            throw new Mistake("Can't chdir", "fatal");
        if (!RT.TryChangeDirectory(to))
            throw new Mistake($"Can't chdir to {to}", "fatal");
    }

    void Category(string name)
    {
        name = name.ToLowerInvariant();
        bool on = !name.StartsWith("no-");
        if (!on)
            name = name[3..];
        if (name is "deprecated" or "experimental" or "performance" or "strict_unused_block")
            categories[name] = on;
        else
            Console.Error.WriteLine($"boule: warning: unknown warning category: '{name}'");
    }

    /// <summary>-0 with up to three octal digits</summary>
    /// <returns>How many characters belong to it</returns>
    int RecordSeparatorOf(string rest)
    {
        int size = 0;
        while (size < Math.Min(3, rest.Length) && rest[size] is >= '0' and <= '7')
            size++;
        int number = size == 0 ? 0 : Convert.ToInt32(rest[..size], 8);
        // -00 reads paragraphs, and -0777 the whole file at once
        separator = number > 255 ? null : number == 0 && size > 0 ? [] : [(byte)number];
        return size;
    }

    void Encodings(string names)
    {
        var parts = names.Split(':');
        if (parts.Length > 2)
            throw new Mistake($"extra argument for -E: {parts[2]}");
        if (parts[0] != "" || parts.Length == 1)
            SetExternal(parts[0]);
        if (parts.Length > 1 && parts[1] != "")
            SetInternal(parts[1]);
    }

    void SetExternal(string name) => SetOnce(ref External, name, "default_external");

    void SetInternal(string name) => SetOnce(ref Internal, name, "default_internal");

    static void SetOnce(ref string to, string name, string what)
    {
        if (to == null)
            to = name;
        else if (!to.Equals(name, StringComparison.OrdinalIgnoreCase))
            throw new Mistake($"{what} already set to {to}");
    }

    void Long(string arg, string[] args, ref int at)
    {
        int equals = arg.IndexOf('=');
        string name = equals < 0 ? arg : arg[..equals],
            value = equals < 0 ? null : arg[(equals + 1)..];
        if (value == null && (name.StartsWith("enable-") || name.StartsWith("disable-")))
            (name, value) = (name[..name.IndexOf('-')], name[(name.IndexOf('-') + 1)..]);
        if (fromEnvironment && name is ("copyright" or "version" or "help" or "dump"))
            throw new Mistake($"invalid switch in RUBYOPT: --{arg}");
        switch (name)
        {
            case "debug" when value == null:
                if (fromEnvironment)
                    Debug = true;
                else
                    ForDebugger = true;
                break;
            case "allow-daemon" when value == null:
                AllowDaemon = true;
                break;
            case "no-rbs-checks" when value == null:
                Compiler.RbsChecks = false;
                break;
            case "no-rbs-checks":
                Compiler.UncheckedGems.Add(value != "" ? value : throw new Mistake("missing gem name for --no-rbs-checks="));
                break;
            case "version" when value == null:
                ShowVersion = OnlyVersion = true;
                break;
            case "verbose" when value == null:
                verbose = true;
                warnings = 2;
                break;
            case "help" when value == null:
                Help = true;
                break;
            case "enable" or "disable":
                foreach (string feature in Value(args, ref at).Split(','))
                    Feature(feature, name == "enable");
                break;
            case "encoding":
                Encodings(Value(args, ref at));
                break;
            case "external-encoding":
                SetExternal(Value(args, ref at));
                break;
            case "internal-encoding":
                SetInternal(Value(args, ref at));
                break;
            // these choose how CRuby runs a program, not what it does
            case "jit" or "yjit" or "zjit" or "parser" or "crash-report":
            case var _ when name.StartsWith("yjit-") || name.StartsWith("zjit-"):
                if (name is "parser" or "crash-report")
                    Value(args, ref at);
                break;
            case "backtrace-limit":
                if (!long.TryParse(Value(args, ref at), out long limit) || limit < -1)
                    throw new Mistake("wrong limit for backtrace length");
                backtraceLimit = (int)Math.Min(limit, int.MaxValue / 2);
                break;
            case "copyright" or "dump" or "debug" or "yydebug":
                throw new Mistake($"--{arg} is not in Boule");
            default:
                throw new Mistake($"invalid option --{arg}  (-h will show valid options)");
        }

        string Value(string[] args, ref int at) =>
            value is not (null or "") ? value : (value == null && at + 1 < args.Length ? args[++at] : throw new Mistake($"missing argument for --{name}"));
    }

    static readonly string[] features =
    [
        "gems", "error_highlight", "did_you_mean", "syntax_suggest", "rubyopt", "frozen_string_literal", "yjit", "zjit",
    ];

    /// <summary>Whether the libraries that add to error messages are wanted, if the options say so.</summary>
    Dictionary<string, bool> helpers = [];

    /// <param name="given">May be shortened, each of its words too</param>
    void Feature(string given, bool on)
    {
        switch (features.Concat(["jit", "all"]).FirstOrDefault(f => Matches(f, given)))
        {
            case "gems":
                gems = on;
                break;
            case "rubyopt":
                readsEnvironment = on;
                break;
            case "frozen_string_literal":
                frozenStrings = on;
                break;
            case ("error_highlight" or "did_you_mean" or "syntax_suggest") and var library:
                helpers[library] = on;
                break;
            case "all":
                gems = frozenStrings = readsEnvironment = on;
                helpers["error_highlight"] = helpers["did_you_mean"] = helpers["syntax_suggest"] = on;
                break;
            case null:
                Console.Error.WriteLine($"boule: warning: unknown argument for --{(on ? "enable" : "disable")}: '{given}'");
                Console.Error.WriteLine($"boule: warning: features are [{string.Join(", ", features)}].");
                break;
        }

        static bool Matches(string name, string given)
        {
            var words = name.Split('_');
            var parts = given.ToLowerInvariant().Split('-', '_');
            return parts.Length <= words.Length && parts.Zip(words).All(p => p.First != "" && p.Second.StartsWith(p.First));
        }
    }

    /// <summary>For -s: `--name=value` in front of the other arguments sets $_name, and `-x` sets $x to true.</summary>
    /// <returns>The other arguments</returns>
    public static string[] SetGlobals(string[] args)
    {
        int at = 0;
        for (; at < args.Length && args[at].StartsWith('-'); at++)
        {
            if (args[at] == "--")
                return args[(at + 1)..];
            var parts = args[at][1..].Split('=', 2);
            if (!parts[0].All(c => c is '-' or '_' || char.IsAsciiLetterOrDigit(c)))
                throw new Mistake($"invalid name for global variable - -{parts[0]}", "NameError");
            RT.GvSet("$" + parts[0].Replace('-', '_'), parts.Length > 1 ? new RString(parts[1]) : true);
        }
        return args[at..];
    }

    /// <summary>
    /// Finds the program for -S: in RUBYPATH and PATH as CRuby does, but not one that is no Ruby program, such as the shell scripts with which rbenv starts
    /// those of a CRuby. Then among those of the gems that Boule has installed, which need not be in PATH, and those that it comes with.
    /// </summary>
    public static string Find(string name)
    {
        if (name.Contains('/'))
            return name;
        var found = $"{Environment.GetEnvironmentVariable("RUBYPATH")}{Path.PathSeparator}{Environment.GetEnvironmentVariable("PATH")}"
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name))
            .Where(File.Exists)
            .ToList();
        return found.Append(Path.Combine(GemHome(), "bin", name)).Append(ProgramOfBoule(name)).FirstOrDefault(f => File.Exists(f) && MayBeRuby(f)) ?? found.FirstOrDefault() ?? name;
    }

    static bool MayBeRuby(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var start = new byte[4096]; // of a large program for the system this is enough
            var read = start.AsSpan(0, stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false));
            return !read.Contains((byte)0) && new RubyOptions().BeginOf(read) >= 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Where `boule gem install` puts gems, as Gem.dir says, which cannot be asked yet.</summary>
    static string GemHome()
    {
        if (Environment.GetEnvironmentVariable("GEM_HOME") is { Length: > 0 } given)
            return given;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var place = Path.Combine(home, ".gem");
        if (!Directory.Exists(place))
            place = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share"), "gem");
        return Path.Combine(place, "boule", "4.0.0");
    }

    /// <summary>Where a program is that comes with Boule, such as gem or irb.</summary>
    public static string ProgramOfBoule(string name) => Path.Combine(AppContext.BaseDirectory, "rubygems", "bin", name);

    /// <summary>
    /// Reads the options in the first line of a script, such as `#!/usr/bin/env ruby -w`. If that names another program, or with -x, the script
    /// begins at the first line that names Ruby.
    /// </summary>
    public byte[] ReadFirstLine(byte[] source, string file)
    {
        int begin = BeginOf(source);
        if (begin < 0)
            throw new Mistake("no Ruby script found in input", "LoadError", file);
        var line = LineAt(source, begin);
        if (!line.StartsWith("#!"u8))
            return source;
        string text = Encoding.UTF8.GetString(line[NameOfRuby(line)..]).TrimEnd('\r');
        int options = text.IndexOf(" -", StringComparison.Ordinal);
        if (options >= 0)
        {
            hasWarnings = warned = false; // these count more than the others
            // as in CRuby, only these say something else than the command line
            var (before, frozen, withGems, version) = (categories.ToArray(), frozenStrings, gems, ShowVersion);
            var given = new Dictionary<string, bool>(helpers);
            try
            {
                Read(text[(options + 1)..].Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            }
            catch (Mistake e) when (e.Place == "boule")
            {
                throw new Mistake(e.Problem, e.Kind, file);
            }
            categories.Clear();
            foreach (var (category, on) in before)
                categories[category] = on;
            (frozenStrings, gems, ShowVersion, helpers) = (frozen, withGems, version, given);
        }
        // empty lines instead of what is skipped, so that the others keep their numbers
        int skipped = source.AsSpan(0, begin).Count((byte)'\n');
        return skipped == 0 ? source : [.. Enumerable.Repeat((byte)'\n', skipped), .. source.AsSpan(begin)];
    }

    /// <summary>Where the script begins in its file, or -1 if there is none</summary>
    public int BeginOf(ReadOnlySpan<byte> source)
    {
        if (!Skip && !source.StartsWith("#!"u8))
            return 0;
        for (int at = 0; at < source.Length; )
        {
            var line = LineAt(source, at);
            if (line.StartsWith("#!"u8) && NameOfRuby(line) >= 0)
                return at;
            at += line.Length + 1;
        }
        return -1;
    }

    static ReadOnlySpan<byte> LineAt(ReadOnlySpan<byte> source, int at)
    {
        int length = source[at..].IndexOf((byte)'\n');
        return length < 0 ? source[at..] : source.Slice(at, length);
    }

    static int NameOfRuby(ReadOnlySpan<byte> line)
    {
        int name = line.IndexOf("ruby"u8);
        return name >= 0 ? name : line.IndexOf("boule"u8);
    }

    /// <summary>Sets what a program can see of the options. Boule has to be started.</summary>
    public void Apply()
    {
        var warning = RT.CObject.K["Warning"];
        void Set(string category, bool on) => RT.Send(warning, "[]=", RSymbol.Get(category), on);
        void Global(string name, Value value) => RT.GvSet(name, value);

        if (warnings is { } level)
            Global("$VERBOSE", level == 0 ? RT.Nil : level > 1);
        foreach (var (name, on) in categories)
            Set(name, on);
        if (Debug)
            Global("$DEBUG", true);
        foreach (var (name, encoding) in new[] { ("default_external=", External), ("default_internal=", Internal) })
            if (encoding != null)
                try
                {
                    RT.Send(RT.CObject.K["Encoding"], name, new RString(encoding));
                }
                catch (RubyError)
                {
                    throw new Mistake($"unknown encoding name - {encoding}");
                }
        if (hasK && warnings == 2)
            Console.Error.WriteLine("boule: warning: -K is specified; it is for 1.8 compatibility and may cause odd behavior");
        Value Separator(byte[] bytes) => bytes == null ? RT.Nil : new RString(bytes) { Enc = bytes == lineFeed ? REnc.Utf8 : REnc.Binary };
        if (separator != lineFeed)
            Global("$/", Separator(separator));
        if (Wrapped.HasFlag(Wrap.Lines))
            Global("$\\", Separator(endOfLines));
        if (InPlace != null)
            Global("$-i", new RString(InPlace));
        if (FieldSeparator != null)
            Global("$;", RT.Send(RT.CObject.K["Regexp"], "new", new RString(FieldSeparator)));
        RT.SetSwitches(Wrapped.HasFlag(Wrap.Split), Wrapped.HasFlag(Wrap.Lines), Wrapped.HasFlag(Wrap.Print));
        if (gems == false)
            RT.WithoutGems();
        RT.UseMessageHelpers(library => gems != false && !OnlyCheck && helpers.GetValueOrDefault(library, true));
        Loader.FrozenStrings = frozenStrings;
        Backtrace.Limit = backtraceLimit ?? -1;
        if (Wrapped.HasFlag(Wrap.Loop))
            RT.Send(RT.Main, "require", new RString("boule/last_line"));
    }
}
