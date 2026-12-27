using System.Diagnostics.CodeAnalysis;
using Boule.Runtime;

namespace Boule;

/// <summary>
/// A Ruby String held by .NET code. Unlike a <c>string</c>, which is a frozen String in Ruby, it can be changed, and both
/// languages work on the same object. Several threads can change it: each single operation is safe.
/// </summary>
public sealed class RubyString : IEquatable<RubyString>
{
    readonly RString text;

    internal RubyString(RString s)
    {
        text = s;
        RT.Threads = true; // .NET can use it in any thread
    }

    /// <summary>A new, empty String.</summary>
    public RubyString()
        : this("") { }

    /// <summary>A new String with a copy of the text.</summary>
    public RubyString(string text)
        : this(new RString(text ?? throw new ArgumentNullException(nameof(text)))) { }

    /// <summary>A new String with a copy of the text. null stays null.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator RubyString(string text) => text == null ? null : new(text);

    internal RString Inner
    {
        get
        {
            // made before Ruby was started, when there was no class yet
            text.Class ??= RT.CString;
            return text;
        }
    }

    /// <summary>Whether Ruby has frozen it. Then it cannot be changed any more.</summary>
    public bool IsFrozen => text.Frozen;

    /// <summary>Adds text at the end and returns this object.</summary>
    /// <exception cref="RubyException">The String is frozen.</exception>
    public RubyString Append(string text) => text == null ? this : Append(new RString(text));

    /// <summary>Adds the text of another String at the end and returns this object.</summary>
    /// <exception cref="RubyException">The String is frozen, or the encodings do not go together.</exception>
    public RubyString Append(RubyString other) => other is null ? this : Append(other.Inner);

    RubyString Append(RString other)
    {
        HostCall.Run((Inner, other), static x =>
        {
            RT.Fz(x.Inner);
            RT.StrAppend(x.Inner, x.other);
            return RT.Nil;
        });
        return this;
    }

    /// <summary>The text at this moment.</summary>
    public override string ToString() => text.ToString();

    /// <summary>Compares the text, like Ruby's <c>==</c>.</summary>
    public bool Equals(RubyString other) => other is not null && (text == other.text || RT.StrEq(text, other.text));

    public override bool Equals(object other) => Equals(other as RubyString);

    /// <summary>Changes with the text, so do not change a String that is a key of a dictionary.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(text.Sp);
        return hash.ToHashCode();
    }

    public static bool operator ==(RubyString a, RubyString b) => a is null ? b is null : a.Equals(b);

    public static bool operator !=(RubyString a, RubyString b) => !(a == b);
}
