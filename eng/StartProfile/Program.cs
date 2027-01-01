using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;

// Makes a profile for crossgen2 --partial --mibc from the methods that programs have used, so that it compiles these and no others.
// .NET has a tool for that, dotnet-pgo, but it is in no public package. The format is a DLL whose code is never run: for each DLL it has a global method with
//   ldtoken <method>; pop
// for each method, and AssemblyDictionary, which has ldstr "<name of the DLL>;"; ldtoken <that global method>; pop.

if (args is ["--counts", var target, var place, ..] && args.Length > 3)
    return Counts.Convert(target, place, args[3..]);
if (args.Length < 3 || args[0] == "--counts")
{
    Console.Error.WriteLine("usage: StartProfile <list made with StartupHook> <file.mibc> <dll>...\n       StartProfile --counts <file.mibc> <directory with the DLLs> <file that .NET wrote with DOTNET_WritePGOData=1>...");
    return 2;
}
var used = File.ReadLines(args[0]).Distinct().Select(line => line.Split('\t', 3)).Select(p => (Token: Convert.ToInt32(p[0], 16), Type: p[1], Name: p[2])).ToArray();
var directory = Path.GetDirectoryName(Path.GetFullPath(args[2]));
AssemblyLoadContext.Default.Resolving += (context, name) => Path.Combine(directory, name.Name + ".dll") is var file && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;

var profile = new Profile();
foreach (var dll in args.AsSpan(2))
{
    var from = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(dll));
    var name = from.GetName().Name;
    var il = profile.Group(name);
    int count = 0;
    foreach (var (token, type, method) in used)
        if (Find(from.ManifestModule, token) is { } found && found.Name == method && found.DeclaringType?.FullName.Replace("\\", "") == type)
        {
            profile.Token(il, found);
            il.Emit(OpCodes.Pop);
            count++;
        }
    il.Emit(OpCodes.Ret);
    Console.WriteLine($"{Path.GetFileName(dll)}: {count} methods for native code");
    if (count == 0)
        return 1;
}
profile.Save(args[1]);
return 0;

// the list has methods of all DLLs, so the token of one may not even exist in another
static MethodBase Find(Module module, int token)
{
    try
    {
        return module.ResolveMethod(token);
    }
    catch (ArgumentException)
    {
        return null;
    }
}
