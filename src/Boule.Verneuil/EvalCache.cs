using System.Reflection;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Keeps the compiled code of strings given to eval, class_eval and instance_eval, for the next time that the same string comes in the same place. Without that a
/// template that is compiled for each page takes 100 times as long as in CRuby, and more memory each time, as .NET never frees machine code.
/// See "Strings that come again" in docs/architecture.md.
/// </summary>
static class EvalCache
{
    const int Most = 1000,
        MostSource = 2_000_000; // bytes

    // turned off to compare
    static readonly bool isOn = Environment.GetEnvironmentVariable("BOULE_EVAL_CACHE") != "0";
    static readonly Dictionary<Key, LinkedListNode<Kept>> all = new(); // lock it
    static readonly LinkedList<Kept> order = new(); // the last used first
    static int size;

    // what came once. Most strings do not come again, and the trees of their methods can take 100 KB each
    static readonly HashSet<Key> once = new();
    static readonly Queue<Key> onceInOrder = new();

    /// <summary>All that the code depends on, except for what CodeUse and RT.Extend deal with.</summary>
    /// <param name="Scope">What is around the string, by reference: the same call has the same.</param>
    /// <param name="Class">As backtraces name it, or "".</param>
    internal readonly record struct Key(int Hash, int Length, string File, int Line, string Encoding, string Via, bool Keep, Scope Scope, string Class, string Program, int Warnings, bool PowerAssert, string Name = null);

    /// <returns>Null if the code is not to be kept.</returns>
    public static Found? Find(byte[] source, string encoding, string file, int line, BindObj b, string via, bool keep)
    {
        // a scope that is made anew each time is never found again
        if (!isOn || b.S.Rebuilt || b.Home.Refs != null || RT.WantsProbes || RT.HasDebugger || CoveredFile.IsSetUp || RT.IsCut(b))
            return null;
        string name = null;
        if (NameIn(source) is (var start, > 0 and var length))
        {
            name = System.Text.Encoding.ASCII.GetString(source, start, length);
            source = [.. source.AsSpan(0, start), .. source.AsSpan(start + length)];
        }
        var hash = new HashCode();
        hash.AddBytes(source);
        var key = new Key(
            hash.ToHashCode(), source.Length, file, line, encoding, via, keep, b.S,
            b.Home.Cref?.C is { } c ? Backtrace.ClassLabel(c) : "", Backtrace.ProgramOf(b.Home), RT.WarningLevel, RT.HasPowerAssert
        );
        lock (all)
        {
            if (all.TryGetValue(key, out var known) && known.Value.NeedsName)
            {
                key = key with { Name = name };
                all.TryGetValue(key, out known);
            }
            if (known != null)
            {
                order.Remove(known);
                if (known.Value.Source.AsSpan().SequenceEqual(source))
                {
                    order.AddFirst(known);
                    return known.Value.Never ? null : new Found(known.Value, name);
                }
                Drop(known.Value);
            }
            if (!once.Remove(key))
            {
                once.Add(key);
                onceInOrder.Enqueue(key);
                if (onceInOrder.Count > Most)
                    once.Remove(onceInOrder.Dequeue());
                return null;
            }
            var kept = new Kept(key, source);
            all[key] = order.AddFirst(kept);
            size += source.Length;
            while (order.Count > Most || size > MostSource && order.Count > 1)
            {
                var last = order.Last.Value;
                order.RemoveLast();
                Drop(last);
            }
            return new Found(kept, name);
        }
    }

    static void Drop(Kept kept)
    {
        all.Remove(kept.Key);
        size -= kept.Source.Length;
    }

    /// <summary>
    /// Rails gives each template that it compiles a method with another number in its name. So the name of a method with which the string begins does not count,
    /// if nothing in it can tell what it is (see TellsName).
    /// </summary>
    static (int At, int Length) NameIn(ReadOnlySpan<byte> source)
    {
        int at = 0;
        while (at < source.Length && source[at] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'#')
            if (source[at++] == '#')
                while (at < source.Length && source[at] != '\n')
                    at++;
        if (!source[at..].StartsWith("def "u8))
            return default;
        at += 4;
        int end = at;
        while (end < source.Length && (char.IsAsciiLetterOrDigit((char)source[end]) || source[end] == '_'))
            end++;
        return end > at && end < source.Length && source[end] == '(' ? (at, end - at) : default;
    }

    /// <summary>Whether the code can find out the name of the method that it is in. What is in text, as in the pages of web-console, does not count.</summary>
    static bool TellsName(Node n)
    {
        bool found = n is SuperNode or ForwardingSuperNode or AliasMethodNode
            || (n is CallNode c ? c.name : n is SymbolNode ? Loader.NameIn(n) : null)
                is "__method__" or "__callee__" or "binding" or "alias_method" or "eval" or "instance_eval" or "class_eval" or "module_eval";
        n.Kids(k => found = found || TellsName(k));
        return found;
    }

    sealed record Made(ConstructorInfo Make, FieldInfo Env, bool Extends);

    sealed record Definitions(ProgramNode Root, Func<int, string[]> VariablesAt, Dictionary<DefNode, AstUnit> Units, bool AnyName);

    internal sealed class Kept(Key key, byte[] source)
    {
        public Key Key => key;
        public byte[] Source => source;
        public volatile bool Never,
            NeedsName;
        public readonly CodeUse Use = new();

        // several threads can compile the same string at once
        public volatile object Code; // Made or Definitions
    }

    /// <param name="name">Of the method that the string begins with, if the source of `kept` is without it.</param>
    internal readonly struct Found(Kept kept, string name)
    {
        public CodeUse Use => kept.Use;

        /// <summary>False if the string has something that must not be kept. It is not asked again then.</summary>
        public bool CanKeep(ProgramNode root)
        {
            kept.Never = root.HasWarned || root.Refines || root.AsksBlocks || root.MentionsTracePoint || root.CallsDebugger || root.LoadsDebugger
                || IsLiteral(root) || HasOwnState(root)
                || Compiler.ChecksTypes(kept.Key.File) && RbsComments.MayBeIn(kept.Source); // a TypeSite remembers classes
            return !kept.Never;
        }

        public void Keep(Proc code, bool extends)
        {
            if (!HasName(false))
                return;
            var type = code.GetType();
            kept.Code = new Made(type.GetConstructor([]), type.GetField("e") is { } e && e.GetValue(code) != null ? e : null, extends);
        }

        public void Keep(ProgramNode root, Func<int, string[]> variablesAt, Dictionary<DefNode, AstUnit> units)
        {
            bool any = kept.Key.Name == null && name != null && root.statements is StatementsNode { body: [DefNode { receiver: null }] } && !TellsName(root);
            if (HasName(any))
                kept.Code = new Definitions(root, variablesAt, units, any);
        }

        /// <summary>Whether the code is only found by those that it is right for. Else the next ones look with the name, too.</summary>
        bool HasName(bool any)
        {
            if (any || name == null || kept.Key.Name != null)
                return true;
            kept.NeedsName = true;
            return false;
        }

        /// <summary>Does what the string does up to where its code runs.</summary>
        /// <param name="code">What is left to run, or null.</param>
        public bool Again(string file, BindObj b, string via, out Proc code, out Value literal)
        {
            code = null;
            literal = default;
            kept.Use.Note(b.Home.Cref);
            switch (kept.Code)
            {
                case Definitions d:
                    if (Compiler.Define(d.Root, file, b, via, kept.Use, d.VariablesAt, d.Units, d.AnyName ? name : null) is not { } value)
                        return false;
                    literal = value;
                    return true;
                case Made m:
                    code = (Proc)m.Make.Invoke(null);
                    m.Env?.SetValue(code, b.E);
                    (code.Self, code.Home, code.OuterBlk) = (b.Self, b.Home, b.Blk);
                    b.Extends = m.Extends;
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>Each eval of `4r` or `/a/` gives another object, which the program can see. Not worth it where the literal is only a part.</summary>
    static bool IsLiteral(Node n)
    {
        if (n is not (ProgramNode or StatementsNode or ArrayNode or ParenthesesNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode or RegularExpressionNode
            or RangeNode or StringNode or SymbolNode or NilNode or TrueNode or FalseNode))
            return false;
        bool all = true;
        n.Kids(k => all = all && IsLiteral(k));
        return all;
    }

    /// <summary>Whether something is evaluated only once for its place in the source, or before all else.</summary>
    static bool HasOwnState(Node n)
    {
        bool found = n is PostExecutionNode or PreExecutionNode or FlipFlopNode
            || n is InterpolatedRegularExpressionNode or InterpolatedMatchLastLineNode && (n.Flags & RegularExpressionFlags.ONCE) != 0;
        n.Kids(k => found = found || HasOwnState(k));
        return found;
    }
}
