// Runs an old DLL in ways that "boule run" does not: Runner fiber <case.dll>, Runner library <Members.dll>
using System.Reflection;
using System.Text;
using Boule;
using Boule.Runtime;
using Boule.Verneuil;

if (args[0] == "library")
{
    var members = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType("Members", true);
    object Call(string method, params object[] with) =>
        members.GetMethod(method, [.. with.Select(a => a.GetType())]).Invoke(null, with);
    Console.WriteLine($"{Call("Greet", "Bob")}; {Call("Nick", "Barbara")}, {Call("Nick", "Bob") ?? "null"}");
    Call("Add", 2L);
    Call("Add", 3L);
    Console.WriteLine($"{Call("Sum")} {Call("Flip", "left")} {Call("Open", 8L)} {Call("Open")}");
    return;
}

// all of the program runs inside a Fiber, so its asynchronous half is used
_ = RubyEngine.Shared;
var program = Bootstrap.TryLoad(args[1], out var problem) ?? throw new Exception(problem);
RT.Def(RT.Sing(RT.Main), "__program", program);
(program.Owner, program.Name) = (null, null); // it is no method: a def in it belongs to Object, and it may call using
RubyEngine.Shared.Eval("Fiber.new { __program }.resume");
