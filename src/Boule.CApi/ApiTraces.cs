using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// What c/trace.c asks about the event that a TracePoint tells of
public static unsafe partial class Api
{
    /// <summary>The flag that CRuby has for it, such as RUBY_EVENT_LINE.</summary>
    public static int boule_trace_event() =>
        TraceNow.Event switch
        {
            TraceEvents.line => 1,
            TraceEvents.@class => 2,
            TraceEvents.end => 4,
            TraceEvents.call => 8,
            TraceEvents.@return => 0x10,
            TraceEvents.c_call => 0x20,
            TraceEvents.c_return => 0x40,
            TraceEvents.raise => 0x80,
            TraceEvents.b_call => 0x100,
            TraceEvents.b_return => 0x200,
            TraceEvents.thread_begin => 0x400,
            TraceEvents.thread_end => 0x800,
            TraceEvents.fiber_switch => 0x1000,
            TraceEvents.script_compiled => 0x2000,
            TraceEvents.rescue => 0x4000,
            _ => 0,
        };

    /// <summary>
    /// What the methods of TracePoint return. They are not called from here, because that would let C code of other threads run: in CRuby a
    /// profiler can handle an event without that.
    /// </summary>
    public static long boule_trace_value(int what) =>
        ToC(
            what switch
            {
                0 => RSymbol.Get(TraceNow.Event.ToString()),
                1 => (long)LineOf(TraceNow),
                2 => PathOfTrace(TraceNow),
                3 => NameOfTrace(TraceNow),
                4 => CalleeOfTrace(TraceNow),
                5 => ClassOfTrace(TraceNow),
                6 => SelfOfTrace(TraceNow, false), // an error would replace that of the program, which raises one just now
                7 => ResultOfTrace(),
                _ => ErrorOfTrace(),
            }
        );

    /// <summary>What an event hook gets: self, or nil if it is not known, then the ID and the class of the method or 0.</summary>
    public static void boule_trace_arguments(long to)
    {
        var now = TraceNow;
        var p = (long*)to;
        p[0] = ToC(SelfOfTrace(now, false));
        p[1] = NameOfTrace(now) is { O: RSymbol name } ? Id.Of(name) : 0;
        p[2] = ClassOfTrace(now) is { IsNil: false } c ? ToC(c) : 0;
    }
}
