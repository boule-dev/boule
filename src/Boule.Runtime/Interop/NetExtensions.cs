using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// The extension methods of a static class, as refinements for `using`. As in C#, a member of the object goes first, and as
/// everywhere, Ruby's own methods win over a snake_case name: Refinements.First sees to that.
/// </summary>
static class NetExtensions
{
    public static Refinement[] Of(NetClass from)
    {
        var made = new Dictionary<RClass, Refinement>();
        foreach (
            var g in from
                .Type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.IsDefined(typeof(ExtensionAttribute)))
                .SelectMany(m => Targets(m.GetParameters()[0].ParameterType).Select(t => (Target: t, Method: m)))
                .GroupBy(x => (x.Target, x.Method.Name), x => x.Method)
        )
        {
            if (!made.TryGetValue(g.Key.Target, out var r))
                made[g.Key.Target] = r = new(g.Key.Target, from);
            MethodInfo[] methods = [.. g];
            string name = g.Key.Name,
                alias = NetClass.Snake(name);
            RT.Def(r, name, new NetMethod(methods, extension: true));
            if (!NetClass.IsReserved(alias) && !r.M.ContainsKey(alias))
                RT.Def(r, alias, new NetMethod(methods, extension: true));
        }
        return [.. made.Values];
    }

    /// <summary>The Ruby classes whose objects can be passed as this type, without those that need a closer look.</summary>
    static IEnumerable<RClass> Targets(Type t)
    {
        if (t.IsByRef || t.IsPointer || t.IsByRefLike || Nullable.GetUnderlyingType(t) != null)
            return [];
        if (t.IsGenericParameter)
            return Targets(t.GetGenericParameterConstraints().FirstOrDefault(c => c != typeof(ValueType)) ?? typeof(object));
        if (t.IsArray && t.ContainsGenericParameters)
            return [NetClass.For(typeof(Array))];
        if (t == typeof(BigInteger))
            return [RT.CInteger];
        if (t == typeof(RubyString))
            return [RT.CString];
        if (!t.IsEnum)
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.String:
                    return [RT.CString];
                case TypeCode.Single or TypeCode.Double:
                    return [RT.CFloat];
                case >= TypeCode.SByte and <= TypeCode.UInt64:
                    return [RT.CInteger];
                case TypeCode.Boolean or TypeCode.Char:
                    return [];
            }
        // calls sort out what the type arguments are
        var target = t.ContainsGenericParameters ? NetClass.Open(t.GetGenericTypeDefinition()) : NetClass.For(t);
        if (!t.IsInterface)
            return [target];
        if (!NetClass.IsAncestor(t))
            return [];
        // Ruby's collections reach .NET as views with these interfaces
        return
        [
            target,
            .. RT.ElementType(t) != null ? new[] { RT.CArray } : [],
            .. (RT.DictionaryTypes(t) != null || TypeInference.IsPairs(t)) ? new[] { RT.CHash } : [],
        ];
    }
}
