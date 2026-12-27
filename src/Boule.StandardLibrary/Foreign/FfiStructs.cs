using Boule.Runtime;
using System.Runtime.CompilerServices;

namespace Boule.StandardLibrary;

using static Ffi;
using static Boule.Runtime.RT;

static unsafe partial class Ffi
{
    static FfiStruct Stru(Value v) => (FfiStruct)v.O;

    static FfiLayout LayoutOf(RClass c)
    {
        c = c.Real();
        if (!IvDef(c, "@layout"))
            throw Err(CRuntimeError, $"no Struct layout configured for {c.Label}");
        return IvAt(c, "@layout").O as FfiLayout ?? throw Err(CRuntimeError, $"invalid Struct layout for {c.Label}");
    }

    static FfiMemory NewMemory(long size, long count, bool clear)
    {
        var m = new FfiMemory(CFfiMemoryPointer) { AutoRelease = true };
        m.Allocate(size, count, clear);
        return m;
    }

    /// <summary>The struct, with memory of its own if it was made without any.</summary>
    static FfiStruct Ready(Value v)
    {
        var s = Stru(v);
        s.Layout ??= LayoutOf(ClassOf(v));
        if (s.Pointer.IsNil)
            s.Pointer = NewMemory(s.Layout.Size, 1, true);
        return s;
    }

    static FfiField FieldOf(FfiLayout layout, Value name) =>
        layout.Map.TryGetValue(name.O is RString t ? RSymbol.Get(t.ToString()) : name.O ?? NilO, out var f) && name.O is RSymbol
            ? f
            : throw Err(CArgumentError, $"No such field '{ToS(name)}'");

    static Value ReadField(FfiMemory m, FfiField f) =>
        f.Type.Kind == Native.String && m.Address == 0 ? Nil : ReadNative(f.Type.Kind, m, f.Offset);

    static bool Characters(FfiArray t) => t.Element.Kind is Native.Int8 or Native.UInt8;

    /// <summary>Struct#[], as a class of its own so that calls need no delegate.</summary>
    sealed class FfiStructGet : M1
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Call1(Value s, Proc b, Value name)
        {
            var o = Ready(s);
            var f = FieldOf(o.Layout, name);
            return f.Simple ? ReadField(Mem(o.Pointer), f) : Send(f, "get", o.Pointer);
        }
    }

    sealed class FfiStructSet : M2
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Call2(Value s, Proc b, Value name, Value v)
        {
            Fz(s.O);
            var o = Ready(s);
            var f = FieldOf(o.Layout, name);
            if (f.Simple)
            {
                WriteNative(f.Type.Kind, Mem(o.Pointer), f.Offset, v);
                GC.KeepAlive(o);
            }
            else
                Send(f, "put", o.Pointer, v);
            if (f.NeedsReference)
                lock (o)
                    (o.References ??= [])[f] = v;
            return v;
        }
    }

    static void DefineFfiStructs(FfiClassMaker In)
    {
        var L = CFfiLayout = In(CFfi, "StructLayout", CFfiType, c => new FfiLayout(c) { Kind = Native.Struct });
        var F = CFfiField = In(L, "Field", CObject, c => new FfiField(c));
        static FfiField Fi(Value v) => (FfiField)v.O;
        DA(F, "initialize", 3, -1, (s, b, a) =>
        {
            var f = Fi(s);
            f.Name = a[0].O as RSymbol
                ?? (a[0].O is RString n ? RSymbol.Get(n.ToString()) : throw Err(CTypeError, $"wrong argument type {Named(a[0])} (expected Symbol/String)"));
            f.Offset = (int)ToU32(a[1].O == null ? a[1] : throw Err(CTypeError, $"wrong argument type {Named(a[1])} (expected Integer)"));
            f.Type = a[2].O as FfiType ?? throw Err(CTypeError, $"wrong argument type {Named(a[2])} (expected FFI::Type)");
            f.Simple = IsSimple(f.Type.Kind);
            bool Asks(Value v) => Responds(v, "reference_required?") && Truthy(Send(v, "reference_required?"));
            f.NeedsReference = f.Type.Real.Kind is Native.Function or Native.Pointer || Asks(s) || Asks(a[2]);
            f.Frozen = true;
            return s;
        });
        D0(F, "offset", s => (long)Fi(s).Offset);
        D0(F, "size", s => (long)Fi(s).Type.Size);
        D0(F, "alignment", s => (long)Fi(s).Type.Align);
        D0(F, "type", s => Fi(s).Type);
        D0(F, "name", s => Fi(s).Name);
        D1(F, "get", (s, p) =>
            Fi(s).Simple ? ReadField(Mem(p), Fi(s)) : throw Err(CArgumentError, $"get not supported for {ClassOf(Fi(s).Type).Label}")
        );
        Def(F, "put", new Bi2((s, p, v) =>
        {
            if (!Fi(s).Simple)
                throw Err(CArgumentError, $"put not supported for {ClassOf(Fi(s).Type).Label}");
            WriteNative(Fi(s).Type.Kind, Mem(p), Fi(s).Offset, v);
            return s;
        }));
        foreach (var n in new[] { "Number", "String", "Pointer" })
            In(L, n, F);
        var function = In(L, "Function", F);
        D1(function, "get", (s, p) => NewFunction((FfiFunctionType)Fi(s).Type, ReadNative(Native.Pointer, Mem(p), Fi(s).Offset)));
        Def(function, "put", new Bi2((s, p, v) =>
        {
            if (!v.IsNil && v.O is not FfiFunction)
                v = v.O is Proc || Responds(v, "call")
                    ? CallbackFor((FfiFunctionType)Fi(s).Type, v)
                    : throw Err(CTypeError, "wrong type (expected Proc or Function)");
            WriteNative(Native.Pointer, Mem(p), Fi(s).Offset, v);
            return s;
        }));

        var S = CFfiStruct = In(CFfi, "Struct", CObject, c => new FfiStruct(c));
        var I = CFfiInlineArray = In(S, "InlineArray", CObject, c => new FfiInlineArray(c));
        CFfiCharArray = In(L, "CharArray", I);
        var array = In(L, "Array", F);
        D1(array, "get", (s, p) => Send(Characters((FfiArray)Fi(s).Type) ? CFfiCharArray : CFfiInlineArray, "new", p, s));
        Def(array, "put", new Bi2((s, p, v) =>
        {
            var t = (FfiArray)Fi(s).Type;
            if (!Characters(t) || v.O is not RString text)
                throw Err(CNotImpl, "cannot set array field");
            if (text.L > t.Length)
                throw Err(CIndexError, $"String is longer ({text.L} bytes) than the char array ({t.Length} bytes)");
            Send(p, text.L < t.Length ? "put_string" : "put_bytes", (long)Fi(s).Offset, v);
            return v;
        }));

        static FfiLayout La(Value v) => (FfiLayout)v.O;
        DA(L, "initialize", 3, 3, (s, b, a) =>
        {
            var l = La(s);
            var fields = ToAry(a[0]).ToArray();
            int size = ToI32(a[1]),
                align = ToI32(a[2]);
            (l.Size, l.Align) = ((size - 1 | align - 1) + 1, align);
            (l.Fields, l.Names) = (new(), new());
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i].O as FfiField ?? throw Err(CTypeError, $"wrong type for field {i}.");
                if (f.Type.Size == 0 && i < fields.Length - 1)
                    throw Err(CTypeError, $"type of field {i} has zero size");
                l.Map[f.Name] = f;
                l.Fields.Push(f);
                l.Names.Push(f.Name);
            }
            if (l.Size == 0)
                throw Err(CRuntimeError, "Struct size is zero");
            l.Fields.Frozen = l.Names.Frozen = l.Frozen = true;
            return s;
        });
        D1(L, "[]", (s, n) => n.O != null && La(s).Map.TryGetValue(n.O, out var f) ? f : Nil);
        D0(L, "fields", s => new RArray(La(s).Fields.ToArray()));
        D0(L, "to_a", s => new RArray(La(s).Fields.ToArray()));
        D0(L, "members", s => new RArray(La(s).Names.ToArray()));
        D0(L, "__union!", s => s); // the .NET struct has the real fields

        var V = CFfiByValue = In(CFfi, "StructByValue", CFfiType, c => new FfiByValue(c) { Kind = Native.Struct });
        CFfiType.K["Struct"] = V;
        DA(V, "initialize", 1, 1, (s, b, a) =>
        {
            var t = (FfiByValue)s.O;
            t.Layout = a[0].O is RClass c ? IvAt(c, "@layout").O as FfiLayout : null;
            if (t.Layout == null)
                throw Err(CTypeError, "wrong type in @layout ivar (expected FFI::StructLayout)");
            (t.Of, t.Size, t.Align) = ((RClass)a[0].O, t.Layout.Size, t.Layout.Align);
            return s;
        });
        D0(V, "layout", s => ((FfiByValue)s.O).Layout);
        D0(V, "struct_class", s => ((FfiByValue)s.O).Of);

        DA(S, "initialize", 0, -1, (s, b, a) =>
        {
            var o = Stru(s);
            o.Layout = a.Length > 1
                ? Send(ClassOf(s).Real(), "layout", a[1..]).O as FfiLayout ?? throw Err(CRuntimeError, "Invalid Struct layout")
                : LayoutOf(ClassOf(s));
            if (a.Length > 0 && !a[0].IsNil)
                o.Pointer = Mem(a[0]);
            else
                Ready(s);
            return s;
        });
        DA(S, "initialize_copy", 1, 1, (s, b, a) =>
        {
            FfiStruct to = Stru(s),
                from = Stru(a[0]);
            if (to == from)
                return s;
            (to.Layout, to.Pointer) = (from.Layout, from.Pointer);
            var source = Mem(from.Pointer);
            if (source.Address != 0)
            {
                var copy = NewMemory(1, from.Layout.Size, false);
                Buffer.MemoryCopy((void*)source.Address, (void*)copy.Address, copy.Size, copy.Size);
                to.Pointer = copy;
                GC.KeepAlive(source);
            }
            to.References = from.References == null ? null : new(from.References);
            return s;
        });
        void SetPointer(Value s, Value p)
        {
            Fz(s.O);
            var m = p.O as FfiMemory ?? throw Err(CTypeError, $"wrong argument type {Named(p)} (expected Pointer or Buffer)");
            var layout = Stru(s).Layout ??= LayoutOf(ClassOf(s));
            if (layout.Size > m.Size)
                throw Err(CArgumentError, $"memory of {m.Size} bytes too small for struct {ClassOf(s).Real().Label} (expected at least {layout.Size})");
            Stru(s).Pointer = p;
        }
        DA(S, "order", 0, 1, (s, b, a) =>
        {
            var o = Send(Ready(s).Pointer, "order", a);
            if (a.Length == 0)
                return o;
            var copy = DupV(s);
            SetPointer(copy, o);
            return copy;
        });
        D0(S, "pointer", s => Stru(s).Pointer);
        D0(S, "layout", s => Stru(s).Layout == null ? Nil : Stru(s).Layout);
        D1(S, "pointer=", (s, p) =>
        {
            SetPointer(s, p);
            return s;
        });
        D1(S, "layout=", (s, l) =>
        {
            Fz(s.O);
            Stru(s).Layout = l.O as FfiLayout ?? throw Err(CTypeError, $"wrong argument type {Named(l)} (expected FFI::StructLayout)");
            return s;
        });
        S.M["pointer="].V = S.M["layout="].V = Vis.Private;
        Def(S, "[]", new FfiStructGet());
        Def(S, "[]=", new FfiStructSet());
        D0(S, "null?", s => Mem(Ready(s).Pointer).Address == 0);

        static FfiInlineArray Ar(Value v) => (FfiInlineArray)v.O;
        static long Offset(FfiInlineArray r, Value index)
        {
            int i = ToI32(index);
            if (i < 0 || i >= r.Type.Length && r.Type.Length > 0)
                throw Err(CIndexError, $"index {i} out of bounds");
            return r.Field.Offset + (long)i * r.Type.Element.Size;
        }
        DA(I, "initialize", 2, 2, (s, b, a) =>
        {
            (Ar(s).Memory, Ar(s).Field) = (Mem(a[0]), Fi(a[1]));
            Ar(s).Type = (FfiArray)Ar(s).Field.Type;
            return s;
        });
        D0(I, "size", s => (long)Ar(s).Type.Length);
        D1(I, "[]", (s, i) =>
        {
            var r = Ar(s);
            var t = r.Type.Element;
            if (IsSimple(t.Real.Kind))
            {
                var v = ReadNative(t.Real.Kind, r.Memory, Offset(r, i));
                return t is FfiMapped m ? Send(m.Converter, "from_native", v, Nil) : v;
            }
            if (t is not FfiByValue of)
                throw Err(CArgumentError, $"get not supported for {ClassOf(t).Label}");
            return Send(of.Of, "new", Send(r.Memory, "slice", Offset(r, i), (long)t.Size));
        });
        Def(I, "[]=", new Bi2((s, i, v) =>
        {
            Fz(s.O);
            var r = Ar(s);
            var t = r.Type.Element;
            if (IsSimple(t.Real.Kind))
                WriteNative(t.Real.Kind, r.Memory, Offset(r, i), t is FfiMapped m ? Send(m.Converter, "to_native", v, Nil) : v);
            else if (t.Kind == Native.Struct)
            {
                long at = Offset(r, i);
                var from = v.O is FfiStruct ? Mem(Ready(v).Pointer) : throw Err(CTypeError, "argument not an instance of struct");
                Buffer.MemoryCopy((void*)from.Check(0, t.Size, false), (void*)r.Memory.Check(at, t.Size, true), t.Size, t.Size);
                GC.KeepAlive(from);
            }
            else
                throw Err(CArgumentError, $"set not supported for {ClassOf(t).Label}");
            GC.KeepAlive(r);
            return v;
        }));
        D0(I, "to_ptr", s => Send(Ar(s).Memory, "slice", (long)Ar(s).Field.Offset, (long)Ar(s).Type.Size));
        foreach (var n in new[] { "to_s", "to_str" })
            D0(CFfiCharArray, n, s => Send(Ar(s).Memory, "get_string", (long)Ar(s).Field.Offset, (long)Ar(s).Type.Length));
    }
}
