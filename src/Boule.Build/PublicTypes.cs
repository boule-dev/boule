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
        rubyValue;
    readonly MethodInfo of,
        call,
        callOrNull,
        run,
        typeOf;
    readonly ConstructorInfo nullable,
        nullableParts,
        nullableContext;

    /// <param name="references">
    /// Loads reference assemblies. With those of the running .NET, C# would look for System.String in System.Private.CoreLib,
    /// which programs do not reference.
    /// </param>
    public PublicTypes(MetadataLoadContext references)
    {
        core = references.CoreAssembly;
        var boule = references.LoadFromAssemblyName("Boule.Hosting");
        rubyValue = references.LoadFromAssemblyName("Boule.Runtime").GetType("Boule.RubyValue", true);
        rubyModule = boule.GetType("Boule.CompilerServices.RubyModule", true);
        of = rubyModule.GetMethod("Of");
        call = rubyModule.GetMethod("Call");
        callOrNull = rubyModule.GetMethod("CallOrNull");
        run = rubyModule.GetMethod("Run");
        typeOf = Core("System.Type").GetMethod("GetTypeFromHandle");
        const string services = "System.Runtime.CompilerServices.";
        nullable = Core(services + "NullableAttribute").GetConstructor([Core("System.Byte")]);
        nullableParts = Core(services + "NullableAttribute")
            .GetConstructor([Core("System.Byte").MakeArrayType()]);
        nullableContext = Core(services + "NullableContextAttribute").GetConstructor([Core("System.Byte")]);
    }

    Type Core(string name) => core.GetType(name, true);

    public PersistedAssemblyBuilder Emit(AssemblyName name, ExportedType root)
    {
        var assembly = new PersistedAssemblyBuilder(name, core);
        var module = assembly.DefineDynamicModule(name.Name);
        foreach (var type in root.Nested.Where(t => !t.IsEmpty))
            Emit(type, module.DefineType(type.Name, TypeAttributes.Public | Static, Core("System.Object")));
        return assembly;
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
                Emit(method, t, self);
        }
        t.CreateType();
        foreach (var nested in type.Nested.Where(n => !n.IsEmpty))
            Emit(
                nested,
                t.DefineNestedType(nested.Name, TypeAttributes.NestedPublic | Static, Core("System.Object"))
            );
    }

    void Emit(ExportedMethod method, TypeBuilder t, FieldInfo self)
    {
        var returns = Clr(method.Returns);
        var m = t.DefineMethod(
            method.Name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            returns,
            [.. method.Parameters.Select(p => Clr(p.Type))]
        );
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
        // one byte for each reference type, from the outside in: 1 never null, 2 may be null
        static IEnumerable<byte> Parts(NetType t) =>
            t.IsValue || t.Kind == NetKind.Void
                ? []
                : (t.Of ?? []).SelectMany(Parts).Prepend((byte)(t.Nullable ? 2 : 1));
        var parts = Parts(t).ToArray();
        return !parts.Contains((byte)2) ? null
            : parts.Length == 1 ? new(nullable, [parts[0]])
            : new(nullableParts, [parts]);
    }

    Type Clr(NetType t)
    {
        var type = t.Kind switch
        {
            NetKind.Void => Core("System.Void"),
            NetKind.Long => Core("System.Int64"),
            NetKind.Double => Core("System.Double"),
            NetKind.Bool => Core("System.Boolean"),
            NetKind.String => Core("System.String"),
            NetKind.Object => Core("System.Object"),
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
