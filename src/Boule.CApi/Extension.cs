using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// A C extension that Rilica has compiled to IL, together with c/boule.c: `x.so.dll` stands for the `x.so` of CRuby. The assembly has the functions of C as
/// static methods of its class Exports. It calls <see cref="Api"/> directly.
/// </summary>
sealed unsafe class Extension : ExtensionCode
{
    readonly delegate*<void*, int, int, void*, long, long> method;
    readonly delegate*<void*, long, long, int, void*, long, long> block;
    readonly delegate*<void*, void*, void> data;

    Extension(Type exports)
    {
        method = (delegate*<void*, int, int, void*, long, long>)Function(exports, "boule_call_method");
        block = (delegate*<void*, long, long, int, void*, long, long>)Function(exports, "boule_call_block");
        data = (delegate*<void*, void*, void>)Function(exports, "boule_call_data");
    }

    static nint Function(Type exports, string name)
    {
        var m = exports.GetMethod(name) ?? throw new BadImageFormatException($"{exports.Assembly.Location} has no {name}");
        return m.MethodHandle.GetFunctionPointer();
    }

    /// <summary>Runs Init_x. If the file is no extension that works with this Boule, that is a LoadError: gems then use Ruby code instead.</summary>
    public static void Load(string file)
    {
        nint start,
            initialize;
        Extension code;
        try
        {
            var exports = new Context(file).LoadFromAssemblyPath(file).GetExportedTypes().FirstOrDefault(t => t.Name == "Exports")
                ?? throw new BadImageFormatException("it is no extension for Boule");
            code = new Extension(exports);
            start = Function(exports, "boule_start");
            initialize = Function(exports, "Init_" + Path.GetFileName(file)[..^".so.dll".Length]);
        }
        catch (Exception e) when (IsBroken(e))
        {
            throw Broken(e, file);
        }
        CallFrame.Enter(null);
        Handles.Enter(code);
        try
        {
            ((delegate*<void>)start)();
            ((delegate*<void>)initialize)();
        }
        catch (Exception e) when (IsBroken(e))
        {
            throw Broken(e, file);
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    /// <summary>Not an assembly, one that is missing, or a function that Boule does not have.</summary>
    static bool IsBroken(Exception e) =>
        e is BadImageFormatException or IOException or UnauthorizedAccessException or TypeLoadException or MissingMemberException or OverflowException
        || e is TypeInitializationException or TargetInvocationException && IsBroken(e.InnerException);

    static RubyError Broken(Exception e, string file) => RT.Err(RT.CLoadError, $"{e.Message} - {file}");

    /// <summary>Every extension can have files of its own next to it, but the API is the one that is running.</summary>
    sealed class Context(string file) : AssemblyLoadContext(Path.GetFileName(file))
    {
        readonly string directory = Path.GetDirectoryName(file);

        protected override Assembly Load(AssemblyName name)
        {
            if (Default.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name) is { } loaded)
                return loaded;
            var beside = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(beside) ? Default.LoadFromAssemblyPath(beside) : null;
        }
    }

    internal override void Call(nint function, nint at) => data((void*)function, (void*)at);

    [SkipLocalsInit]
    internal Value Call(nint function, int arity, Value[] a, Value self, Proc given = null)
    {
        CallFrame.Enter(given);
        Handles.Enter(this);
        try
        {
            var values = stackalloc long[a.Length + 1];
            Convert(a, values);
            if (arity == -2)
                values[0] = Api.ToC(new RArray(a));
            return Api.ToRuby(method((void*)function, arity, a.Length, values, Api.ToC(self)));
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    [SkipLocalsInit]
    internal Value CallBlock(nint function, long about, Value[] a, Proc given, Proc outer, CBlock running)
    {
        CallFrame.Enter(outer, running);
        Handles.Enter(this);
        try
        {
            var values = stackalloc long[a.Length + 1];
            Convert(a, values);
            long first = a.Length > 0 ? values[0] : Api.ToC(RT.Nil);
            return Api.ToRuby(block((void*)function, first, about, a.Length, values, Api.ToC(given == null ? RT.Nil : (Value)given)));
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    static void Convert(Value[] a, long* values)
    {
        for (int i = 0; i < a.Length; i++)
            values[i] = Api.ToC(a[i]);
    }
}
