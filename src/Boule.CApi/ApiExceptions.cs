using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Raising and catching
public static unsafe partial class Api
{
    // ---- exceptions. One of Ruby is one of .NET, and passes the functions of C, which are IL as well

    static readonly Site initialize = new("initialize", true, false, false);

    public static long rb_class_new_instance(int n, long a, long c) => rb_class_new_instance_kw(n, a, c, 0);

    /// <summary>allocate and initialize, without a `new` that the class may have of its own. initialize gets the block of the method in C.</summary>
    public static long rb_class_new_instance_kw(int n, long a, long c, int keywords)
    {
        var (k, all) = (Module(c), ToRuby(n, (long*)a));
        if (keywords != 0)
            AsKeywords(all);
        Value o;
        var block = CallFrame.Current.Block;
        using (new Outside())
        {
            o = Alloc(k);
            Un(Look(initialize, o).CallN(o, block, all));
        }
        Refresh(n, (long*)a);
        return ToC(o);
    }

    public static long rb_exc_new_str(long c, long message)
    {
        String(message);
        return rb_class_new_instance(1, (long)&message, c);
    }

    /// <summary>With an error number as C knows it: IL was compiled for Linux, and machine code for this system.</summary>
    public static long rb_syserr_new_str(int number, long message)
    {
        var text = ToRuby(message);
        bool native = NativeExtension.IsCode;
        using (new Outside())
            text = native ? Send(CObject.K["SystemCallError"], "new", text, number) : LinuxError(number, text);
        return ToC(text);
    }

    public static void rb_exc_raise(long e) =>
        throw (ToRuby(e).O is RObject o && o.Class.Is(CException) ? new RubyError(o) : Err(CTypeError, "exception class/object expected"));

    static Extension Running => (Extension)Handles.Code;

    /// <summary>Whether two functions of C have the same arguments and results, for boule_call_any.</summary>
    public static int boule_same_type(long function, long other) => Running.SameType(function, other) ? 1 : 0;

    public static long rb_ensure(long body, long data, long after, long more)
    {
        var (frame, outer) = (CallFrame.Current, SaveError());
        var had = frame.Error;
        long result = 0;
        Exception error = null; // thrown again outside of the catch: .NET keeps the stack of all that an error has left until its catch ends
        try
        {
            result = Running.Call((nint)body, data);
        }
        catch (Exception e)
        {
            error = e;
        }
        if (error == null)
        {
            Running.Call((nint)after, more);
            return result;
        }
        SetError(error);
        frame.Error = SaveError();
        try
        {
            Running.Call((nint)after, more);
        }
        finally
        {
            RestoreError(outer);
            frame.Error = had;
        }
        RT.Rethrow(error);
        return 0;
    }

    /// <summary>For rb_rescue2.</summary>
    public static long boule_rescue(long body, long data, long handler, long more, int n, long classes)
    {
        var (all, frame, outer) = (new RClass[n], CallFrame.Current, SaveError());
        var had = frame.Error;
        for (int i = 0; i < n; i++)
            all[i] = Module(((long*)classes)[i]);
        Exception thrown;
        try
        {
            return Running.Call((nint)body, data);
        }
        catch (Exception e) when (e is not Unwind)
        {
            thrown = e;
        }
        var error = ExcVal(thrown);
        if (!System.Array.Exists(all, ClassOf(error).Is))
        {
            RestoreError(outer);
            Rethrow(thrown); // outside of the catch, see rb_ensure
        }
        frame.Error = error;
        try
        {
            return handler == 0 ? Qnil : Running.Call((nint)handler, more, ToC(error));
        }
        finally
        {
            RestoreError(outer);
            frame.Error = had;
        }
    }

    // rb_protect returns a number for what it has caught, and rb_jump_tag throws that again. An error is also in $!, where C can replace it

    const int Raised = 6, // as in CRuby
        Thrown = 7;

    [ThreadStatic]
    static Exception raised,
        thrown;

    [ThreadStatic]
    static RObject raisedError;

    public static long rb_protect(long body, long data, long state)
    {
        int caught = 0;
        long result = Qnil;
        try
        {
            result = Running.Call((nint)body, data);
        }
        catch (Unwind e)
        {
            (caught, thrown) = (Thrown, e);
        }
        catch (Exception e)
        {
            (caught, raised, raisedError) = (Raised, e, (RObject)ExcVal(e).O);
            CallFrame.Current.Error = new(raisedError);
        }
        if (state != 0)
            *(int*)state = caught;
        return result;
    }

    public static void rb_jump_tag(int state)
    {
        var (e, x, t) = (raised, raisedError, thrown);
        (raised, raisedError, thrown) = (null, null, null);
        if (state == Thrown && t != null)
            Rethrow(t);
        if (e != null && x == CurError)
            Rethrow(e);
        throw CurError is { } other ? new RubyError(other) : Err(CRuntimeError, "rb_jump_tag without an exception");
    }

    public static long rb_errinfo() => ToC(CallFrame.Current.Error);

    public static void rb_set_errinfo(long v)
    {
        var e = ToRuby(v);
        if (!e.IsNil && !ClassOf(e).Is(CException))
            throw Err(CTypeError, "assigning non-exception to $!");
        var frame = CallFrame.Current;
        frame.Error = e;
        RestoreError(e.IsNil ? frame.ErrorBefore : e);
    }

    /// <summary>For rb_fatal: an error that nothing rescues, except by accident.</summary>
    public static void boule_fatal(long message) => throw new RubyError(MkExc(CFatal, String(message)));

    /// <summary>For rb_bug.</summary>
    public static void boule_bug(long message) => Environment.FailFast("[BUG] " + String(message));

    public static int ruby_stack_check() => System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack() ? 0 : 1;

    /// <summary>For rb_warn, and rb_warning, which only speaks with -w.</summary>
    public static void boule_warn(long message, int always)
    {
        var text = String(message).ToString();
        using var _ = new Outside();
        if (always != 0 || Truthy(Verbose))
            Warn(text);
    }

    /// <summary>For rb_category_warn and rb_category_warning. The program can turn each kind of these warnings on and off.</summary>
    public static void boule_category_warn(long message, int category, int always)
    {
        var kind = category is > 0 and < 5 ? RSymbol.Get(categories[category]) : throw Err(CArgumentError, $"unknown category: {category}");
        var text = String(message).ToString();
        using var _ = new Outside();
        if ((always != 0 ? !Verbose.IsNil : Truthy(Verbose)) && Truthy(Send(CObject.K["Warning"], "[]", kind)))
            Warn(text, kind);
    }

    static readonly string[] categories = [null, "deprecated", "experimental", "performance", "strict_unused_block"];

    /// <summary>The function runs when the program ends, after the blocks of at_exit.</summary>
    public static void ruby_vm_at_exit(long function)
    {
        var code = Running;
        AtVeryEnd(() => code.Run((nint)function));
    }
}
