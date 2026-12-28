using System.Reflection;
using System.Reflection.Emit;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Build;

/// <summary>
/// Emits the static classes .NET languages see. Each method passes its arguments to <c>RubyModule</c>, which calls Ruby. They
/// use nothing else of Boule, so that a later version can still run them.
/// </summary>
sealed class PublicTypes
{
    readonly Assembly core;
    readonly Type rubyModule,
        rubyValue,
        rubyString;
    readonly MethodInfo of,
        call,
        callOrNull,
        run,
        symbol,
        typeOf,
        runProgram;
    readonly ConstructorInfo nullable,
        nullableParts,
        nullableContext,
        priority;

    /// <param name="references">
    /// Loads reference assemblies. With those of the running .NET, C# would look for System.String in System.Private.CoreLib,
    /// which programs do not reference.
    /// </param>
    public PublicTypes(MetadataLoadContext references)
    {
        core = references.CoreAssembly;
        var boule = references.LoadFromAssemblyName("Boule.Hosting");
        var runtime = references.LoadFromAssemblyName("Boule.Runtime");
        rubyValue = runtime.GetType("Boule.RubyValue", true);
        rubyString = runtime.GetType("Boule.RubyString", true);
        rubyModule = boule.GetType("Boule.CompilerServices.RubyModule", true);
        of = rubyModule.GetMethod("Of");
        call = rubyModule.GetMethod("Call");
        callOrNull = rubyModule.GetMethod("CallOrNull");
        run = rubyModule.GetMethod("Run");
        symbol = rubyModule.GetMethod("Symbol");
        runProgram = boule.GetType("Boule.CompilerServices.RubyProgram", true).GetMethod("Run");
        typeOf = Core("System.Type").GetMethod("GetTypeFromHandle");
        const string services = "System.Runtime.CompilerServices.";
        nullable = Core(services + "NullableAttribute").GetConstructor([Core("System.Byte")]);
        nullableParts = Core(services + "NullableAttribute")
            .GetConstructor([Core("System.Byte").MakeArrayType()]);
        nullableContext = Core(services + "NullableContextAttribute").GetConstructor([Core("System.Byte")]);
        priority = Core(services + "OverloadResolutionPriorityAttribute").GetConstructor([Core("System.Int32")]);
    }

    Type Core(string name) => core.GetType(name, true);

    /// <param name="program">Whether to add a Main method.</param>
    public PersistedAssemblyBuilder Emit(AssemblyName name, ExportedType root, bool program, out MethodInfo main)
    {
        var assembly = new PersistedAssemblyBuilder(name, core);
        var module = assembly.DefineDynamicModule(name.Name);
        foreach (var type in root.Nested.Where(t => !t.IsEmpty))
            Emit(type, module.DefineType(type.Name, TypeAttributes.Public | Static, Core("System.Object")));
        main = program ? EmitMain(module) : null;
        return assembly;
    }

    MethodBuilder EmitMain(ModuleBuilder module)
    {
        var t = module.DefineType("<Program>", Static, Core("System.Object"));
        var main = t.DefineMethod(
            "Main",
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            Core("System.Int32"),
            [Core("System.String").MakeArrayType()]
        );
        var g = main.GetILGenerator();
        g.Emit(Ldtoken, t);
        g.Emit(OpCodes.Call, typeOf);
        g.Emit(Ldarg_0);
        g.Emit(OpCodes.Call, runProgram);
        g.Emit(Ret);
        t.CreateType();
        return main;
    }

    const TypeAttributes Static =
        TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit;

    void Emit(ExportedType type, TypeBuilder t)
    {
        // reference types are not nullable unless marked
        t.SetCustomAttribute(new CustomAttributeBuilder(nullableContext, [(byte)1]));
        if (type.Methods.Count > 0)
        {
            var self = t.DefineField(
                "<ruby>",
                rubyModule,
                FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly
            );
            var g = t.DefineTypeInitializer().GetILGenerator();
            g.Emit(Ldtoken, t);
            g.Emit(OpCodes.Call, typeOf);
            g.Emit(Ldstr, type.Path);
            g.Emit(OpCodes.Call, of);
            g.Emit(Stsfld, self);
            g.Emit(Ret);
            foreach (var method in type.Methods)
                Emit(
                    method,
                    t,
                    self,
                    // with other types around, this would make it win over them too, where C# would choose better
                    method.HasTwin && type.Methods.All(m => m.Name != method.Name || m.Type == method.Type)
                );
        }
        t.CreateType();
        foreach (var nested in type.Nested.Where(n => !n.IsEmpty))
            Emit(
                nested,
                t.DefineNestedType(nested.Name, TypeAttributes.NestedPublic | Static, Core("System.Object"))
            );
    }

    /// <param name="preferred">Whether to choose it when its twin with RubyString fits as well.</param>
    void Emit(ExportedMethod method, TypeBuilder t, FieldInfo self, bool preferred)
    {
        var returns = Clr(method.Returns);
        var m = t.DefineMethod(
            method.Name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            returns,
            [.. method.Parameters.Select(p => Clr(p.Type))]
        );
        // C# and VB choose string by themselves; F# does so in more cases with this, but in .NET 11 only with LangVersion preview
        if (preferred)
            m.SetCustomAttribute(new CustomAttributeBuilder(priority, [1]));
        if (Nullability(method.Returns) is { } result)
            m.DefineParameter(0, ParameterAttributes.None, null).SetCustomAttribute(result);
        for (int i = 0; i < method.Parameters.Length; i++)
        {
            var p = m.DefineParameter(i + 1, ParameterAttributes.None, method.Parameters[i].Name);
            if (Nullability(method.Parameters[i].Type) is { } marked)
                p.SetCustomAttribute(marked);
        }

        var g = m.GetILGenerator();
        g.Emit(Ldsfld, self);
        g.Emit(Ldstr, method.RubyName);
        g.Emit(Ldc_I4, method.Parameters.Length);
        g.Emit(Newarr, Core("System.Object"));
        for (int i = 0; i < method.Parameters.Length; i++)
        {
            g.Emit(Dup);
            g.Emit(Ldc_I4, i);
            g.Emit(Ldarg, (short)i);
            if (Clr(method.Parameters[i].Type) is { IsValueType: true } value)
                g.Emit(Box, value);
            else if (method.Parameters[i].Type.Kind == NetKind.Symbol)
                g.Emit(OpCodes.Call, symbol);
            g.Emit(Stelem_Ref);
        }
        g.Emit(
            OpCodes.Call,
            method.Returns.Kind == NetKind.Void ? run
                : (method.Returns.Nullable ? callOrNull : call).MakeGenericMethod(returns)
        );
        g.Emit(Ret);
    }

    /// <summary>Says which parts of a type may be null; nothing if none, as the class says already.</summary>
    CustomAttributeBuilder Nullability(NetType t)
    {
        // one byte for each reference type, from the outside in: 1 never null, 2 may be null; and a 0 for each generic struct
        static IEnumerable<byte> Parts(NetType t) =>
            t.Kind == NetKind.Void || t.IsValue && t.Of is not { Length: > 0 }
                ? []
                : (t.Of ?? []).SelectMany(Parts).Prepend((byte)(t.IsValue ? 0 : t.Nullable ? 2 : 1));
        var parts = Parts(t).ToArray();
        return !parts.Contains((byte)2) ? null
            : parts.Length == 1 ? new(nullable, [parts[0]])
            : new(nullableParts, [parts]);
    }

    public Type Clr(NetType t)
    {
        var type = t.Kind switch
        {
            NetKind.Void => Core("System.Void"),
            NetKind.Long => Core("System.Int64"),
            NetKind.Double => Core("System.Double"),
            NetKind.Bool => Core("System.Boolean"),
            NetKind.String or NetKind.Symbol => Core("System.String"),
            NetKind.RubyString => rubyString,
            NetKind.Object => Core("System.Object"),
            NetKind.Net => t.Type,
            NetKind.List => Core("System.Collections.Generic.IList`1").MakeGenericType(Clr(t.Of[0])),
            NetKind.Dictionary => Core("System.Collections.Generic.IDictionary`2")
                .MakeGenericType(Clr(t.Of[0]), Clr(t.Of[1])),
            _ => rubyValue,
        };
        return t.Nullable && type.IsValueType
            ? Core("System.Nullable`1").MakeGenericType(type)
            : type;
    }
}
