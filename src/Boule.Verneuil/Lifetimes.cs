using System.Reflection;
using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// In CRuby an object lives as long as a variable of a running method or block has it. For the JIT a variable ends where it is read for the last time,
// and a file, a lock or a socket would be closed while the method still waits. See "Lifetime of variables" in docs/architecture.md.
sealed partial class Fn
{
    // A method that does this costs the JIT a copy of the Value and a part of what it may inline: nbody was 6% slower.
    static readonly FieldInfo objectOf = typeof(Runtime.Value).GetField(nameof(Runtime.Value.O));

    readonly Dictionary<Scope, HashSet<string>> plainOnly = [];

    void KeepObject(LocalBuilder value)
    {
        L(value);
        g.Emit(Ldfld, objectOf);
        g.KeepAliveUntilHere();
    }

    /// <summary>The same for an object that is not made: what its instance variables have lives as long as the object would.</summary>
    void KeepTemporary(TemporaryObject t)
    {
        KeepObject(t.Object);
        foreach (var (_, value) in t.Variables)
            KeepObject(value);
    }

    /// <summary>What the variables of a scope have lives until here.</summary>
    void KeepVariables(Scope q)
    {
        foreach (var (variable, l) in loc)
            if (variable.Scope == q && variable.Name != Compiler.Cell && !PlainOnly(q).Contains(variable.Name))
                KeepObject(l);
        foreach (var (variable, t) in temporaries)
            if (variable.Scope == q)
                KeepTemporary(t);
        if (here.GetValueOrDefault(q)?.Env is { } env)
        {
            L(env);
            g.KeepAliveUntilHere();
        }
    }

    /// <summary>
    /// The same for all variables that the code here can see, and those of the methods around it. For places from which the JIT may not find a way to the end
    /// of the scopes.
    /// </summary>
    void KeepAllVariables()
    {
        KeepInPlace();
        KeepUntilTheEnd();
    }

    /// <summary>Only those of the blocks and methods that are part of this one. For a jump out of them: from there on the code reaches the end of the method.</summary>
    void KeepInPlace()
    {
        void Around(Scope q)
        {
            for (; q != null && q != root; q = q.P)
                KeepVariables(q);
        }
        Around(s);
        for (var c = callee; c != null; c = c.Outer)
        {
            KeepSelf(c);
            Around(c.Outside);
        }
    }

    void KeepSelf(Callee c)
    {
        if (c.Temporary != null)
            KeepTemporary(c.Temporary);
        else if (c.Self != null)
            KeepObject(c.Self);
    }

    void KeepUntilTheEnd()
    {
        KeepVariables(root);
        if (shared != null)
        {
            L(shared);
            g.KeepAliveUntilHere();
        }
        if (root.Block || root.N is DefNode) // that of a file or class body lives anyway
        {
            g.Emit(Ldarg_1);
            g.Emit(Ldfld, objectOf);
            g.KeepAliveUntilHere();
        }
        if (root.Block)
        {
            g.Emit(Ldarg_0); // has the variables around it
            g.KeepAliveUntilHere();
        }
    }

    /// <summary>Whether the JIT may see that a loop has no end: then nothing after it counts.</summary>
    static bool MayBeEndless(Node condition, bool until) =>
        condition switch
        {
            ParenthesesNode { body: StatementsNode { body: [var one] } } => MayBeEndless(one, until),
            CallNode { name: "!", receiver: { } one } => MayBeEndless(one, !until),
            AndNode x => MayBeEndless(x.left, until) || MayBeEndless(x.right, until),
            OrNode x => MayBeEndless(x.left, until) || MayBeEndless(x.right, until),
            FalseNode or NilNode => until,
            TrueNode or IntegerNode or FloatNode or SymbolNode or StringNode => !until,
            LocalVariableReadNode => true, // could have the same value all the time
            _ => false,
        };

    static string[] LocalsOf(Scope q) =>
        q.N switch
        {
            DefNode d => d.locals,
            BlockNode b => b.locals,
            LambdaNode b => b.locals,
            ProgramNode p => p.locals,
            ClassNode c => c.locals,
            ModuleNode m => m.locals,
            SingletonClassNode c => c.locals,
            _ => [],
        };

    /// <summary>
    /// Variables of a scope that only ever get numbers, symbols, true, false and nil. Nothing depends on how long these live, and without them the JIT has more
    /// registers for the others.
    /// </summary>
    HashSet<string> PlainOnly(Scope q)
    {
        if (plainOnly.TryGetValue(q, out var known))
            return known;
        List<(string Name, Node Value)> writes = [];
        HashSet<string> others = [];
        void Look(Node n)
        {
            switch (n)
            {
                case DefNode or ClassNode or ModuleNode or SingletonClassNode:
                    return; // variables of their own
                case LocalVariableWriteNode x:
                    writes.Add((x.name, x.value));
                    break;
                case LocalVariableOperatorWriteNode x when IsArithmetic(x.binary_operator):
                    writes.Add((x.name, x.value));
                    break;
                case LocalVariableOperatorWriteNode x:
                    others.Add(x.name);
                    break;
                case LocalVariableOrWriteNode x:
                    writes.Add((x.name, x.value));
                    break;
                case LocalVariableAndWriteNode x:
                    writes.Add((x.name, x.value));
                    break;
                case LocalVariableTargetNode x:
                    others.Add(x.name);
                    break;
                case RequiredParameterNode x:
                    others.Add(x.name);
                    break;
                case OptionalParameterNode x:
                    others.Add(x.name);
                    break;
                case RestParameterNode x:
                    others.Add(x.name);
                    break;
                case RequiredKeywordParameterNode x:
                    others.Add(x.name);
                    break;
                case OptionalKeywordParameterNode x:
                    others.Add(x.name);
                    break;
                case KeywordRestParameterNode x:
                    others.Add(x.name);
                    break;
                case BlockParameterNode x:
                    others.Add(x.name);
                    break;
            }
            n.Kids(Look);
        }
        (q.N as Node)?.Kids(Look);
        // a variable of a block that has the same name counts, too: that can only keep more
        var plain = LocalsOf(q).Where(l => !others.Contains(l) && writes.Any(w => w.Name == l)).ToHashSet();
        while (writes.Any(w => plain.Contains(w.Name) && !IsPlain(w.Value, plain) && plain.Remove(w.Name))) { }
        return plainOnly[q] = plain;
    }

    static bool IsArithmetic(string name) => Ari.ContainsKey(name) || Cmp.ContainsKey(name);

    /// <param name="plain">The variables that have such values.</param>
    static bool IsPlain(Node n, HashSet<string> plain) =>
        n switch
        {
            IntegerNode or FloatNode or SymbolNode or NilNode or TrueNode or FalseNode => true,
            LocalVariableReadNode x => plain.Contains(x.name),
            LocalVariableWriteNode x => IsPlain(x.value, plain), // a = b = 0
            ParenthesesNode { body: StatementsNode { body: [var one] } } => IsPlain(one, plain),
            CallNode { receiver: { } left, block: null, arguments: ArgumentsNode { arguments: [var right] } } x => IsArithmetic(x.name)
                && IsPlain(left, plain)
                && IsPlain(right, plain),
            _ => false,
        };
}
