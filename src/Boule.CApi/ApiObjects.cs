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
        if (Text(path) is var all && all == "fatal")
            v = CFatal; // it has no constant
        else
            foreach (var name in all.Split("::"))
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
        RClass made;
        using (new Outside())
        {
            made = NewClass(null, super, super == null);
            SetConstant(scope, name, made);
            if (super != null)
                Inherited(made);
        }
        Handles.KeepForever(made); // C has it in a variable, as in CRuby
        return ToC(made);
    }

    static string Full(RClass scope, string name) => scope == CObject ? name : $"{scope.Name}::{name}";

    static bool TryOwn(RClass scope, string name, out Value v)
    {
        using var _ = new Outside(); // an autoload
        v = Nil;
        if (OnlyInC(name))
            return scope.K.TryGetValue(name, out v);
        if (!ConstDefined(scope, RSymbol.Get(name), scope == CObject))
            return false;
        v = ConstGet(scope, RSymbol.Get(name), scope == CObject);
        return true;
    }

    /// <summary>A name such as generic_readable, which C may give to a constant so that Ruby code cannot use it.</summary>
    static bool OnlyInC(string name) => name.Length > 0 && !char.IsUpper(name[0]);

    static void SetConstant(RClass scope, string name, Value v)
    {
        ConstWriteAt(scope, name, v, null);
        if (OnlyInC(name))
            HideConstants(scope, [RSymbol.Get(name)], true);
    }

    public static long rb_define_class(long name, long super) => Define(CObject, Text(name), SuperOf(CObject, Text(name), super));

    public static long rb_define_class_under(long scope, long name, long super) => Define(Module(scope), Text(name), SuperOf(Module(scope), Text(name), super));

    static RClass SuperOf(RClass scope, string name, long super) =>
        super == 0 ? throw Err(CArgumentError, $"no super class for '{Full(scope, name)}'")
        : ToRuby(super).O is RClass { IsMod: false } c ? c
        : throw Err(CTypeError, $"wrong argument type {ClassOf(ToRuby(super)).Real().Label} (expected Class)");

    public static long rb_define_module(long name) => Define(CObject, Text(name), null);

    public static long rb_define_module_under(long scope, long name) => Define(Module(scope), Text(name), null);

    public static long rb_singleton_class(long v)
    {
        var c = ToC(Sing(ToRuby(v)));
        Refresh(v);
        return c;
    }

    public static long rb_obj_alloc(long c) => Invoke(ToC(Module(c)), "allocate");

    public static long rb_obj_class(long v) => ToC(ClassOf(ToRuby(v)).Real());

    public static long rb_class_of(long v) => ToC(ClassOf(ToRuby(v)));

    public static long rb_obj_is_kind_of(long v, long c) => Bool(ClassOf(ToRuby(v)).Is(Module(c)));

    public static long rb_obj_is_instance_of(long v, long c) => Bool(ClassOf(ToRuby(v)).Real() == Module(c));

    public static void boule_define(long module, long name, long function, int arity, int visibility)
    {
        var c = Module(module);
        var n = Text(name);
        var method = new CMethod(Handles.Code, (nint)function, arity, n) { V = (visibility & 3) switch { 0 => Vis.Public, 1 => Vis.Private, _ => Vis.Protected }, Arity = arity, Cast = (visibility & 4) != 0, Unimplemented = (visibility & 8) != 0 }.Marked();
        using var _ = new Outside(); // method_added
        Def(c, n, method);
        Tell(c, n, "added");
    }

    public static void rb_define_alias(long c, long name, long old)
    {
        var (k, n, o) = (Module(c), Text(name), Text(old));
        using var _ = new Outside(); // method_added
        Alias(k, n, o);
    }

    static void Mix(long c, long module, string method)
    {
        rb_check_type(module, 3);
        Invoke(module, method, c);
    }

    public static void rb_include_module(long c, long module) => Mix(c, module, "append_features");

    public static void rb_prepend_module(long c, long module) => Mix(c, module, "prepend_features");

    /// <summary>A class without a name. inherited is not called.</summary>
    public static long rb_class_new(long super)
    {
        rb_check_type(super, 2);
        return ToC(NewClass(null, Module(super), false));
    }

    public static long rb_module_new() => ToC(NewClass(null, null, true));

    /// <summary>nil if it has none</summary>
    public static long rb_mod_name(long c) => ToC(Module(c).NameValue);

    public static long rb_class_inherited_p(long c, long other) =>
        ToRuby(other).O is RClass ? Invoke(c, "<=", other) : throw Err(CTypeError, "compared with non class/module");

    /// <summary>Stays where it is for ever, like all names. For a class without one, it is what to_s says, as in CRuby.</summary>
    static long NameOf(RClass c) => rb_id2name(Id.Of(RSymbol.Get(c.Real().Label)));

    /// <summary>What a name stands for: a constant 1, or a variable @@a 2, @a 3 or $a 4, or a= 5, or a local variable or method 6, or 0 for others such as + and a?.</summary>
    public static int boule_id_kind(long id)
    {
        var name = Id.At(id).Symbol.Name;
        if (name == "[]=")
            return 5;
        bool variable = name.StartsWith('@') || name.StartsWith('$');
        var rest = name.StartsWith("@@") ? name[2..] : variable ? name[1..] : name;
        bool sets = !variable && rest.EndsWith('=');
        if (sets)
            rest = rest[..^1];
        if (name.StartsWith('$') && rest != "")
            return 4;
        if (rest == "" || char.IsAsciiDigit(rest[0]) || rest.Any(c => c < 128 && c != '_' && !char.IsAsciiLetterOrDigit(c)))
            return 0;
        return variable ? name.StartsWith("@@") ? 2 : 3 : sets ? 5 : char.IsUpper(rest[0]) || char.GetUnicodeCategory(rest[0]) == System.Globalization.UnicodeCategory.TitlecaseLetter ? 1 : 6;
    }

    public static long rb_obj_classname(long v) => NameOf(ClassOf(ToRuby(v)));

    public static long rb_class2name(long c) => NameOf(Module(c));

    public static long rb_class_name(long c) => ToC(new RString(Module(c).Real().Label));

    public static long rb_class_path(long c) => ToC(new RString(Module(c).Label));

    public static long rb_path2class(long path) => ClassAt(Text(path));

    public static long rb_path_to_class(long path) => ClassAt(String(path).ToString());

    static long ClassAt(string text)
    {
        if (text is "" || text[0] == '#')
            throw Err(CArgumentError, $"can't retrieve anonymous class {text}");
        var at = CObject;
        for (int start = 0, end; start < text.Length; start = end)
        {
            end = text.IndexOf(':', start);
            if (end < 0)
                end = text.Length;
            var name = text[start..end];
            if (end < text.Length)
                if (text.AsSpan(end).StartsWith("::"))
                    end += 2;
                else
                    name = "";
            Value found = Nil;
            using (new Outside())
                if (!IsConstantName(name) || !ConstDefined(at, RSymbol.Get(name), at == CObject))
                    throw Err(CArgumentError, $"undefined class/module {text[..end]}");
                else
                    found = ConstGet(at, RSymbol.Get(name), at == CObject);
            at = found.O as RClass ?? throw Err(CTypeError, $"{text} does not refer to class/module");
        }
        return ToC(at);
    }

    static bool IsConstantName(string name) => name is not "" && char.IsUpper(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    public static void rb_undef_method(long c, long name)
    {
        var k = Module(c);
        using var _ = new Outside(); // it can warn
        Def(k, Text(name), new Undef());
    }

    /// <summary>Calls method_undefined, unlike rb_undef_method.</summary>
    public static void rb_undef(long c, long id)
    {
        if (c == Qnil)
            throw Err(CTypeError, "no class to undef method");
        var (k, name) = (Module(c), Id.At(id).Symbol.Name);
        using var _ = new Outside();
        Undefine(k, name);
    }

    /// <summary>
    /// Whether there is such a method. With 1 in `kind`, one that is not private; with 3, one that is public. If it is rb_f_notimplement, 2 in `kind`
    /// makes the result 2.
    /// </summary>
    public static int rb_method_boundp(long c, long id, int kind) =>
        Module(c).Find(Id.At(id).Symbol.Name) is not { } m || (kind & 1) != 0 && (m.V == Vis.Private || (kind & 2) != 0 && m.V == Vis.Protected) ? 0
        : m is CMethod { Unimplemented: true } ? (kind & 2) != 0 ? 2 : 0
        : 1;

    public static void rb_define_alloc_func(long c, long function)
    {
        AllocatesInC ??= f => f.Target is CAllocator;
        Module(c).Allocator = new CAllocator((Extension)Handles.Code, (nint)function).Allocate;
    }

    sealed class CAllocator(Extension code, nint function)
    {
        internal readonly nint Function = function;

        internal RBasic Allocate(RClass c) => code.Call(Function, 0, [], c).O;
    }

    /// <summary>The function that C gave this class or one above it, 0 for a class without an allocator, and 1 for what Boule allocates itself.</summary>
    public static long boule_get_allocator(long c)
    {
        for (var k = Module(c); k != null; k = k.Super)
            if (k.Allocator is { } allocator)
                return allocator.Target is CAllocator a ? a.Function : allocator == noAllocator ? 0 : 1;
            else if (k.Fields != null)
                break;
            else if (HasNoAllocator(k))
                return 0;
        return 1;
    }

    /// <summary>For extensions that were compiled before c/methods.c had it.</summary>
    public static long rb_get_alloc_func(long c) => boule_get_allocator(c) is var f && f == 1 ? 0 : f;

    /// <summary>What Boule does for a class without an allocator of C above it.</summary>
    public static long boule_allocate(long c) => ToC(Alloc(Module(c), true));

    static readonly Func<RClass, RBasic> noAllocator = k => throw Err(CTypeError, $"allocator undefined for {k.Label}");

    public static void rb_undef_alloc_func(long c) => Module(c).Allocator = noAllocator;

    // ---- what CRuby's own code knows of classes

    /// <summary>Whether the method is the one that Ruby comes with.</summary>
    public static int rb_method_basic_definition_p(long c, long name) =>
        c == 0 || Module(c).Find(Id.At(name).Symbol.Name) is { } m and not CMethod && IsBuiltIn(m) ? 1 : 0;

    public static void boule_class_initialize_copy(long to, long from) => InitializeCopy(Module(to), Module(from));

    public static long rb_refinement_new() => ToC(new Refinement(null, null));

    /// <summary>Gives a class a name, as if it were in a constant.</summary>
    public static void rb_set_class_path_string(long c, long under, long name) =>
        NameClass(Module(c), Module(under), ((RString)ToRuby(name).O).ToString());

    public static void rb_gc_copy_finalizer(long to, long from)
    {
        if (ToRuby(from).O is { } o && ToRuby(to).O is { } copy)
            CopyFinalizers(o, copy);
    }

    /// <summary>Marshal writes objects of a class as those of another one, which C makes from them, and gets them back the same way.</summary>
    public static void rb_marshal_define_compat(long c, long other, long dump, long load)
    {
        var (own, old, code) = (Module(c), Module(other), (Extension)Handles.Code);
        nint f = (nint)boule_get_allocator(c);
        if (f == 0)
            throw Err(CTypeError, "no allocator");
        // Without an allocator of C, only for the class itself: in CRuby, all of these have the same
        MarshalAs(
            k => f == 1 ? k.Is(own) : boule_get_allocator(ToC(k)) == f,
            new(old, v => code.Call((nint)dump, 0, [], v), load == 0 ? null : (v, data) => code.Call((nint)load, 1, [data], v))
        );
    }

    // ---- constants

    public static void rb_define_const(long c, long name, long v)
    {
        var (scope, value) = (Module(c), ToRuby(v));
        using var _ = new Outside();
        SetConstant(scope, Text(name), value);
    }

    public static void rb_const_set(long c, long id, long v)
    {
        var (scope, name, value) = (Module(c), Id.At(id).Symbol.Name, ToRuby(v));
        using var _ = new Outside();
        SetConstant(scope, name, value);
    }

    static int Has(long c, long id, bool inherit)
    {
        var (scope, name) = (Module(c), Id.At(id).Symbol);
        using var _ = new Outside();
        if (OnlyInC(name.Name))
            return scope.K.ContainsKey(name.Name) || inherit && TryConst(scope, name.Name, out Value unused) ? 1 : 0;
        return ConstDefined(scope, name, inherit) ? 1 : 0;
    }

    static long Constant(long c, long id, bool inherit)
    {
        var (scope, name) = (Module(c), Id.At(id).Symbol);
        Value v;
        using (new Outside())
            if (!OnlyInC(name.Name))
                v = ConstGet(scope, name, inherit);
            else if (!(inherit ? TryConst(scope, name.Name, out v) : scope.K.TryGetValue(name.Name, out v)))
                throw Err(CNameError, $"uninitialized constant {Full(scope, name.Name)}");
        return ToC(v);
    }

    public static int rb_const_defined(long c, long id) => Has(c, id, true);

    public static int rb_const_defined_at(long c, long id) => Has(c, id, false);

    public static long rb_const_get(long c, long id) => Constant(c, id, true);

    public static long rb_const_get_at(long c, long id) => Constant(c, id, false);

    // ---- class variables

    public static long rb_cvar_get(long c, long id) => ToC(CvRead(Module(c), Id.At(id).Symbol.Name));

    public static long rb_cvar_defined(long c, long id) => Id.At(id).Symbol.Name is var name
        && name.StartsWith("@@") ? Bool(HoldersOf(Module(c)).Any(k => k.K.ContainsKey(name))) : rb_ivar_defined(c, id); // they are in one table

    public static void rb_cvar_set(long c, long id, long v)
    {
        var (k, name, value) = (Module(c), Id.At(id).Symbol.Name, ToRuby(v));
        using var _ = new Outside(); // an error has what inspect says
        CvWrite(k, name, value);
    }

    // ---- instance variables. Those without @ are for C only, as in CRuby

    public static long rb_ivar_get(long o, long id) => ToC(IvGet(Id.At(id).Variable, ToRuby(o)));

    public static long rb_ivar_set(long o, long id, long v)
    {
        var (self, value, variable) = (ToRuby(o), ToRuby(v), Id.At(id).Variable);
        if (self.O is RBasic { Frozen: false })
            IvSet(variable, self, value);
        else
            using (new Outside()) // raises an error with what inspect says
                IvSet(variable, self, value);
        return v;
    }

    /// <summary>Qtrue or Qfalse</summary>
    public static long rb_ivar_defined(long o, long id) => ToC(IvDef(ToRuby(o), Id.At(id).Symbol.Name));

    public static long rb_iv_get(long o, long name) => rb_ivar_get(o, Id.Of(RSymbol.Get(Text(name))));

    public static long rb_iv_set(long o, long name, long v) => rb_ivar_set(o, Id.Of(RSymbol.Get(Text(name))), v);

    /// <summary>The names as Symbols, without those that are for C only.</summary>
    public static long rb_obj_instance_variables(long o) => ToC(InstanceVariables(ToRuby(o)));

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

    public static void rb_obj_freeze_inline(long v) => rb_obj_freeze(v);

    public static long rb_obj_frozen_p(long v) => Bool(!IsObject(v) || Peek(v).Frozen);

    /// <summary>For CRuby's ObjectSpace, which would show it otherwise.</summary>
    public static long rb_obj_hide(long v) => v;

    public static void rb_error_frozen_object(long v)
    {
        var o = ToRuby(v);
        RubyError error;
        using (new Outside())
            error = FrozenErr(o);
        throw error;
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

    static readonly string[] implicitConversions = ["to_int", "to_ary", "to_str", "to_sym", "to_hash", "to_proc", "to_io"];

    public static long rb_convert_type(long v, int type, long name, long method) => ConvertType(v, type, name, method, true);

    /// <summary>nil if there is no such method or it returns nil</summary>
    public static long rb_check_convert_type(long v, int type, long name, long method) => ConvertType(v, type, name, method, false);

    static long ConvertType(long v, int type, long name, long method, bool must)
    {
        const int data = 12; // is always converted
        if (Layout.TypeOf((ulong)v) == type && (must || type != data))
            return v;
        var (from, to, how) = (Named(ToRuby(v)), Text(name), Text(method));
        long made = rb_check_funcall(v, Id.Of(RSymbol.Get(how)), 0, 0);
        if (!must && made is Qundef or Qnil)
            return Qnil;
        if (made == Qundef)
            throw Err(CTypeError, $"{(implicitConversions.Contains(how) ? "no implicit conversion of" : "can't convert")} {from} into {to}");
        return Layout.TypeOf((ulong)made) == type ? made
            : throw Err(CTypeError, $"can't convert {from} to {to} ({from}#{how} gives {ClassOf(ToRuby(made)).Real().Label})");
    }

    static long Check<T>(long v, string method, string type)
        where T : RBasic
    {
        var o = ToRuby(v);
        if (o.O is T)
            return v;
        Value? made;
        using (new Outside())
            made = TryConvert<T>(o, method, type);
        return made is { } m ? ToC(m) : Qnil;
    }

    public static long rb_check_string_type(long v) => Check<RString>(v, "to_str", "String");

    public static long rb_check_array_type(long v) => Check<RArray>(v, "to_ary", "Array");

    public static long rb_check_hash_type(long v) => Check<RHash>(v, "to_hash", "Hash");

    public static long rb_io_write(long io, long v) => Invoke(io, "write", v);

    // as the methods of IO do it, for an object that has at least write

    public static long rb_io_puts(int n, long a, long io)
    {
        var (to, all) = (ToRuby(io), ToRuby(n, (long*)a));
        using var _ = new Outside();
        PutsTo(to, all);
        return Qnil;
    }

    public static long rb_io_print(int n, long a, long io)
    {
        var (to, all) = (ToRuby(io), n == 0 ? [CallFrame.Current.Cell.Line] : ToRuby(n, (long*)a));
        using var _ = new Outside();
        PrintTo(to, all);
        return Qnil;
    }

    public static long rb_io_flush(long io) => Invoke(io, "flush");

    // ---- the functions of Kernel, which convert more than rb_convert_type does

    static long Kernel(string function, long v) => Invoke(ToC(CObject.K["Kernel"].O), function, v);

    public static long rb_Rational(long a, long b) => Invoke(ToC(CObject.K["Kernel"].O), "Rational", a, b);

    public static long rb_rational_new(long a, long b) => rb_Rational(a, b);

    public static long rb_rational_num(long v) => Invoke(v, "numerator");

    public static long rb_rational_den(long v) => Invoke(v, "denominator");

    /// <summary>With the format first.</summary>
    static long Format(long[] all)
    {
        fixed (long* a = all)
            return ToC(Call(ToC(CObject.K["Kernel"].O), Id.Of(RSymbol.Get("format")), null, all.Length, a));
    }

    public static long rb_str_format(int n, long a, long format) => Format([format, .. new ReadOnlySpan<long>((long*)a, n)]);

    /// <summary>The first argument is the format.</summary>
    public static long rb_f_sprintf(int n, long a) => Format(new ReadOnlySpan<long>((long*)a, n).ToArray());

    public static long rb_marshal_dump(long v, long io) => Invoke(ToC(CObject.K["Marshal"].O), "dump", io == Qnil ? [v] : [v, io]);

    public static long rb_marshal_load(long from) => Invoke(ToC(CObject.K["Marshal"].O), "load", from);

    /// <summary>What the method hash returns, as a number that is no Bignum in C.</summary>
    public static long rb_hash(long v)
    {
        var hash = Call(v, Id.Of(RSymbol.Get("hash")), null, 0, null);
        if (hash.O is not (null or RBig))
            using (new Outside())
                hash = ToInteger(hash);
        long low = hash.O == null ? hash.N : (long)(ulong)(Number(hash) & ulong.MaxValue);
        return ToC(low << 1 >> 1);
    }

    static readonly ulong hashSeed = (ulong)Random.Shared.NextInt64();

    /// <summary>A number for some bytes, another one in each process.</summary>
    public static long rb_memhash(long p, c_long n)
    {
        ulong Mix(ulong h) => (h ^ h >> 32) * 0x9E3779B97F4A7C15;
        var b = Bytes(p, n);
        ulong hash = hashSeed ^ (ulong)n;
        for (; b.Length >= 8; b = b[8..])
            hash = Mix(hash ^ MemoryMarshal.Read<ulong>(b));
        foreach (byte x in b)
            hash = Mix(hash ^ x);
        return (long)(hash ^ hash >> 29);
    }

    public static long rb_Integer(long v) => Kernel("Integer", v);

    public static long rb_Float(long v) => Kernel("Float", v);

    public static long rb_String(long v) => Kernel("String", v);

    public static long rb_Array(long v) => Kernel("Array", v);

    public static long rb_Hash(long v)
    {
        long hash = rb_check_hash_type(v); // Kernel#Hash would return a .NET dictionary as it is, which C cannot use as a Hash
        return ToRuby(hash).IsNil ? Kernel("Hash", v) : hash;
    }

    // ---- what CRuby has functions for, and Boule only methods

    // These do not call what a class has instead of the method of that name

    public static long rb_ary_concat(long a, long b)
    {
        var given = ToRuby(b);
        RArray more;
        using (new Outside())
            more = ToAry(given);
        Writable(Array(a)).Push(more.ToArray());
        return a;
    }

    public static long rb_mod_ancestors(long module) => ToC(new RArray([.. Module(module).Ancestors()]));

    public static long rb_obj_dup(long v)
    {
        var o = ToRuby(v);
        using (new Outside())
            o = DupV(o);
        return ToC(o);
    }

    public static long rb_obj_clone(long v)
    {
        var o = ToRuby(v);
        using (new Outside())
            o = Clone(o, Nil);
        return ToC(o);
    }

    public static long rb_any_to_s(long v) => ToC(new RString(AnyS(ToRuby(v))));

    public static long rb_obj_method(long v, long name)
    {
        var (o, called) = (ToRuby(v), ToRuby(name));
        using (new Outside())
            o = MethodOf(o, called, false, null);
        return ToC(o);
    }

    public static int rb_obj_method_arity(long v, long id) => (int)rb_num2int(Invoke(rb_obj_method(v, rb_id2sym(id)), "arity"));

    public static long rb_sym_to_s(long v) => Invoke(v, "to_s");

    public static long rb_big_cmp(long a, long b) => Invoke(a, "<=>", b);

    /// <summary>Whether it is a power of 2, or the negative of one.</summary>
    public static int rb_absint_singlebit_p(long v)
    {
        var n = ToRuby(v);
        using (new Outside())
            n = ToInteger(n);
        return (n.O is RBig big ? System.Numerics.BigInteger.Abs(big.V).IsPowerOfTwo : System.Numerics.BitOperations.IsPow2(unchecked((ulong)(n.N < 0 ? -n.N : n.N)))) ? 1 : 0;
    }

    /// <summary>The Symbol if there is one of that name already.</summary>
    public static long boule_known_symbol(long s) => String(s) is { Valid: false } bad ? ToC(SymOf(bad)) : NameText.Name(String(s)) == "" ? ToC(SymOf(String(s))) // is always there
        : RSymbol.Known(NameText.Name(String(s))) is { } known ? ToC(known) : ToC(Nil);

    /// <summary>Whether a dfree runs, which must not use Ruby objects.</summary>
    public static int rb_during_gc() => Handles.Frees ? 1 : 0;

    public static void rb_gc_adjust_memory_usage(long n) => NativeMemoryUse.Adjust(n);

    // ---- Range

    /// <summary>1 if it is a Range.</summary>
    public static int rb_range_values(long range, long from, long to, long exclusive)
    {
        long Of(string method) => rb_check_funcall(range, Id.Of(RSymbol.Get(method)), 0, 0);

        var o = ToRuby(range);
        long a, b, x;
        if (o.O is RRange r)
            (a, b, x) = (ToC(r.A), ToC(r.B), r.Ex ? Qtrue : Qfalse);
        else if (ClassOf(o).Label == "Enumerator::ArithmeticSequence" || (a = Of("begin")) == Qundef || (b = Of("end")) == Qundef || (x = Of("exclude_end?")) == Qundef)
            return 0;
        (*(long*)from, *(long*)to, *(int*)exclusive) = (a, b, (x & ~Qnil) != 0 ? 1 : 0);
        return 1;
    }

    // ---- Struct

    /// <summary>For rb_struct_define and rb_struct_define_under.</summary>
    public static long boule_struct_define(long scope, long name, int n, long members)
    {
        var all = new Value[n];
        for (int i = 0; i < n; i++)
            all[i] = RSymbol.Get(Text(((long*)members)[i]));
        if (name != 0 && !(Text(name) is var called && StartsWithUpper(called) && PlainName(called)))
            throw Err(CNameError, $"identifier {Text(name)} needs to be constant");
        var into = scope != 0 ? Module(scope) : name != 0 ? CStruct : null;
        Value made;
        using (new Outside())
        {
            made = Send(CStruct, "new", all);
            if (into != null)
                SetConstant(into, Text(name), made);
        }
        if (into != null)
            Handles.KeepForever(made.O);
        return ToC(made);
    }

    /// <summary>The same without methods for the members, below another Struct.</summary>
    public static long boule_struct_define_bare(long scope, long name, long super, int n, long members)
    {
        var parent = Module(super);
        if (!parent.Is(CStruct) || parent.Fields != null)
            throw Err(CTypeError, $"{parent.Label} is not Struct or a class below it without members");
        var all = new Value[n];
        for (int i = 0; i < n; i++)
            all[i] = RSymbol.Get(Text(((long*)members)[i]));
        var into = scope != 0 ? Module(scope) : CObject;
        RClass made;
        using (new Outside())
        {
            made = (RClass)Send(parent, "new", all).O;
            foreach (var member in all)
                Send(made, "remove_method", member, RSymbol.Get(((RSymbol)member.O).Name + "="));
            if (name != 0)
                SetConstant(into, Text(name), made);
        }
        if (name != 0)
            Handles.KeepForever(made);
        return ToC(made);
    }

    public static int boule_struct_members(long c) => Module(c).Fields.Members.Length;

    /// <summary>In C, a Range is a Struct with three members.</summary>
    public static long rb_struct_aref(long s, long k)
    {
        if (ToRuby(s).O is RRange range && ToRuby(k) is { IsInt: true } i)
            return i.N switch
            {
                0 or -3 => ToC(range.A),
                1 or -2 => ToC(range.B),
                2 or -1 => Bool(range.Ex),
                < 0 => throw Err(CIndexError, $"offset {i.N} too small for struct(size:3)"),
                _ => throw Err(CIndexError, $"offset {i.N} too large for struct(size:3)"),
            };
        var o = StructOf(ToRuby(s));
        return (k & 1) != 0 && (ulong)(k >> 1) < (ulong)o.Count ? ToC(o.Slot((int)(k >> 1)).Get()) : Invoke(s, "[]", k);
    }

    public static long rb_struct_aset(long s, long k, long v) => Invoke(s, "[]=", k, v);

    public static long rb_struct_alloc(long c, long values) => rb_class_new_instance(Array(values).Count, boule_ary_ptr(values), c);

    public static long rb_struct_getmember(long s, long id) =>
        Array(rb_struct_members(s)).ToArray().Any(m => ToC(m) == rb_id2sym(id))
            ? Invoke(s, "[]", rb_id2sym(id))
            : throw Err(CNameError, $"'{((RSymbol)ToRuby(rb_id2sym(id)).O).Name}' is not a struct member");

    public static long rb_struct_members(long s) => Invoke(s, "members");

    public static long rb_struct_size(long s) => ToC(ToRuby(s).O is RRange ? 3 : StructOf(ToRuby(s)).Count);

    // ---- Enumerator

    /// <summary>The function of C that computes the size of an Enumerator.</summary>
    sealed class SizeOf(ExtensionCode code, nint function, Value o) : MN
    {
        public override Value RawN(Value s, Proc b, Value[] a) => ((Extension)code).Call(function, 2, [a.Length == 0 ? false : new RArray(a), Nil], o);
    }

    public static long rb_enumeratorize(long v, long method, int n, long a) => rb_enumeratorize_with_size(v, method, n, a, 0);

    public static long rb_enumeratorize_with_size(long v, long method, int n, long a, long size) =>
        boule_enumerator(v, method, n, a, size, CallFrame.Current.Named ? 1 : 0);

    public static long boule_enumerator(long v, long method, int n, long a, long size, int keywords)
    {
        var all = stackalloc long[n + 1];
        all[0] = method;
        new Span<long>((long*)a, n).CopyTo(new Span<long>(all + 1, n));
        var block = size == 0 ? null : new CodeProc { C = new SizeOf(Handles.Code, (nint)size, ToRuby(v)), Recv = Nil, Arity = -1 };
        return ToC(Call(v, Id.Of(RSymbol.Get("to_enum")), block, n + 1, all, n > 0 && keywords != 0));
    }

    /// <summary>Replaces the instance variables of `to` by those of `from`, if it has any.</summary>
    public static void rb_copy_generic_ivar(long to, long from)
    {
        var (a, b) = (Writable((RBasic)ToRuby(to).O), ToRuby(from));
        if (a is RObject target && b.O is RObject source)
        {
            if (source.Shape.Names.Length > 0)
                CopyVariables(source, target);
            return;
        }
        foreach (var name in Array(Invoke(from, "instance_variables")).ToArray())
            Invoke(to, "instance_variable_set", ToC(name), Invoke(from, "instance_variable_get", ToC(name)));
    }

    // ---- global variables

    static readonly string[] variables = ["$/", "$,", "$\\", "$;"];

    /// <summary>For rb_rs and others, which are variables in CRuby: the header has a macro. The last one is rb_default_rs.</summary>
    public static long boule_global(int i)
    {
        if (i < variables.Length)
            return ToC(GvGet(variables[i]));
        return ToC(Newline);
    }

    static string GlobalName(long name) => Text(name) is var s && s.StartsWith('$') ? s : "$" + s;

    public static long rb_gv_get(long name)
    {
        var n = GlobalName(name);
        Value v;
        using (new Outside())
            v = GvGet(n);
        return ToC(v);
    }

    public static long rb_gv_set(long name, long v)
    {
        var (n, o) = (GlobalName(name), ToRuby(v));
        using (new Outside())
            GvSet(n, o);
        return v;
    }

    /// <summary>A variable whose value C has or computes: Procs for reading and writing it.</summary>
    public static void boule_define_variable(long name, long get, long set)
    {
        var (n, read, write) = (GlobalName(name), (Proc)ToRuby(get).O, (Proc)ToRuby(set).O);
        DefineGlobal(n, () => read.CallN(read.Self, null, []), v => write.CallN(write.Self, null, [v]));
    }

    public static void boule_alias_variable(long name, long old) => GvAlias(GlobalName(name), GlobalName(old));

    public static long boule_time(long seconds, long nanoseconds)
    {
        var time = new TimeObj(CTime);
        time.SetLocal(new Instant(seconds, 0) + Instant.Of(nanoseconds, 1_000_000_000));
        return ToC(time);
    }

    static readonly List<(string Name, nint Address)> followers = [];

    /// <summary>A variable of C that always has the value of $stdin, $stdout or $stderr.</summary>
    public static void boule_follow(long name, long address)
    {
        *(long*)address = Qnil;
        rb_gc_register_address(address);
        followers.Add((Text(name), (nint)address));
        *(long*)address = ToC(GvGet(Text(name)));
        StreamChanged ??= Follow;
    }

    static void Follow(string name, Value v)
    {
        Handles.Enter(null);
        try
        {
            foreach (var (n, address) in followers)
                if (n == name)
                    *(long*)address = ToC(v);
        }
        finally
        {
            Handles.Exit();
        }
    }

    // ---- $~ and $_, and regexps

    /// <summary>For rb_reg_search: the place in bytes. Sets $~.</summary>
    public static long boule_search(long r, long s, c_long from, int reverse) => Invoke(s, reverse != 0 ? "byterindex" : "byteindex", r, ToC(from));

    public static long rb_backref_get() => ToC(CallFrame.Current.Cell.Match is { } m ? m : Nil);

    public static void rb_backref_set(long match) => CallFrame.Current.Cell.Match = match == Qnil ? null : To<RMatch>(match, "MatchData");

    public static long rb_lastline_get() => ToC(CallFrame.Current.Cell.Line);

    public static void rb_lastline_set(long v) => CallFrame.Current.Cell.Line = ToRuby(v);

    /// <summary>A MatchData never changes.</summary>
    public static void rb_match_busy(long match) { }

    public static long rb_reg_new_str(long source, int options) => ToC(NewRegexp(String(source).Settled, options));

    public static long rb_reg_nth_match(int n, long match) => match == Qnil ? Qnil : Invoke(match, "[]", ToC(n));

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
        public const long DeclaredMarks = 1 << 14, // RUBY_TYPED_DECL_MARKING
            FrozenShareable = 1 << 8, // RUBY_TYPED_FROZEN_SHAREABLE
            FrozenShareableAlone = 1 << 7; // RUBY_TYPED_FROZEN_SHAREABLE_NO_REC
    }

    /// <summary>The class for an object with a struct. From now on it needs an allocator of C, since objects without a struct would be useless.</summary>
    static RClass ForData(long c)
    {
        var k = c == 0 ? CObject : Module(c);
        if (k.Allocator == null && k != CObject && k.Fields == null && AllocatorOf(k) == null)
        {
            k.Allocator = noAllocator;
            using var _ = new Outside();
            Warn($"undefining the allocator of T_DATA class {k.Label}");
        }
        return k;
    }

    static long Wrap(long c, long data, DataType* type)
    {
        var k = ForData(c);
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

    // ---- the same without a type, as old extensions do it (Data_Wrap_Struct)

    public static long rb_data_object_wrap(long c, long data, long mark, long free)
    {
        var slot = Handles.Of(new DataObject(ForData(c)) { Untyped = true });
        Layout.SetData(slot, (nint)mark, (nint)free, (nint)data);
        return (long)slot;
    }

    public static long rb_data_object_zalloc(long c, long size, long mark, long free)
    {
        long v = rb_data_object_wrap(c, 0, mark, free);
        Layout.SetData((byte*)v, (nint)free, NativeMemoryUse.AllocateZeroed(Size(size)));
        return v;
    }

    static bool HasType(long v) => IsObject(v) && Peek(v) is DataObject { Untyped: false };

    static bool IsA(DataType* type, long wanted)
    {
        for (; type != null; type = type->Parent)
            if (type == (DataType*)wanted)
                return true;
        return false;
    }

    static DataType* TypeOf(long v) => (DataType*)Layout.TypeOf((byte*)v);

    public static int rb_typeddata_inherited_p(long type, long wanted) => IsA((DataType*)type, wanted) ? 1 : 0;

    public static int rb_typeddata_is_kind_of(long v, long type) => HasType(v) && IsA(TypeOf(v), type) ? 1 : 0;

    public static long rb_check_typeddata(long v, long type)
    {
        var name = Text((long)((DataType*)type)->Name);
        if (!HasType(v))
            throw WrongType(v, name);
        return IsA(TypeOf(v), type) ? Layout.DataOf((byte*)v)
            : throw Err(CTypeError, $"wrong argument type {Text((long)TypeOf(v)->Name)} (expected {name})");
    }
}
