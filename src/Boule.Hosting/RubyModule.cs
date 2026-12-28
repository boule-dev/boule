using System.ComponentModel;
using System.Diagnostics;
using Boule.Runtime;

namespace Boule.CompilerServices;

/// <summary>
/// What the classes generated for a Ruby project call. DLLs that were built earlier rely on these members: they may gain
/// company, but never change.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RubyModule
{
    readonly RubyLibrary library;
    readonly string path;
    volatile RubyValue self;

    RubyModule(RubyLibrary library, string path)
    {
        (this.library, this.path) = (library, path);
    }

    /// <summary>The Ruby module behind a generated class. Runs no Ruby yet.</summary>
    /// <param name="generated">Any class of the DLL.</param>
    /// <param name="path">Such as <c>Shop::Tax</c>.</param>
    [CompiledCode(1)]
    public static RubyModule Of(Type generated, string path) =>
        new(RubyLibrary.Of(generated.Assembly), path);

    /// <summary>Calls a method, after loading the library's Ruby code if this is the first call into it.</summary>
    /// <exception cref="RubyException">Loading or the method raised an exception it did not rescue.</exception>
    /// <exception cref="InvalidCastException">Ruby returned something else than its type says.</exception>
    [CompiledCode(1), StackTraceHidden]
    public T Call<T>(string method, object[] args) => Convert<T>(method, Invoke(method, args), false);

    /// <summary>Like <see cref="Call{T}"/>, for types such as <c>String?</c>: nil becomes null.</summary>
    [CompiledCode(1), StackTraceHidden]
    public T CallOrNull<T>(string method, object[] args) => Convert<T>(method, Invoke(method, args), true);

    [StackTraceHidden]
    T Convert<T>(string method, RubyValue result, bool nullable)
    {
        bool allowed = !result.IsNil || nullable || typeof(T) == typeof(RubyValue);
        return allowed && RT.TryToNet(result.Inner, typeof(T), out var o) >= 0
            ? (T)o
            : throw new InvalidCastException(
                $"{path}.{method} should return {typeof(T)}, but returned "
                    + (result.IsNil ? "nil" : "a Ruby " + (result.ClassName ?? "object"))
            );
    }

    /// <summary>Calls a method and ignores what it returns.</summary>
    [CompiledCode(1), StackTraceHidden]
    public void Run(string method, object[] args) => Invoke(method, args);

    /// <summary>What to pass for a parameter of type Symbol.</summary>
    [CompiledCode(1)]
    public static object Symbol(string name)
    {
        _ = RubyEngine.Shared; // symbols need their class
        return name == null ? null : new RubyValue(RSymbol.Get(NameText.Plain(name)));
    }

    [StackTraceHidden]
    RubyValue Invoke(string method, object[] args)
    {
        var target = self;
        if (target == null)
        {
            library.Load();
            target = RubyLibrary.Find(path);
            // while the library's own code runs, it may still fail; then the next call has to load it again
            if (library.IsLoaded)
                self = target;
        }
        return HostCall.Invoke(target.Inner, method, args, false);
    }
}
