using Boule.Runtime;
using Boule.Verneuil;

namespace Boule;

/// <summary>
/// Runs Ruby inside a .NET program. Ruby's classes, constants and global variables belong to the process, so there is one
/// engine. It may be used from several threads at once; Ruby objects they share need the usual care.
/// </summary>
public sealed class RubyEngine
{
    static readonly Lazy<RubyEngine> shared = new(() => new RubyEngine());

    /// <summary>The engine of this process. The first use starts it.</summary>
    public static RubyEngine Shared => shared.Value;

    RubyEngine()
    {
        RT.EnterFromHost();
        if (RT.Booted) // this program was itself started by the boule command
            return;
        RT.Embedded = true;
        Bootstrap.Boot();
        Bootstrap.LoadPrelude();
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => RT.EndEmbedded();
    }

    /// <summary>
    /// Whether .NET stack traces show the file and line of Ruby methods. Off by default; applies to code compiled from then on,
    /// so set it before loading any. The code runs as fast, but takes longer to compile, because every method is compiled at
    /// once instead of on its first call. Code that uses <c>eval</c> or <c>binding</c> stays without lines,
    /// and so does code with more strings than one assembly can hold.
    /// </summary>
    public bool LineNumbersInStackTraces
    {
        get => Compiler.Symbols;
        set => Compiler.Symbols = value;
    }

    /// <summary>
    /// Whether Ruby methods with an RBS type raise a TypeError when an argument or what they return is not of that type. On by default;
    /// applies to code compiled from then on, so set it before loading any. DLLs built from Ruby projects keep what their project says.
    /// </summary>
    public bool RbsChecks
    {
        get => Compiler.RbsChecks;
        set => Compiler.RbsChecks = value;
    }

    /// <summary>
    /// Runs Ruby code and returns the value of its last expression. Methods, classes and globals it defines stay; its local
    /// variables do not.
    /// </summary>
    /// <param name="code">Ruby source.</param>
    /// <param name="file">The file name shown in backtraces.</param>
    /// <param name="line">The line number of the first line.</param>
    /// <exception cref="RubyException">The code has a syntax error or raised an exception it did not rescue.</exception>
    public RubyValue Eval(string code, string file = "(eval)", int line = 1)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(file);
        return new(
            HostCall.Run(
                (code, file, line),
                static x => RT.Host.CompileString(System.Text.Encoding.UTF8.GetBytes(x.code), "UTF-8", x.file, x.line).Call0(RT.Main, null)
            )
        );
    }

    /// <summary>Runs Ruby code and converts its value; see <see cref="RubyValue.As{T}"/>.</summary>
    public T Eval<T>(string code, string file = "(eval)", int line = 1) =>
        Eval(code, file, line).As<T>();

    /// <summary>Runs a Ruby file, every time it is called.</summary>
    /// <exception cref="RubyException">The file is missing, has a syntax error or raised an exception it did not rescue.</exception>
    public void Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        HostCall.Run(path, static p => RT.LoadFile(p, false));
    }

    /// <summary>Calls a method defined at the top level of a script, or one of Kernel's.</summary>
    /// <exception cref="RubyException">The method raised an exception it did not rescue.</exception>
    public RubyValue Call(string method, params object[] args) =>
        HostCall.Invoke(RT.Main, method, args, true);

    /// <summary>Calls a top-level method and converts what it returns; see <see cref="RubyValue.As{T}"/>.</summary>
    public T Call<T>(string method, params object[] args) => Call(method, args).As<T>();

    /// <summary>
    /// Implements an interface with methods defined at the top level. AddItem calls <c>add_item</c>, a
    /// property reads <c>name</c> and writes <c>name=</c>, and a member returning bool may also be <c>empty?</c>. Use
    /// <see cref="RubyNameAttribute"/> for other names.
    /// </summary>
    /// <exception cref="MissingMethodException">Ruby lacks a method, or it takes a different number of arguments.</exception>
    /// <exception cref="NotSupportedException">The interface has generic methods, events, ref or out, or returns a Task.</exception>
    public T Bind<T>()
        where T : class => RubyProxy.Create<T>(RT.Main, true);

    /// <summary>Reads a global variable, named with its <c>$</c>. nil when it was never set.</summary>
    public RubyValue GetGlobal(string name) => new(HostCall.Run(Checked(name), RT.GvGet));

    /// <summary>
    /// Sets a global variable, named with its <c>$</c>. Numbers, strings (to frozen ones), booleans and null are converted; any other object is
    /// passed by reference, and Ruby can call its public members.
    /// </summary>
    public void SetGlobal(string name, object value) =>
        HostCall.Run(
            (name: Checked(name), value),
            static x =>
            {
                RT.GvSet(x.name, RT.ToRuby(x.value));
                return RT.Nil;
            }
        );

    static string Checked(string name) =>
        name is ['$', _, ..]
            ? name
            : throw new ArgumentException("a global variable's name starts with $", nameof(name));
}
