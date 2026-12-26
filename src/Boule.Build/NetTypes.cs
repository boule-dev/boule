using System.Reflection;
using System.Text.RegularExpressions;

namespace Boule.Build;

/// <summary>The public .NET types a Ruby project can name, by their Ruby path below DotNet.</summary>
/// <param name="context">Loads the reference assemblies.</param>
/// <param name="files">All of them.</param>
sealed class NetTypes(MetadataLoadContext context, IReadOnlyList<string> files)
{
    readonly Dictionary<string, Type> found = new();

    IEnumerable<Assembly> Assemblies()
    {
        foreach (var file in files)
        {
            Assembly assembly;
            try
            {
                assembly = context.LoadFromAssemblyPath(file);
            }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException) // not .NET
            {
                continue;
            }
            yield return assembly;
        }
    }

    /// <summary>Such as System.Environment+SpecialFolder or System.Lazy`1; null if there is none.</summary>
    Type Named(string name)
    {
        if (found.TryGetValue(name, out var known))
            return known;
        // System.Runtime has most types; the other assemblies are only loaded for those it lacks
        var types = context.CoreAssembly.GetType(name) is { IsVisible: true } core
            ? [core]
            : Assemblies().Select(a => a.GetType(name)).Where(t => t is { IsVisible: true }).Distinct().ToArray();
        if (types.Length > 1)
            throw new ArgumentException(
                $"{name} is in several referenced assemblies: {string.Join(", ", types.Select(t => t.Assembly.GetName().Name))}"
            );
        return found[name] = types.FirstOrDefault();
    }

    /// <summary>The names in .NET that a Ruby path can stand for: any part of it may be the namespace.</summary>
    static IEnumerable<string> Names(string[] path)
    {
        for (int n = path.Length - 1; n >= 0; n--)
            yield return string.Concat(path.Take(n).Select(s => s + ".")) + string.Join("+", path.Skip(n));
    }

    /// <summary>Finds a type and applies the type arguments.</summary>
    /// <param name="path">What follows DotNet.</param>
    /// <exception cref="ArgumentException">There is no such type, or a method cannot take or return it.</exception>
    public Type Find(string[] path, Type[] of)
    {
        var name = string.Join(".", path);
        try
        {
            var type = Find(path, name, of);
            // what follows, also in other languages, needs all of these
            for (var t = type; t != null; t = t.BaseType)
                _ = t.GetInterfaces();
            return type;
        }
        catch (FileNotFoundException e)
        {
            var missing = Regex.Match(e.Message, "'([^',]+)");
            throw new ArgumentException(
                $"{name} needs the assembly {(missing.Success ? missing.Groups[1].Value : e.FileName)}, which the project does not reference"
            );
        }
    }

    Type Find(string[] path, string name, Type[] of)
    {
        if (of.Length == 1 && name == "System.Array") // there is no other way to write T[] in RBS
            return of[0].MakeArrayType();
        var type = Open(path, of.Length) ?? throw new ArgumentException(WhyNot(path, name));
        if (type.IsAbstract && type.IsSealed || type.FullName == "System.Void")
            throw new ArgumentException($"{name} has no instances");
        if (type.IsByRefLike)
            throw new ArgumentException($"{name} only lives on the stack, where Ruby cannot reach it");
        if (of.Length == 0)
            return type;
        foreach (var (p, argument) in type.GetGenericArguments().Zip(of))
            if (!Fits(p, argument, of))
                throw new ArgumentException($"{argument} cannot be the type argument {p.Name} of {name}");
        return type.MakeGenericType(of);
    }

    /// <summary>Finds a type without its type arguments; null if there is none that takes this number of them.</summary>
    public Type Open(string[] path, int arguments)
    {
        var suffix = arguments > 0 ? "`" + arguments : "";
        return Names(path).Select(n => Named(n + suffix)).FirstOrDefault(t => t != null);
    }

    string WhyNot(string[] path, string name)
    {
        for (int n = 0; n <= 8; n++) // perhaps only the number of arguments is wrong
            if (Names(path).Any(p => Named(n == 0 ? p : p + "`" + n) != null))
                return n switch
                {
                    0 => $"{name} has no type arguments",
                    1 => $"{name} needs 1 type argument in [ ]",
                    _ => $"{name} needs {n} type arguments in [ ]",
                };
        return $"no referenced assembly has a public type {name}";
    }

    static bool Fits(Type parameter, Type argument, Type[] of)
    {
        var rules = parameter.GenericParameterAttributes;
        bool nullable = argument.IsGenericType && argument.GetGenericTypeDefinition().FullName == "System.Nullable`1";
        if (rules.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint))
        {
            if (!argument.IsValueType || nullable)
                return false;
        }
        else if (
            rules.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint) && argument.IsValueType
            || rules.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)
                && !argument.IsValueType
                && (argument.IsAbstract || argument.GetConstructor(Type.EmptyTypes) == null)
        )
            return false;
        return parameter.GetGenericParameterConstraints().All(c => Apply(c, of).IsAssignableFrom(argument));
    }

    /// <summary>Replaces type parameters by the arguments, as in <c>where T : IComparable&lt;T&gt;</c>.</summary>
    static Type Apply(Type t, Type[] of) =>
        t.IsGenericParameter ? of[t.GenericParameterPosition]
        : t.IsArray && t.ContainsGenericParameters ? Apply(t.GetElementType(), of).MakeArrayType()
        : t.IsGenericType && t.ContainsGenericParameters
            ? t.GetGenericTypeDefinition().MakeGenericType([.. t.GetGenericArguments().Select(a => Apply(a, of))])
        : t;
}
