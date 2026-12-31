namespace Boule.Runtime;

/// <summary>
/// The code of a frame as profilers count it: a block in a method belongs to the method. Two are equal if that is so.
/// </summary>
/// <param name="Label">As backtraces show it, for a method without "block in".</param>
/// <param name="Place">What tells methods with the same label apart, or null.</param>
/// <param name="BuiltIn">Boule comes with it, so that it is a function of C in CRuby.</param>
sealed record ProfiledCode(string File, string Label, string Place, bool BuiltIn)
{
    internal static ProfiledCode Of(RubyFrame f)
    {
        if (f.BuiltIn)
            return new(null, f.Label, null, true);
        int name = f.Label.LastIndexOf(" in ", StringComparison.Ordinal) is >= 0 and var i ? i + 4 : 0;
        bool inMethod = IsMethod(f.Label, name);
        var label = inMethod ? f.Label[name..] : f.Label;
        return new(f.File, label, inMethod ? f.Info?.Place : $"{f.Info?.Node}", false) { InEval = f.InEval, Info = inMethod && name > 0 ? null : f.Info };
    }

    internal bool InEval { get; init; }

    /// <summary>Null if only a block of the method was seen.</summary>
    FrameInfo Info { get; init; }

    int? line;

    // the same method, also seen from one of its blocks, which does not know the line of the method
    public bool Equals(ProfiledCode other) =>
        other != null && File == other.File && Label == other.Label && Place == other.Place && BuiltIn == other.BuiltIn;

    public override int GetHashCode() => HashCode.Combine(File, Label, Place);

    // the others are <main>, <class:Foo> and so on. There can be a method with the name <=>, too
    static bool IsMethod(string label, int name) => !(label[name] == '<' && label.Length > name + 1 && char.IsAsciiLetterLower(label[name + 1]));

    bool InMethod => BuiltIn || IsMethod(Label, Label.LastIndexOf(" in ", StringComparison.Ordinal) is >= 0 and var i ? i + 4 : 0);

    int Start => InMethod ? Label.LastIndexOfAny(['#', '.']) + 1 : 0;

    /// <summary>The name without the class, but with "block in".</summary>
    public string ShortLabel => InMethod ? Label[Start..] : Label;

    public string BaseLabel => InMethod ? Label[Start..] : Label[(Label.LastIndexOf(" in ", StringComparison.Ordinal) is >= 0 and var i ? i + 4 : 0)..];

    public string Method => InMethod ? Label[Start..] : null;

    public string ClassPath => InMethod && Start > 0 ? Label[..(Start - 1)] : null;

    public bool OfSingleton => InMethod && Start > 0 && Label[Start - 1] == '.';

    public string QualifiedMethod => InMethod ? Label : null;

    public string AbsoluteFile => InEval || File is null or "-e" or "-" ? null : RT.RealFile(File);

    /// <summary>Where the method, block or file begins, or null if that is not known. A whole file begins at 0, as in CRuby.</summary>
    public int? FirstLine
    {
        get
        {
            if (BuiltIn)
                return null;
            if (!InEval && Label is "<main>" or "<top (required)>")
                return 0;
            if (line == null && Start > 0 && MethodNamed() is { } m && RT.LineOf(m) is { } at && at.File == File)
                line = at.Line;
            return line ??= Info?.FirstLine is { } first and > 0 ? first : null;
        }
    }

    Code MethodNamed()
    {
        var c = RT.CObject;
        foreach (var name in ClassPath.Split("::"))
            if (!RT.PeekOwnConst(c, name, out var v) || (c = v.O as RClass) == null)
                return null;
        return OfSingleton ? RT.ClassOf(c).Find(Method) : c.Find(Method);
    }
}
