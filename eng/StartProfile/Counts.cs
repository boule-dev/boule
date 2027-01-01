using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;

/// <summary>
/// Makes a profile for crossgen2 --mibc --embed-pgo-data from what .NET has counted in programs: how often each branch was taken, and which classes and methods the calls met.
/// .NET writes that as text when a program ends, with DOTNET_WritePGOData=1 and DOTNET_PGODataPath=&lt;file&gt;. A method in the profile looks like this:
///   ldtoken &lt;method&gt;; ldstr "InstrumentationDataStart"; numbers...; ldstr "InstrumentationDataEnd"; pop
/// Each record of the numbers has 15 (all fields follow), the offset in the IL, the kind, the count, another number, and then as many values as the count says.
/// </summary>
static class Counts
{
    const int AllFields = 15,
        Unknown = 1; // in place of a class or method
    const double Scale = 1e6, // what the largest count of a method becomes in each program
        Others = 0.01; // how much those after "--" count, which use methods in odd ways
    static readonly string[] Dlls = ["Boule.Verneuil", "Boule.Runtime", "Boule.Loupe", "Boule.StandardLibrary", "boule.prelude", "System.Runtime.Numerics"]; // as in Boule.Cli.csproj
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    class Record
    {
        public int Offset, Kind, Count, Other;
        public List<string> Values = [];
    }

    class Method
    {
        public string Name, Signature;
        public List<Record> Records = [];

        /// <summary>How much the program ran it, about</summary>
        public long Weight => Records.Where(IsNumber).Sum(r => Number(r.Values[0]));
    }

    public static int Convert(string target, string directory, string[] files)
    {
        directory = Path.GetFullPath(directory);
        AssemblyLoadContext.Default.Resolving += (context, name) => Path.Combine(directory, name.Name + ".dll") is var file && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
        int end = Array.IndexOf(files, "--");
        var methods = files.Take(end).SelectMany(Read).Select(m => (Method: m, Share: 1.0))
            .Concat(files.Skip(end + 1).SelectMany(Read).Select(m => (Method: m, Share: Others)))
            .GroupBy(m => (m.Method.Name, m.Method.Signature), (_, all) => Merge([.. all])).ToLookup(m => m.Name);
        var profile = new Profile();
        foreach (var dll in Dlls)
        {
            var il = profile.Group(dll);
            int count = 0;
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyName(new(dll));
            foreach (var type in assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
                foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)).Where(m => !m.IsGenericMethodDefinition))
                {
                    var arguments = $"  ({string.Join(",", method.GetParameters().Select(p => Show(p.ParameterType)))})";
                    var found = methods[$"{NameOf(type)}.{method.Name}"].Where(m => m.Signature.EndsWith(arguments)).ToArray();
                    if (found.Length != 1) // not used, or there are two that only differ in what they return
                        continue;
                    Write(profile, il, method, found[0]);
                    count++;
                }
            il.Emit(OpCodes.Ret);
            Console.WriteLine($"{dll}: counts of {count} methods");
            if (count == 0)
                return 1;
        }
        profile.Save(target);
        return 0;
    }

    /// <summary>
    /// Counts for all programs: each has the same say in a method, however often it ran it, or the branches that only some take would look as if nobody took them.
    /// .NET makes no effort for code like that.
    /// </summary>
    static Method Merge((Method Method, double Share)[] all)
    {
        // where .NET counts can depend on what it had inlined
        var same = all.GroupBy(m => string.Join(";", m.Method.Records.Select(r => $"{r.Offset} {r.Kind} {r.Count} {r.Other}"))).MaxBy(g => g.Sum(m => m.Share * m.Method.Weight)).ToArray();
        var merged = new Method { Name = same[0].Method.Name, Signature = same[0].Method.Signature };
        var scales = same.Select(m => m.Share * Scale / Math.Max(1, m.Method.Records.Where(IsNumber).Max(r => (double?)Number(r.Values[0])) ?? 1)).ToArray();
        for (int i = 0; i < same[0].Method.Records.Count; i++)
        {
            var first = same[0].Method.Records[i];
            var values = same.Select(m => m.Method.Records[i].Values);
            merged.Records.Add(new()
            {
                Offset = first.Offset, Kind = first.Kind, Count = first.Count, Other = first.Other,
                Values = IsNumber(first)
                    ? [Math.Ceiling(values.Zip(scales, (v, scale) => Number(v[0]) * scale).Sum()).ToString("F0")]
                    // the classes and methods that calls met, some of each program
                    : [.. Enumerable.Range(0, first.Count).SelectMany(n => values.Select(v => v[n])).OrderBy(v => v.EndsWith("Handle: NULL")).Take(first.Count)],
            });
        }
        return merged;
    }

    static bool IsNumber(Record record) => record is { Count: 1, Values: [not ['T' or 'M', ..]] };

    static IEnumerable<Method> Read(string file)
    {
        Method method = null;
        foreach (var line in File.ReadLines(file))
            if (line.StartsWith("@@@") || line.StartsWith("***"))
            {
                if (method?.Name != null)
                    yield return method;
                method = line[0] == '@' ? new() : null;
            }
            else if (method == null)
                continue;
            else if (line.StartsWith("MethodName: "))
                method.Name = line["MethodName: ".Length..];
            else if (line.StartsWith("Signature: "))
                method.Signature = line;
            else if (line.StartsWith("Schema "))
            {
                // Schema InstrumentationKind 385 ILOffset 110 Count 1 Other 188
                var words = line.Split(' ');
                method.Records.Add(new() { Kind = int.Parse(words[2]), Offset = int.Parse(words[4]), Count = int.Parse(words[6]), Other = (int)long.Parse(words[8]) });
            }
            else if (method.Records is [.., var record])
                record.Values.Add(line);
    }

    static void Write(Profile profile, ILGenerator il, MethodBase method, Method counted)
    {
        profile.Token(il, method);
        il.Emit(OpCodes.Ldstr, "InstrumentationDataStart");
        foreach (var record in counted.Records)
        {
            foreach (int field in (int[])[AllFields, record.Offset, record.Kind, record.Count, record.Other])
                il.Emit(OpCodes.Ldc_I4, field);
            if (record.Values.Count < record.Count)
                throw new InvalidDataException($"{counted.Name} has {record.Values.Count} values instead of {record.Count}");
            foreach (var value in record.Values.Take(record.Count))
                if (value.EndsWith("Handle: NULL"))
                    il.Emit(OpCodes.Ldc_I4_0);
                else if (value.StartsWith("TypeHandle: "))
                {
                    if (FindType(value["TypeHandle: ".Length..]) is { } type)
                        il.Emit(OpCodes.Ldtoken, type);
                    else
                        il.Emit(OpCodes.Ldc_I4, Unknown);
                }
                else if (value.StartsWith("MethodHandle: "))
                {
                    if (FindMethod(value["MethodHandle: ".Length..]) is { } called)
                        profile.Token(il, called);
                    else
                        il.Emit(OpCodes.Ldc_I4, Unknown);
                }
                else if (Number(value) is var number && number == (int)number)
                    il.Emit(OpCodes.Ldc_I4, (int)number);
                else
                    il.Emit(OpCodes.Ldc_I8, number);
        }
        il.Emit(OpCodes.Ldstr, "InstrumentationDataEnd");
        il.Emit(OpCodes.Pop);
    }

    /// <summary>A number of 8 bytes is there as two, the lower half first.</summary>
    static long Number(string text) => text.Split(' ') is [var low, var high] ? (uint)long.Parse(low) | long.Parse(high) << 32 : long.Parse(text);

    /// <summary>
    /// Null for what only the program had, and for the classes of Boule's Ruby files: .NET would look for those DLLs when it reads the profile, before Boule has loaded them, and Boule would not start.
    /// </summary>
    static Type FindType(string name) =>
        name.Contains(", boule.") || name.Contains("__Canon") ? null : Type.GetType(name) is { ContainsGenericParameters: false } type ? type : null;

    /// <param name="name">As in <c>Name|@|Class, DLL, Version=...</c></param>
    static MethodBase FindMethod(string name) =>
        name.Split("|@|") is [var method, var type] && FindType(type)?.GetMethods(All).Where(m => m.Name == method).ToArray() is [{ ContainsGenericParameters: false } found] ? found : null;

    /// <summary>A type as in the signatures of that text. Nested ones have only their own name there.</summary>
    static string Show(Type type)
    {
        if (type.IsByRef)
            return Show(type.GetElementType()) + "&";
        if (type.IsPointer)
            return Show(type.GetElementType()) + "*";
        if (type.IsSZArray)
            return Show(type.GetElementType()) + "[]";
        if (type.IsGenericParameter)
            return (type.IsGenericMethodParameter ? "!!" : "!") + type.GenericParameterPosition;
        if (type == typeof(nint))
            return "int";
        if (type == typeof(nuint))
            return "unsigned int";
        var simple = type.IsEnum ? null : Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Char => "wchar",
            TypeCode.SByte => "int8",
            TypeCode.Byte => "unsigned int8",
            TypeCode.Int16 => "int16",
            TypeCode.UInt16 => "unsigned int16",
            TypeCode.Int32 => "int32",
            TypeCode.UInt32 => "unsigned int32",
            TypeCode.Int64 => "int64",
            TypeCode.UInt64 => "unsigned int64",
            TypeCode.Single => "float32",
            TypeCode.Double => "float64",
            _ => null,
        };
        if (simple != null)
            return simple;
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        return (type.IsValueType ? "value class " : "class ") + (type.IsNested ? definition.Name : NameOf(definition))
            + (type.IsGenericType ? $"<{string.Join(",", type.GetGenericArguments().Select(Show))}>" : "");
    }

    static string NameOf(Type type) => type.FullName?.Replace("\\", "") ?? type.Name;
}
