using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

/// <summary>
/// .NET 11.0.1 does not clear the place of a `fixed` variable on the stack before the memory of a `stackalloc` in the same method. If a garbage collection
/// happens just then, it takes what was there before for an object, and the process crashes. See "Memory for C functions" in docs/architecture.md.
/// </summary>
public unsafe class PinnedTests
{
    const BindingFlags Declared =
        BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    static readonly Dictionary<short, OpCode> codes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null))
        .ToDictionary(o => o.Value);

    /// <summary>What a method does itself, or null if it has no body.</summary>
    sealed record Body(bool Pins, bool Allocates, int Size, List<MethodBase> Calls)
    {
        public static Body Of(MethodBase method)
        {
            if (method.GetMethodBody() is not { } body)
                return null;
            bool pins = body.LocalVariables.Any(v => v.IsPinned),
                allocates = false;
            var calls = new List<MethodBase>();
            var il = body.GetILAsByteArray();
            for (int i = 0; i < il.Length; )
            {
                var code = codes[il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i]];
                i += code.Size;
                allocates |= code == OpCodes.Localloc;
                if (code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Newobj)
                    calls.Add(Called(method, BitConverter.ToInt32(il, i)));
                i += code.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                    _ => 4,
                };
            }
            return new(pins, allocates, il.Length, calls);
        }

        static MethodBase Called(MethodBase by, int token) =>
            by.Module.ResolveMethod(token, by.DeclaringType?.GetGenericArguments(), by.IsGenericMethod ? by.GetGenericArguments() : null);
    }

    /// <summary>The most bytes of IL that the JIT inlines at one place, if it has a profile (JitExtDefaultPolicyMaxILProf). Otherwise it is far less.</summary>
    const int MostInlined = 1024;

    /// <summary>The methods with both, also if the JIT can inline the one with `fixed` into the other, directly or through others.</summary>
    static IEnumerable<string> Mixed(Type[] types)
    {
        var assemblies = types.Select(t => t.Assembly).ToHashSet();
        foreach (var type in types)
        foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            if (Body.Of(method) is { Allocates: true } body && PathToFixed(method, body, assemblies) is { } path)
                yield return $"{type.Name}.{path}";
    }

    /// <summary>The smallest way from the method to a `fixed`, or null if there is none that the JIT could make one method of.</summary>
    static string PathToFixed(MethodBase method, Body body, HashSet<Assembly> assemblies)
    {
        var seen = new HashSet<MethodBase>();
        var next = new PriorityQueue<(MethodBase Method, string Path, Body Body), int>([((method, method.Name, body), 0)]);
        while (next.TryDequeue(out var one, out int size))
        {
            if (!seen.Add(one.Method))
                continue;
            if (one.Body.Pins)
                return one.Path;
            foreach (var called in one.Body.Calls)
                if (
                    assemblies.Contains(called.Module.Assembly)
                    && (called.MethodImplementationFlags & MethodImplAttributes.NoInlining) == 0
                    && Body.Of(called) is { } inner
                    && size + inner.Size <= MostInlined
                )
                    next.Enqueue((called, $"{one.Path} calls {called.Name}", inner), size + inner.Size);
        }
        return null;
    }

    [Fact]
    public void No_method_has_both_stackalloc_and_fixed()
    {
        string[] names = ["Boule.Runtime", "Boule.StandardLibrary", "Boule.CApi", "Boule.Loupe", "Boule.Verneuil"];
        Assert.Empty(Mixed([.. names.SelectMany(n => Assembly.Load(n).GetTypes())]));
    }

    static class Examples
    {
        public static int Both(byte[] bytes)
        {
            byte* other = stackalloc byte[100];
            fixed (byte* first = bytes)
                return *first + *other;
        }

        public static int Calls(byte[] bytes)
        {
            byte* other = stackalloc byte[100];
            return Pins(bytes) + *other;
        }

        public static int CallsThroughAnother(byte[] bytes)
        {
            byte* other = stackalloc byte[100];
            return Passes(bytes) + *other;
        }

        public static int Constructs(byte[] bytes)
        {
            byte* other = stackalloc byte[100];
            return new First(bytes).Value + *other;
        }

        public static int CallsWithoutInlining(byte[] bytes)
        {
            byte* other = stackalloc byte[100];
            return Apart(bytes) + *other;
        }

        static int Passes(byte[] bytes) => Pins(bytes);

        static int Pins(byte[] bytes)
        {
            fixed (byte* first = bytes)
                return *first;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Apart(byte[] bytes)
        {
            fixed (byte* first = bytes)
                return *first;
        }
    }

    sealed class First
    {
        public readonly int Value;

        public First(byte[] bytes)
        {
            fixed (byte* first = bytes)
                Value = *first;
        }
    }

    [Fact]
    public void The_test_finds_them() =>
        Assert.Equal(
            ["Examples.Both", "Examples.Calls calls Pins", "Examples.CallsThroughAnother calls Passes calls Pins", "Examples.Constructs calls .ctor"],
            Mixed([typeof(Examples)])
        );
}
