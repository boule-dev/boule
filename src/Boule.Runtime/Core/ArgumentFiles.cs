namespace Boule.Runtime;

/// <summary>
/// Kernel#gets, readline and readlines. They read the files that ARGV names, one after the other and removing the names, or else $stdin.
/// In CRuby this is what ARGF does, which Boule does not have as an object.
/// </summary>
public static partial class RT
{
    enum Source
    {
        Unknown,
        Input, // $stdin, because ARGV was empty at the start
        NextFile,
        File,
    }

    static Source source;
    static Value currentFile;
    static readonly SharedValue currentName = new("-"); // $FILENAME
    static long argumentLines; // of all files

    /// <summary>Makes currentFile the one to read from. False if all have been read.</summary>
    static bool FindArgumentFile()
    {
        var names = CObject.K["ARGV"].O as RArray;
        bool more = names is { Count: > 0 };
        if (more && source is Source.Unknown or Source.Input)
            source = Source.NextFile;
        else if (source == Source.Unknown)
            source = Source.Input;
        if (source == Source.Input)
        {
            currentFile = GvGet("$stdin");
            currentName.Value = "-";
        }
        else if (source == Source.NextFile)
        {
            if (!more)
                return false;
            var name = Send(names, "shift");
            var path = ToPath(name);
            currentFile = path == "-" ? GvGet("$stdin") : new IoObj((RClass)CObject.K["File"].O, OpenFor(name, null, 0));
            currentName.Value = name;
            source = Source.File;
        }
        return true;
    }

    static void LeaveArgumentFile()
    {
        if (currentFile.O != GvGet("$stdin").O)
            Send(currentFile, "close");
        source = Source.NextFile;
    }

    static Value LineOfArguments(Value[] a)
    {
        while (FindArgumentFile())
        {
            var line = currentFile.O is IoObj ? LineOf(FileOf(currentFile), GetsRule(a)) : Send(currentFile, "gets", a);
            if (line.IsNil && source == Source.File)
            {
                LeaveArgumentFile();
                continue;
            }
            if (!line.IsNil)
                lastLineNumber = ++argumentLines;
            return line;
        }
        return Nil;
    }

    static void DefineArgumentFiles()
    {
        Value Next(Value[] a)
        {
            var line = LineOfArguments(a);
            LastLine = line;
            return line;
        }
        DK(CKernel, "gets", (s, b, a) => Next(a));
        DK(CKernel, "readline", (s, b, a) => Next(a) is { IsNil: false } line ? line : throw AtEnd());
        UseMatchOfCaller(CKernel, "gets", "readline");
        DK(CKernel, "readlines", (s, b, a) =>
        {
            LineRuleFor("readlines", a);
            var all = new RArray();
            while (LineOfArguments(a) is { IsNil: false } line)
                all.Push(line);
            return all;
        });
    }
}
