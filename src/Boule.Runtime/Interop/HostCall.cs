using System.Diagnostics;

namespace Boule.Runtime;

/// <summary>
/// The way from .NET code into Ruby. Everything public goes through here, so that Ruby errors come out as RubyException and no
/// other type of the runtime becomes visible. Exceptions of .NET code that Ruby called pass through untouched.
/// </summary>
[StackTraceHidden]
static class HostCall
{
    [ThreadStatic]
    static int depth;

    /// <summary>For a thread that starts in Ruby, so that every call from .NET has Ruby further up the stack.</summary>
    public static void StartInRuby() => depth = 1;

    public static RubyValue Invoke(Value self, string method, object[] args, bool allowPrivate)
    {
        ArgumentNullException.ThrowIfNull(method);
        // Call("m", null) binds null to the params array itself
        args ??= [null];
        return new(
            Run(
                (self, method, args, allowPrivate),
                [StackTraceHidden]
                static (c) =>
                    RT.Resolve(c.self, c.method, c.allowPrivate, false)
                        .CallN(c.self, null, Array.ConvertAll(c.args, RT.ToRuby))
            )
        );
    }

    public static Value Run<T>(T state, Func<T, Value> body)
    {
        RT.EnterFromHost();
        // of this call: filters run before the calls further in have counted themselves out
        int level = ++depth;
        var outerError = RT.CurError;
        RubyException thrown;
        try
        {
            return RT.Un(body(state));
        }
        catch (RubyException)
        {
            throw;
        }
        catch (RubyError e)
        {
            thrown = new RubyException(e.Exc, null);
        }
        // With Ruby further up the stack, break and throw may be on their way to it.
        catch (Unwind) when (level == 1)
        {
            thrown = new RubyException(
                RT.MkExc(RT.CLocalJump, "break, return or throw with nothing to return to"),
                null
            );
        }
        catch (Exception e) when (Internal(e, level))
        {
            thrown = new RubyException((RObject)RT.ExcVal(e).O, e);
        }
        finally
        {
            RT.CurError = outerError;
            depth = level - 1;
            // before anything that the .NET code prints next
            RT.Out.TryFlush();
        }
        throw thrown;
    }

    /// <summary>A filter: true for failures of the runtime itself, which become a RubyException.</summary>
    static bool Internal(Exception e, int level)
    {
        if (e is Unwind)
            return false;
        if (RT.ErrorOf(e) == null)
            return true;
        if (level == 1)
            RT.EndThrow(e); // the program gets it
        return false;
    }
}
