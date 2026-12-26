using Boule.Runtime;

namespace Boule;

/// <summary>
/// A Ruby exception that nobody rescued. Exceptions thrown by .NET code that Ruby called are not wrapped: they arrive as they
/// were thrown.
/// </summary>
public sealed class RubyException : Exception
{
    internal readonly RObject Exc;
    IReadOnlyList<string> backtrace;

    internal RubyException(RObject exc, Exception inner)
        : base(MessageOf(exc), inner)
    {
        Exc = exc;
    }

    /// <summary>The Ruby exception object.</summary>
    public RubyValue Error => new(Exc);

    /// <summary>The name of the Ruby exception's class, such as <c>"ArgumentError"</c>. Null for an anonymous class.</summary>
    public string ClassName => Exc.Class.Real().Name;

    /// <summary>Where it was raised, innermost first, in Ruby's own format.</summary>
    public IReadOnlyList<string> RubyBacktrace =>
        backtrace ??= Lines(Exc);

    /// <summary>
    /// The Ruby lines an exception passed through, innermost first, in Ruby's own format. Also works for a .NET exception that
    /// went through Ruby code, whose own stack trace names the Ruby methods but not their lines. Empty for any other.
    /// </summary>
    public static IReadOnlyList<string> BacktraceOf(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e is RubyException r ? r.RubyBacktrace
            : RT.ErrorOf(e) is { } o ? Lines(o)
            : [];
    }

    static string[] Lines(RObject e) =>
        RT.BacktraceOf(e)?.Sp.ToArray().Select(RT.ToS).ToArray() ?? [];

    /// <summary>Whether <c>rescue</c> with this class or module would have caught it, such as <c>"StandardError"</c>.</summary>
    public bool IsA(string className) => Exc.Class.Ancestors().Any(c => c.Name == className);

    public override string ToString() =>
        $"{base.ToString()}\n--- Ruby: {ClassName} ---\n   {string.Join("\n   ", RubyBacktrace)}";

    static string MessageOf(RObject e)
    {
        try
        {
            var message = RT.ToS(RT.Send(e, "message"));
            return message == "" && e.Class == RT.CRuntimeError ? "unhandled exception" : message; // from a bare raise
        }
        catch (Exception x) when (x is RubyError or Unwind) // a message method that itself fails
        {
            return RT.ExcMsg(e);
        }
    }
}
