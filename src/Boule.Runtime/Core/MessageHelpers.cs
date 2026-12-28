namespace Boule.Runtime;

/// <summary>
/// The libraries that add to the messages of errors. CRuby loads them when it starts. Here that waits until there is a message to show or the
/// program uses one of them, because it takes longer than starting does.
/// </summary>
public static partial class RT
{
    /// <summary>Their constants, in the order they are loaded, which is that of CRuby: the last one comes first in the ancestors.</summary>
    static readonly (string Constant, string Library)[] messageHelpers =
    [
        ("ErrorHighlight", "error_highlight"),
        ("DidYouMean", "did_you_mean"),
        ("SyntaxSuggest", "syntax_suggest/core_ext"),
    ];

    static (string Constant, string Library)[] awaitedHelpers = [];

    /// <summary>This thread is loading them.</summary>
    [ThreadStatic]
    static bool loadsHelpers;

    /// <summary>Which of them the program is to have: did_you_mean and so on.</summary>
    public static void UseMessageHelpers(Predicate<string> wanted)
    {
        awaitedHelpers = [.. messageHelpers.Where(h => wanted(h.Library.Split('/')[0]) && File.Exists(InLibrary(h.Library + ".rb")))];
        foreach (var (constant, library) in awaitedHelpers)
            CObject.K[constant] = new Autoload(library);
    }

    static bool IsAwaitedHelper(string library) => awaitedHelpers.Length > 0 && !loadsHelpers && awaitedHelpers.Any(h => h.Library == library);

    /// <summary>Loads them all, since their order counts.</summary>
    static void LoadMessageHelpers()
    {
        if (awaitedHelpers is not { Length: > 0 } awaited || loadsHelpers)
            return;
        loadsHelpers = true;
        // an error can be shown in the middle of something, and what is shown should not depend on this
        var (cell, match, line, outer) = (CallersCell, LastMatch, LastLine, autoloading);
        try
        {
            foreach (var (constant, _) in awaited)
                TryOwnConst(CObject, constant, out _);
        }
        finally
        {
            (CallersCell, LastMatch, LastLine, autoloading) = (cell, match, line, outer);
            loadsHelpers = false;
            awaitedHelpers = [];
        }
    }

    /// <summary>The classes whose detailed_message these libraries replace.</summary>
    static RClass HelpedClass(RClass c)
    {
        foreach (var name in new[] { "NoMethodError", "NameError", "TypeError", "ArgumentError", "KeyError", "LoadError", "SyntaxError", "NoMatchingPatternKeyError" })
            if (CObject.K.TryGetValue(name, out var helped) && c.Is((RClass)helped.O))
                return (RClass)helped.O;
        return null;
    }

    /// <summary>To be called before the message of an error is made.</summary>
    /// <returns>The class whose detailed_message is a new one now, or null.</returns>
    internal static RClass PrepareMessage(RObject error)
    {
        if (awaitedHelpers.Length == 0 || loadsHelpers || HelpedClass(error.Class) is not { } helped)
            return null;
        try
        {
            LoadMessageHelpers();
        }
        catch (RubyError) // the program has changed something that they need. The message is good without them, too
        { }
        return helped;
    }

    /// <summary>For a program that defines a detailed_message of its own.</summary>
    static void PrepareForOverride()
    {
        if (awaitedHelpers.Length > 0 && !loadsHelpers)
            LoadMessageHelpers();
    }

    /// <summary>Exception#detailed_message, unless one of the libraries has just put its own in front.</summary>
    static Value DetailedMessage(Value s, Value[] a)
    {
        if (PrepareMessage((RObject)s.O) is { } helped && helped.Find("detailed_message") is { } method && method.Owner != CException)
        {
            if (Options(ref a) is { } given)
            {
                var keywords = new RHash { IsKw = true };
                keywords.CopyTable(given);
                a = [.. a, keywords];
            }
            return method.Traced().CallN(s, null, a);
        }
        var highlight = Highlight(Options(ref a), false);
        return V(Backtrace.Detailed(Reported(Send(s, "message")), s.O.Class, highlight));
    }

    /// <summary>NameError#local_variables, which did_you_mean uses: those that there were where the name was not found.</summary>
    static Value VariablesAround(RObject error)
    {
        if (IvAt(error, TraceVar).O is not Trace trace || trace.Frames() is not [{ Node: > 0 } frame, ..])
            return new RArray([]);
        string[] names;
        try
        {
            names = frame.Info?.VariablesAt is { } inEval ? inEval(frame.Node)
                : Host.VariablesAt(frame.File, frame.Node, frame.File == Backtrace.MainFile);
        }
        catch (Exception e) when (e is RubyError or IOException or UnauthorizedAccessException) // the file is another one by now
        {
            names = [];
        }
        return new RArray([.. names.Select(n => (Value)RSymbol.Get(n))]);
    }

    static void BootMessageHelpers()
    {
        DA(CException, "detailed_message", 0, 1, (s, b, a) => DetailedMessage(s, a));
        D0(CNameError, "local_variables", s => VariablesAround((RObject)s.O));
        D1(Sing((RClass)CObject.K["Primitive"].O), "node_id", (s, a) =>
            a.O is LocationObj { Frame.Node: var node } ? node > 0 ? (long)node : Nil
            : throw Err(CTypeError, "Thread::Backtrace::Location object expected"));
    }
}
