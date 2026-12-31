using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// For lib/objspace.so.rb. An object of Ruby is one of .NET, and what only it uses: arrays, collections and small objects of the runtime. Fields
/// tell what belongs to it and which other objects of Ruby it refers to. .NET does not tell sizes, but how much memory a new object takes.
/// </summary>
static class ObjectSpaces
{
    /// <summary>The bytes of an object without what it refers to, for types that always have the same size.</summary>
    static readonly ConcurrentDictionary<Type, long> sizes = [];

    /// <summary>The fields with references, also those of structs in it.</summary>
    static readonly ConcurrentDictionary<Type, FieldInfo[]> fields = [];

    static long Allocated(Func<object> make)
    {
        GC.SuppressFinalize(make()); // the first time, .NET also makes what it needs for that
        long before = GC.GetAllocatedBytesForCurrentThread();
        var made = make();
        long size = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.SuppressFinalize(made); // it was never initialized
        return size;
    }

    /// <summary>For arrays, by their type: the bytes of eight elements and of what comes before the first.</summary>
    static readonly ConcurrentDictionary<Type, (double Element, long Start)> arrays = [];

    static long SizeOf(object o)
    {
        var type = o.GetType();
        if (o is not Array array)
            return sizes.GetOrAdd(type, static t => Allocated(() => RuntimeHelpers.GetUninitializedObject(t)));
        var (element, start) = arrays.GetOrAdd(type, static t =>
        {
            var lengths = new int[t.GetArrayRank()]; // not in there, as it takes memory, too
            long none = Allocated(() => Array.CreateInstance(t.GetElementType(), lengths)),
                some = t.IsSZArray ? Allocated(() => Array.CreateInstance(t.GetElementType(), 1000)) : none;
            return ((some - none) / 1000.0, none);
        });
        return (start + (long)Math.Ceiling(element * array.LongLength) + 7) / 8 * 8;
    }

    static FieldInfo[] FieldsOf(Type type) =>
        fields.GetOrAdd(type, static type =>
        {
            var found = new List<FieldInfo>();
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (Refers(f.FieldType) && f.Name != nameof(RBasic.Class)) // the class is known, and the one of a part is not to be seen
                        found.Add(f);
            return [.. found];
        });

    /// <summary>Whether a value of the type can have a reference to an object.</summary>
    static bool Refers(Type t) => !t.IsPointer && !t.IsPrimitive && !t.IsEnum && (!t.IsValueType || FieldsOf(t).Length > 0);

    /// <summary>Whether something that is no object of Ruby belongs to the one that refers to it, and not to the runtime, a class or .NET.</summary>
    static bool Owned(object o) =>
        o switch
        {
            Array a => a.Length > 0, // all empty ones can be the same
            Code or Shape or REnc or Delegate or MemberInfo or string => false,
            Transcoder or TranscoderRun or TranscoderState => false, // nearly all of it are tables that all converters share
            _ => o.GetType() is { Namespace: { } name } t
                && (t.DeclaringType ?? t) is var outer
                && (outer.IsGenericType && outer.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>)
                    || name is "System.Collections.Generic" or "System.Collections.Concurrent" || t.Assembly == typeof(RT).Assembly || t.Assembly == typeof(ObjectSpaces).Assembly),
        };

    /// <summary>
    /// Whether a program never sees this one, but only what it refers to: the hash in a Set, the box of a number in a variable, the trace of an error.
    /// </summary>
    static bool IsPart(RBasic o) => o is RHash { OfSet: true } || o.Class == null;

    /// <summary>The size of an object with what belongs to it, and the objects of Ruby that it refers to.</summary>
    static (long Size, List<RBasic> Others) Explore(RBasic start)
    {
        long size = SizeOf(start) + (start is RObject { SizeOutside: var outside } ? outside : 0);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { start };
        var others = new List<RBasic>();
        var primitive = CPrimitive; // not for programs
        var next = new Queue<object>();
        void Found(object o)
        {
            if (o == null)
                return;
            if (o is Value v)
                o = IsImmediate(v) ? null : v.O;
            if (o is RBasic other && !IsPart(other))
            {
                if (!IsImmediate(new(other)) && other != primitive && seen.Add(other))
                    others.Add(other);
            }
            else if (o is ValueType) // in a field or in an array
                Fields(o);
            else if (o is ProcMethod { Block: var block }) // from define_method
                Found(block);
            else if (o is Env && seen.Add(o)) // the variables of a method belong to all its blocks, so nobody counts them
                next.Enqueue(o);
            else if (o != null && (o is RBasic || Owned(o)) && seen.Add(o))
            {
                size += SizeOf(o);
                next.Enqueue(o);
            }
        }
        void Fields(object o)
        {
            foreach (var f in FieldsOf(o.GetType()))
                Found(f.GetValue(o));
        }

        Found(start.Class);
        if (start is RArray a) // the array of .NET can still have elements that were removed
        {
            if (a.Content is Array { Length: > 0 } items)
                size += SizeOf(items);
            for (int i = 0; a.TryGet(i, out var x); i++)
                Found(x);
        }
        else
            Fields(start);
        // what is inside of an object is in arrays without a type of their own, of which reflection only sees the first element
        if (start is RStruct record)
            for (int i = 0; i < record.Fields.Members.Length; i++)
                Found(record.Slot(i).Get());
        if (start is RObject holder)
            foreach (var name in holder.Shape.Names)
                Found(IvAt(holder, name));
        else if (side.TryGetValue(start, out var variables))
            Found(variables);
        if (start is ThreadObj { FiberOrRoot.LocalsIfAny: { } locals }) // for Thread#[]; the memory is the Fiber's
            foreach (var (_, v) in locals)
                Found(v);
        while (next.TryDequeue(out var o))
            if (o is not Array array)
                Fields(o);
            else if (Refers(array.GetType().GetElementType()))
                foreach (var x in array)
                    Found(x);
        return (size, others);
    }

    static bool IsImmediate(Value v) => IsNumber(v) || v.IsNil || v.O is RSymbol || v.O == TrueO || v.O == FalseO;

    static string TypeOf(RBasic o) =>
        o switch
        {
            RString => "STRING",
            RArray => "ARRAY",
            RHash => "HASH",
            RClass { IsMod: true } => "MODULE",
            RClass => "CLASS",
            RBig => "BIGNUM",
            RRegexp => "REGEXP",
            RMatch => "MATCH",
            RStruct => "STRUCT",
            IoObj => "FILE",
            _ => ClassOf(new(o)).Real().Name switch
            {
                "Rational" => "RATIONAL",
                "Complex" => "COMPLEX",
                _ => o is RObject { IsPlain: true } ? "OBJECT" : "DATA",
            },
        };

    static void Quote(StringBuilder to, ReadOnlySpan<byte> ascii)
    {
        to.Append('"');
        foreach (byte b in ascii)
            _ = b switch
            {
                (byte)'\\' => to.Append(@"\\"),
                (byte)'"' => to.Append("\\\""),
                (byte)'\b' => to.Append(@"\b"),
                (byte)'\t' => to.Append(@"\t"),
                (byte)'\f' => to.Append(@"\f"),
                (byte)'\n' => to.Append(@"\n"),
                (byte)'\r' => to.Append(@"\r"),
                < 32 or 127 => to.Append(CultureInfo.InvariantCulture, $"\\u{b:x4}"),
                _ => to.Append((char)b),
            };
        to.Append('"');
    }

    /// <summary>Not what a method of the program says.</summary>
    static Value NameOf(RClass c) => CModule.Find("name").Call0(new(c), null);

    /// <summary>One line of JSON, as in CRuby, but without what only objects of CRuby have, such as slot_size.</summary>
    static string Dump(Value v)
    {
        if (v.IsNil)
            return "null";
        var to = new StringBuilder();
        if (v.O is RSymbol symbol)
        {
            to.Append("{\"type\":\"SYMBOL\", \"value\":");
            Quote(to, SymStr(symbol).Sp);
            return to.Append('}').ToString();
        }
        if (v.IsFlo && !double.IsFinite(ToDouble(v))) // no numbers of JSON
            return $"{{\"type\":\"FLOAT\", \"frozen\":true, \"value\":\"{Str(Send(CKernel, "format", V("%g"), v))}\"}}\n";
        if (IsImmediate(v))
            return Str(v.IsFlo ? Send(CKernel, "format", V("%#g"), v) : Send(v, "to_s"));
        var o = v.O;
        var (size, others) = Explore(o);
        to.Append(CultureInfo.InvariantCulture, $"{{\"address\":\"{AddressOf(o)}\", \"type\":\"{TypeOf(o)}\", \"class\":\"{AddressOf(ClassOf(v))}\"");
        if (o.Frozen)
            to.Append(", \"frozen\":true");
        switch (o)
        {
            case RString s:
                var text = s.Settled;
                to.Append(CultureInfo.InvariantCulture, $", \"bytesize\":{text.L}");
                if (text.L > 0 && text.Ascii && text.Enc.AsciiCompatible)
                {
                    to.Append(", \"value\":");
                    Quote(to, text.Sp);
                }
                if (text.Enc != REnc.Binary)
                    to.Append(CultureInfo.InvariantCulture, $", \"encoding\":\"{text.Enc.Name}\"");
                bool valid = Truthy(Send(v, "valid_encoding?"));
                to.Append(text.Ascii ? ", \"coderange\":\"7bit\"" : valid ? ", \"coderange\":\"valid\"" : ", \"coderange\":\"broken\", \"broken\":true");
                break;
            case RArray a:
                to.Append(CultureInfo.InvariantCulture, $", \"length\":{a.Count}");
                break;
            case RHash h:
                to.Append(CultureInfo.InvariantCulture, $", \"size\":{h.Count}");
                if (h.DefP != null)
                    to.Append(CultureInfo.InvariantCulture, $", \"default\":\"{AddressOf(h.DefP)}\"");
                break;
            case RClass c:
                if (c.Super != null)
                    to.Append(CultureInfo.InvariantCulture, $", \"superclass\":\"{AddressOf(c.Super)}\"");
                if (NameOf(c).O is RString name)
                {
                    to.Append(", \"name\":");
                    Quote(to, name.Sp);
                }
                else if (NameOf(c.Real()).O is RString real)
                {
                    to.Append(", \"real_class_name\":");
                    Quote(to, real.Sp);
                }
                if (c.IsSing)
                    to.Append(", \"singleton\":true");
                break;
            case IoObj { Stream: not null } when !Truthy(Send(v, "closed?")): // null in one from allocate
                to.Append(CultureInfo.InvariantCulture, $", \"fd\":{Str(Send(Send(v, "fileno"), "to_s"))}");
                break;
            case RObject { IsPlain: true } plain when TypeOf(o) == "OBJECT":
                to.Append(CultureInfo.InvariantCulture, $", \"ivars\":{plain.Shape.Names.Length}");
                break;
        }
        if (others.Where(x => x != ClassOf(v)).ToArray() is { Length: > 0 } references)
            to.Append(", \"references\":[").AppendJoin(", ", references.Select(x => $"\"{AddressOf(x)}\"")).Append(']');
        if (Allocations.Of(v) is { } origin)
        {
            if (origin.Place is { File: { } file, Line: var line })
            {
                to.Append(", \"file\":");
                Quote(to, Encoding.UTF8.GetBytes(file));
                to.Append(CultureInfo.InvariantCulture, $", \"line\":{line}");
            }
            if (origin.Method.Name is { } method)
            {
                to.Append(", \"method\":");
                Quote(to, Encoding.UTF8.GetBytes(method));
            }
            to.Append(CultureInfo.InvariantCulture, $", \"generation\":{origin.Generation}");
        }
        return to.Append(CultureInfo.InvariantCulture, $", \"memsize\":{size}}}\n").ToString();
    }

    /// <summary>Appends to a String, or writes to an IO.</summary>
    static void Write(Value to, StringBuilder text)
    {
        Send(to, to.O is RString ? "<<" : "write", V(text.ToString()));
        text.Clear();
    }

    /// <summary>A line for each object that each_object finds. The roots and the shapes of CRuby, and empty slots, have no counterpart.</summary>
    /// <param name="since">Only what was made while allocations were traced, and not before the garbage collection with this number. Nil for all.</param>
    static void DumpAll(Value to, Value since)
    {
        const int enough = 1 << 20;
        var text = new StringBuilder();
        long first = since.IsNil ? 0 : ToLong(since);
        foreach (var x in ObjectsOfKind(CBasic).ToArray())
        {
            if (x.O == to.O || !since.IsNil && !(Allocations.Of(x)?.Generation >= first))
                continue;
            text.Append(Dump(x));
            if (text.Length > enough)
                Write(to, text);
        }
        Write(to, text);
    }

    static readonly Lock tracing = new();
    static int tracers;

    /// <summary>Each start needs a stop.</summary>
    static void Trace(bool on)
    {
        if (on)
            MakeAllObjects();
        lock (tracing)
        {
            tracers = Math.Max(0, tracers + (on ? 1 : -1));
            Allocations.Wanted = tracers > 0;
        }
    }

    public static void Define()
    {
        var space = Sing((RClass)CObject.K["ObjectSpace"].O);
        D1(space, "memsize_of", (s, v) => IsImmediate(v) ? 0L : Explore(v.O).Size);
        DA(space, "memsize_of_all", 0, 1, (s, b, a) =>
        {
            var c = a.Length == 0 || a[0].IsNil ? CObject : a[0].O as RClass ?? throw Err(CTypeError, "class or module required");
            long all = 0;
            foreach (var x in ObjectsOfKind(c).ToArray())
                all += Explore(x.O).Size;
            return all;
        });
        D1(space, "reachable_objects_from", (s, v) => IsImmediate(v) ? Nil : new RArray([.. Explore(v.O).Others.Select(x => new Value(x))]));
        DA(space, "_dump", 2, 2, (s, b, a) =>
        {
            var text = V(Dump(a[0]));
            if (a[1].O is RString)
                return Send(a[1], "<<", text);
            Send(a[1], "write", text);
            Send(a[1], "flush");
            return a[1];
        });
        DA(space, "_dump_all", 4, 4, (s, b, a) =>
        {
            DumpAll(a[0], a[2]);
            if (a[0].O is not RString)
                Send(a[0], "flush");
            return a[0];
        });
        D0(space, "trace_object_allocations_start", s =>
        {
            Trace(true);
            return Nil;
        });
        D0(space, "trace_object_allocations_stop", s =>
        {
            Trace(false);
            return Nil;
        });
        D0(space, "trace_object_allocations_clear", s =>
        {
            Allocations.Known.Origins.Clear();
            return Nil;
        });
        D1(space, "allocation_sourcefile", (s, v) => Allocations.Of(v)?.Place is { File: { } file } ? V(file) : Nil);
        D1(space, "allocation_sourceline", (s, v) => Allocations.Of(v)?.Place is { Line: var line } ? (long)line : Nil);
        D1(space, "allocation_class_path", (s, v) => Allocations.Of(v)?.Method.In is { } name ? V(name) : Nil);
        D1(space, "allocation_method_id", (s, v) => Allocations.Of(v)?.Method.Name is { } name ? RSymbol.Get(name) : Nil);
        D1(space, "allocation_generation", (s, v) => Allocations.Of(v) is { } origin ? (long)origin.Generation : Nil);
        Impossible(
            space,
            NoSlots,
            "_dump_shapes", "reachable_objects_from_root", "count_objects_size", "count_symbols", "count_nodes", "count_tdata_objects", "count_imemo_objects"
        );
        // CRuby's objspace.rb defines this one later, and it would first make a file for the result. So another goes in front of it
        var front = (RClass)Send(CModule, "new").O;
        Impossible(front, NoSlots, "dump_shapes");
        Send(space, "prepend", front);
    }
}
