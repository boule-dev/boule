using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Classes, constants, instance variables, structs of C
public static unsafe partial class Api
{
    // ---- classes

    public static long boule_constant(long path)
    {
        Value v = CObject;
        foreach (var name in Text(path).Split("::"))
            v = ConstIn((RClass)v.O, name);
        Handles.KeepForever(v.O); // C has it in a variable
        return ToC(v);
    }

    static long Define(RClass scope, string name, RClass super)
    {
        if (TryOwn(scope, name, out var old))
        {
            if (super == null)
                return old.O is RClass { IsMod: true } ? ToC(old) : throw Err(CTypeError, $"{Full(scope, name)} is not a module ({ClassOf(old).Real().Name})");
            if (old.O is not RClass { IsMod: false } c)
                throw Err(CTypeError, $"{Full(scope, name)} is not a class ({ClassOf(old).Real().Name})");
            if (c.Super.Real() != super)
                throw Err(CTypeError, $"superclass mismatch for class {Full(scope, name)} ({c.Super.Real().Name} is given but was {super.Name})"); // CRuby has them the wrong way round
            return ToC(old);
        }
        using var _ = new Outside();
        var made = NewClass(null, super, super == null);
        ConstWriteAt(scope, name, made, null);
        if (super != null)
            Inherited(made);
        Handles.KeepForever(made); // C has it in a variable, as in CRuby
        return ToC(made);
    }

    static string Full(RClass scope, string name) => scope == CObject ? name : $"{scope.Name}::{name}";

    static bool TryOwn(RClass scope, string name, out Value v)
    {
        using var _ = new Outside(); // an autoload
        v = Nil;
        if (!ConstDefined(scope, RSymbol.Get(name), scope == CObject))
            return false;
        v = ConstGet(scope, RSymbol.Get(name), scope == CObject);
        return true;
    }

    public static long rb_define_class(long name, long super) => Define(CObject, Text(name), Module(super));

    public static long rb_define_class_under(long scope, long name, long super) => Define(Module(scope), Text(name), Module(super));

    public static long rb_define_module(long name) => Define(CObject, Text(name), null);

    public static long rb_define_module_under(long scope, long name) => Define(Module(scope), Text(name), null);

    public static long rb_singleton_class(long v)
    {
        var c = ToC(Sing(ToRuby(v)));
        Refresh(v);
        return c;
    }

    public static long rb_obj_class(long v) => ToC(ClassOf(ToRuby(v)).Real());

    public static long rb_class_of(long v) => ToC(ClassOf(ToRuby(v)));

    public static long rb_obj_is_kind_of(long v, long c) => Bool(ClassOf(ToRuby(v)).Is(Module(c)));

    public static void boule_define(long module, long name, long function, int arity, int visibility)
    {
        var c = Module(module);
        var n = Text(name);
        var method = new CMethod(Handles.Code, (nint)function, arity) { V = visibility switch { 0 => Vis.Public, 1 => Vis.Private, _ => Vis.Protected }, Arity = arity };
        using var _ = new Outside(); // method_added
        Def(c, n, method);
        Tell(c, n, "added");
    }

    public static void rb_undef_method(long c, long name) => Def(Module(c), Text(name), new Undef());

    public static void rb_define_alloc_func(long c, long function)
    {
        var code = (Extension)Handles.Code;
        Module(c).Allocator = k => code.Call((nint)function, 0, [], k).O;
    }

    public static void rb_undef_alloc_func(long c) =>
        Module(c).Allocator = k => throw Err(CTypeError, $"allocator undefined for {k.Label}");

    // ---- constants

    public static void rb_define_const(long c, long name, long v)
    {
        var (scope, value) = (Module(c), ToRuby(v));
        using var _ = new Outside();
        ConstWriteAt(scope, Text(name), value, null);
    }

    public static void rb_const_set(long c, long id, long v)
    {
        var (scope, name, value) = (Module(c), Id.At(id).Symbol.Name, ToRuby(v));
        using var _ = new Outside();
        ConstWriteAt(scope, name, value, null);
    }

    static int Has(long c, long id, bool inherit)
    {
        var (scope, name) = (Module(c), Id.At(id).Symbol);
        using var _ = new Outside();
        return ConstDefined(scope, name, inherit) ? 1 : 0;
    }

    static long Constant(long c, long id, bool inherit)
    {
        var (scope, name) = (Module(c), Id.At(id).Symbol);
        Value v;
        using (new Outside())
            v = ConstGet(scope, name, inherit);
        return ToC(v);
    }

    public static int rb_const_defined(long c, long id) => Has(c, id, true);

    public static int rb_const_defined_at(long c, long id) => Has(c, id, false);

    public static long rb_const_get(long c, long id) => Constant(c, id, true);

    public static long rb_const_get_at(long c, long id) => Constant(c, id, false);

    // ---- instance variables. Those without @ are for C only, as in CRuby

    public static long rb_ivar_get(long o, long id) => ToC(IvGet(Id.At(id).Variable, ToRuby(o)));

    public static long rb_ivar_set(long o, long id, long v)
    {
        IvSet(Id.At(id).Variable, ToRuby(o), ToRuby(v));
        return v;
    }

    public static long rb_iv_get(long o, long name) => rb_ivar_get(o, Id.Of(RSymbol.Get(Text(name))));

    public static long rb_iv_set(long o, long name, long v) => rb_ivar_set(o, Id.Of(RSymbol.Get(Text(name))), v);

    // ---- objects

    public static long rb_obj_freeze(long v)
    {
        if (IsObject(v))
        {
            if (Peek(v) is RString s)
                s.Freeze();
            else
                Peek(v).Frozen = true;
            Handles.Refresh((byte*)v);
        }
        return v;
    }

    public static void rb_error_frozen_object(long v)
    {
        Fz(ToRuby(v).O);
        throw Err(CFrozenError, "can't modify frozen " + ClassOf(ToRuby(v)).Real().Label);
    }

    public static long rb_obj_as_string(long v)
    {
        var o = ToRuby(v);
        if (o.O is RString)
            return v;
        Value s;
        using (new Outside())
            s = Send(o, "to_s");
        return ToC(s.O is RString ? s : AnyS(o));
    }

    public static long rb_inspect(long v)
    {
        var o = ToRuby(v);
        Value s;
        using (new Outside())
            s = Send(o, "inspect");
        return s.O is RString ? ToC(s) : rb_obj_as_string(ToC(s));
    }

    // ---- structs of C (T_DATA)

    /// <summary>rb_data_type_t</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DataType
    {
        public byte* Name;
        public nint Mark,
            Free,
            Size,
            Compact,
            Reserved;
        public DataType* Parent;
        public nint Data;
        public long Flags;
        public const long DeclaredMarks = 1 << 14; // RUBY_TYPED_DECL_MARKING
    }

    static long Wrap(long c, long data, DataType* type)
    {
        var k = c == 0 ? CObject : Module(c);
        var slot = Handles.Of(new DataObject(k) { Mark = type->Mark, Free = type->Free, HasPlaces = (type->Flags & DataType.DeclaredMarks) != 0 });
        Layout.SetData(slot, (nint)type, (nint)data);
        return (long)slot;
    }

    public static long rb_data_typed_object_wrap(long c, long data, long type) => Wrap(c, data, (DataType*)type);

    public static long rb_data_typed_object_zalloc(long c, long size, long type)
    {
        long v = Wrap(c, 0, (DataType*)type);
        Layout.SetData((byte*)v, (nint)type, NativeMemoryUse.AllocateZeroed(Size(size)));
        return v;
    }

    static bool IsA(DataType* type, long wanted)
    {
        for (; type != null; type = type->Parent)
            if (type == (DataType*)wanted)
                return true;
        return false;
    }

    static DataType* TypeOf(long v) => (DataType*)Layout.TypeOf((byte*)v);

    public static int rb_typeddata_inherited_p(long type, long wanted) => IsA((DataType*)type, wanted) ? 1 : 0;

    public static int rb_typeddata_is_kind_of(long v, long type) => IsObject(v) && Peek(v) is DataObject && IsA(TypeOf(v), type) ? 1 : 0;

    public static long rb_check_typeddata(long v, long type)
    {
        var name = Text((long)((DataType*)type)->Name);
        if (!IsObject(v) || Peek(v) is not DataObject)
            throw WrongType(v, name);
        return IsA(TypeOf(v), type) ? Layout.DataOf((byte*)v)
            : throw Err(CTypeError, $"wrong argument type {Text((long)TypeOf(v)->Name)} (expected {name})");
    }
}
