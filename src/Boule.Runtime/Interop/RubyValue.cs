using Boule.Runtime;

namespace Boule;

/// <summary>A Ruby object held by .NET code.</summary>
public sealed class RubyValue : IEquatable<RubyValue>
{
    internal readonly Value Inner;

    internal RubyValue(Value v)
    {
        Inner = v;
    }

    public bool IsNil => Inner.IsNil;

    /// <summary>The name of the object's class, such as <c>"Integer"</c>. Null for an anonymous class.</summary>
    public string ClassName => RT.ClassOf(Inner).Real().Name;

    /// <summary>Calls a public method.</summary>
    /// <exception cref="RubyException">The method raised an exception it did not rescue.</exception>
    public RubyValue Call(string method, params object[] args) =>
        HostCall.Invoke(Inner, method, args, false);

    /// <summary>Calls a public method and converts what it returns; see <see cref="As{T}"/>.</summary>
    public T Call<T>(string method, params object[] args) => Call(method, args).As<T>();

    /// <summary>
    /// Converts to a .NET type. nil becomes null. For an interface such as <c>IList&lt;T&gt;</c> or
    /// <c>IDictionary&lt;K, V&gt;</c>, Array and Hash are passed by reference: both sides see each other's changes. For arrays,
    /// <c>List&lt;T&gt;</c> and <c>Dictionary&lt;K, V&gt;</c> they are copied. <c>object</c> gives the closest .NET equivalent or this RubyValue. Numbers are never truncated.
    /// </summary>
    /// <exception cref="InvalidCastException">The value has no equivalent of type T.</exception>
    public T As<T>() =>
        RT.TryToNet(Inner, typeof(T), out var o) >= 0
            ? (T)(o is RubyValue ? this : o)
            : throw new InvalidCastException(
                $"cannot convert {(IsNil ? "nil" : "Ruby " + (ClassName ?? "object"))} to {typeof(T)}"
            );

    /// <summary>
    /// Implements an interface with this object's public methods. AddItem calls <c>add_item</c>, a
    /// property reads <c>name</c> and writes <c>name=</c>, and a member returning bool may also be <c>empty?</c>. Use
    /// <see cref="RubyNameAttribute"/> for other names.
    /// </summary>
    /// <exception cref="MissingMethodException">Ruby lacks a method, or it takes a different number of arguments.</exception>
    /// <exception cref="NotSupportedException">The interface has generic methods, events, ref or out, or returns a Task.</exception>
    public T Bind<T>()
        where T : class => RubyProxy.Create<T>(Inner, false);

    /// <summary>The result of Ruby's <c>inspect</c>.</summary>
    public string Inspect() => RT.ToS(HostCall.Run(Inner, static v => NameText.Text(RT.Inspect(v))));

    /// <summary>The result of Ruby's <c>to_s</c>.</summary>
    public override string ToString() =>
        RT.ToS(HostCall.Run(Inner, static v => NameText.Text(RT.ToS(v))));

    /// <summary>Compares with Ruby's <c>eql?</c>, the equality Hash keys use.</summary>
    public bool Equals(RubyValue other) =>
        other is not null
        && RT.Truthy(HostCall.Run((Inner, other.Inner), static p => RT.Eql(p.Item1, p.Item2)));

    public override bool Equals(object other) => Equals(other as RubyValue);

    public override int GetHashCode() =>
        (int)HostCall.Run(Inner, static v => (long)RT.HashOf(v)).N;
}
