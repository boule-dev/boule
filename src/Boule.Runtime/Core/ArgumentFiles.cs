namespace Boule.Runtime;

/// <summary>
/// ARGF: the files that some names stand for, one after the other and removing the names, or else $stdin. The names are those in ARGV,
/// except for an object made with ARGF.class.new. Most methods are in prelude.rb.
/// </summary>
public sealed class ArgumentFiles(RClass c) : RObject(c)
{
    internal enum Source
    {
        Unknown,
        Input, // $stdin, because there was no name at the start
        NextFile,
        File,
    }

    internal Source From;

    /// <summary>Null for ARGF itself.</summary>
    internal RArray Own;
    internal RArray Names => Own ?? RT.CObject.K["ARGV"].O as RArray;
    internal Value Current; // the file
    internal Value Name = new RString("-"); // the one of the file
    internal long Lines; // of all files
    internal bool Binary;
    internal Value[] Encodings;

    /// <summary>What the names of the originals get at the end when print and the like overwrite the files; null if they do not.</summary>
    internal string Backup;
    internal Value Writer,
        Before; // $stdout
}

public static partial class RT
{
    /// <summary>ARGF, which Kernel#gets, readline and readlines read from.</summary>
    static ArgumentFiles argumentFiles;

    /// <summary>Makes Current the one to read from. False if all have been read.</summary>
    static bool FindFile(ArgumentFiles all)
    {
        var names = all.Names;
        bool more = names is { Count: > 0 };
        if (more && all.From is ArgumentFiles.Source.Unknown or ArgumentFiles.Source.Input)
            all.From = ArgumentFiles.Source.NextFile;
        else if (all.From == ArgumentFiles.Source.Unknown)
            all.From = ArgumentFiles.Source.Input;
        if (all.From == ArgumentFiles.Source.Input)
        {
            all.Current = GvGet("$stdin");
            all.Name = new RString("-");
        }
        else if (all.From == ArgumentFiles.Source.NextFile)
        {
            if (!more)
                return false;
            var name = Send(names, "shift");
            var path = ToPath(name);
            all.Name = name;
            all.Current = path == "-" ? GvGet("$stdin") : new IoObj((RClass)CObject.K["File"].O, OpenFor(name, null, 0));
            if (path != "-")
            {
                if (all.Backup != null)
                    Overwrite(all, path);
                if (all.Binary)
                    Send(all.Current, "binmode");
                if (all.Encodings != null)
                    Send(all.Current, "set_encoding", all.Encodings);
            }
            all.From = ArgumentFiles.Source.File;
        }
        return true;
    }

    /// <summary>From now on $stdout is a new file with this name. The old one can still be read.</summary>
    static void Overwrite(ArgumentFiles all, string path)
    {
        var files = CObject.K["File"];
        if (all.Backup != "")
            Send(files, "rename", new RString(path), new RString(path + all.Backup));
        else
            Send(files, "delete", new RString(path));
        all.Before = GvGet("$stdout");
        all.Writer = Send(files, "open", new RString(path), new RString("w"));
        GvSet("$stdout", all.Writer);
    }

    static void LeaveFile(ArgumentFiles all)
    {
        if (all.Writer.O is IoObj)
        {
            Send(all.Writer, "close");
            if (GvGet("$stdout").O == all.Writer.O)
                GvSet("$stdout", all.Before);
            all.Writer = Nil;
        }
        if (all.Current.O != GvGet("$stdin").O && !Truthy(Send(all.Current, "closed?")))
            Send(all.Current, "close");
        all.From = ArgumentFiles.Source.NextFile;
    }

    static void CountLines(ArgumentFiles all, long lines) => lastLineNumber = all.Lines = lines;

    /// <param name="how">What to call if $stdin is not an IO.</param>
    static Value LineOf(ArgumentFiles all, Value[] a, string how)
    {
        while (FindFile(all))
        {
            var line = all.Current.O is IoObj ? LineOf(FileOf(all.Current), GetsRule(a)) : Send(all.Current, "public_send", [RSymbol.Get(how), .. a]);
            if (line.IsNil && all.From == ArgumentFiles.Source.File)
            {
                LeaveFile(all);
                continue;
            }
            if (!line.IsNil)
                CountLines(all, all.Lines + 1);
            return line;
        }
        return Nil;
    }

    static void DefineArgumentFiles()
    {
        static ArgumentFiles All(Value v) => (ArgumentFiles)v.O;
        static Value Next(ArgumentFiles all, Value[] a, string how = "gets")
        {
            var last = LastMatch;
            var line = LineOf(all, a, how);
            (LastMatch, LastLine) = (last, line); // $stdin may be an object of the program, whose methods have their own
            return line;
        }
        static Value NextOrEnd(ArgumentFiles all, Value[] a) => Next(all, a, "readline") is { IsNil: false } line ? line : throw AtEnd();

        // a program can give ARGF a method of its own, which Kernel's calls
        static Code Own(string name) => ClassOf(argumentFiles).Find(name) is { } m && m.Owner != argumentFiles.Class.Real() ? m : null;
        DK(CKernel, "gets", (s, b, a) => Own("gets") is { } own ? own.Traced().CallN(argumentFiles, null, a) : Next(argumentFiles, a));
        DK(CKernel, "readline", (s, b, a) => Own("readline") is { } own ? own.Traced().CallN(argumentFiles, null, a) : NextOrEnd(argumentFiles, a));
        UseMatchOfCaller(CKernel, "gets", "readline");
        DK(CKernel, "readlines", (s, b, a) =>
        {
            LineRuleFor("readlines", a);
            return Send(argumentFiles, "readlines", a);
        });

        var c = new RClass("ArgumentFiles", CObject) { Allocator = k => new ArgumentFiles(k) };
        CObject.K["ArgumentFiles"] = c;
        argumentFiles = new(c);
        DN(c, "initialize", (s, b, a) =>
        {
            All(s).Own = new RArray(a);
            return Nil;
        });
        D1(c, "initialize_copy", (s, a) =>
        {
            var (to, from) = (All(s), All(a));
            (to.Own, to.From, to.Current, to.Lines, to.Binary, to.Encodings, to.Backup) = (
                new RArray(from.Names?.ToArray() ?? []),
                from.From,
                from.Current,
                from.Lines,
                from.Binary,
                from.Encodings,
                from.Backup
            );
            to.Name = from.Name;
            return s;
        });
        D0(c, "argv", s => All(s).Names is { } names ? names : Nil);
        DK(c, "gets", (s, b, a) => Next(All(s), a));
        DK(c, "readline", (s, b, a) => NextOrEnd(All(s), a));
        UseMatchOfCaller(c, "gets", "readline");
        D0(c, "lineno", s => All(s).Lines);
        D1(c, "lineno=", (s, a) =>
        {
            CountLines(All(s), ToLong(a));
            return a;
        });
        D0(c, "binmode?", s => All(s).Binary);
        D0(c, "inplace_mode", s => All(s).Backup is { } backup ? V(backup) : Nil);
        D1(c, "inplace_mode=", (s, a) =>
        {
            All(s).Backup = Truthy(a) ? Str(ToStr(a)) : null;
            return a;
        });

        // for prelude.rb
        D0(c, "__next", s => FindFile(All(s)));
        D0(c, "__current", s => All(s).Current);
        D0(c, "__name", s => All(s).Name);
        D0(c, "__writer", s => All(s).Writer.O is IoObj ? All(s).Writer : Nil);
        D0(c, "__input?", s => All(s).From == ArgumentFiles.Source.Input);
        D0(c, "__file?", s => All(s).From == ArgumentFiles.Source.File);
        D0(c, "__leave", s =>
        {
            LeaveFile(All(s));
            return Nil;
        });
        D0(c, "__used", s =>
        {
            All(s).From = ArgumentFiles.Source.NextFile;
            return Nil;
        });
        D0(c, "__restart", s =>
        {
            All(s).From = ArgumentFiles.Source.Unknown;
            return Nil;
        });
        D0(c, "__binary", s =>
        {
            All(s).Binary = true;
            return Nil;
        });
        D1(c, "__encodings", (s, a) =>
        {
            All(s).Encodings = ((RArray)a.O).ToArray();
            return Nil;
        });
    }

    /// <summary>Gives ARGF its name, and its class one that is no constant. Called when prelude.rb has added the other methods.</summary>
    static void NameArgumentFiles()
    {
        CObject.K.Remove("ArgumentFiles", out _);
        argumentFiles.Class.Name = "ARGF.class";
        CObject.K["ARGF"] = argumentFiles;
    }
}
