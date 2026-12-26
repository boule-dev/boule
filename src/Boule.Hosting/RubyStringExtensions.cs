namespace Boule;

/// <summary>What a RubyString needs the engine for.</summary>
public static class RubyStringExtensions
{
    /// <summary>The same object, for calling Ruby's methods, such as <c>AsValue().Call("upcase!")</c>.</summary>
    public static RubyValue AsValue(this RubyString text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ = RubyEngine.Shared; // a RubyString can be older than the engine, a RubyValue cannot
        return new(text.Inner);
    }
}
