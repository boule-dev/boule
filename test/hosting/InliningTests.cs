using System.Reflection;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

public class InliningTests
{
    /// <summary>These never raise and call nothing of the program, so no backtrace goes through them.</summary>
    static readonly string[] harmless = ["AttrR.Call0"];

    /// <summary>
    /// The JIT loses the place of a call that it inlined, or wanted to, so backtraces would show the wrong line. See "Line numbers
    /// and backtraces" in docs/architecture.md.
    /// </summary>
    [Fact]
    public void Methods_that_compiled_code_calls_are_not_inlined()
    {
        var inlined =
            from assembly in new[] { typeof(Code).Assembly, Assembly.Load("Boule.StandardLibrary") }
            from t in assembly.GetTypes()
            where t.IsSubclassOf(typeof(Code)) || t.IsSubclassOf(typeof(Proc)) || t == typeof(Code) || t == typeof(Proc)
            from m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            where m.Name is "Call0" or "Call1" or "Call2" or "Call3" or "CallN" or "ACall0" or "ACall1" or "ACall2" or "ACall3" or "ACallN"
            where !m.IsAbstract && (m.MethodImplementationFlags & MethodImplAttributes.NoInlining) == 0
            select $"{t.Name}.{m.Name}";
        Assert.Equal(harmless, inlined);
    }
}
