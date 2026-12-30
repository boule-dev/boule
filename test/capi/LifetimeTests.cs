using System.Runtime.InteropServices;
using Boule;
using Boule.CApi;
using Boule.Runtime;
using Xunit;

/// <summary>
/// Random programs that use objects as C extensions do: in variables, in structs with a mark function, in arrays of Ruby, through calls back
/// into Ruby and from several threads. They keep a number with each VALUE, so an object that was lost or mixed up is noticed.
/// </summary>
public unsafe class LifetimeTests
{
    const int Fields = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct Field
    {
        public ulong Value;
        public long Number;
        public byte* Bytes; // from RSTRING_PTR
    }

    static long numbers,
        freed,
        tooEarly, // objects that a mark function found freed
        made;

    sealed class TestCode : ExtensionCode
    {
        public bool CollectsInMark, // as another thread can make .NET do at any time
            UsesObjectsInMark, // like rb_check_typeddata
            FailsToMark, // after it has used one
            FailsToFree;

        internal override void Call(nint function, nint data)
        {
            if (function == 2 && FailsToFree)
            {
                FailsToFree = false;
                throw new InvalidOperationException("dfree failed");
            }
            if (function == 1 && CollectsInMark)
                CollectAll();
            if (function == 1 && UsesObjectsInMark && ((Field*)data)->Value is not 0 and var v)
                Handles.Object(v);
            if (function == 1 && FailsToMark)
                throw new InvalidOperationException("dmark failed");
            MarkOrFree(function, data);
        }
    }

    static readonly TestCode code = new();

    static void MarkOrFree(nint function, nint data)
    {
        if (function == 2)
        {
            new Span<Field>((void*)data, Fields).Fill(new Field { Value = 0xdead00, Number = -1 }); // for whoever still reads it
            Interlocked.Increment(ref freed);
            return;
        }
        for (int i = 0; i < Fields; i++)
        {
            ulong v = ((Field*)data)[i].Value;
            Handles.Mark(v);
            // like Nokogiri's node sets, which read the nodes of the document that they keep alive
            if (v != 0 && Handles.PeekForMark(v) is null)
                Interlocked.Increment(ref tooEarly);
        }
    }

    sealed class Numbered(long n) : RBasic(RT.CObject)
    {
        public readonly long N = n;
    }

    /// <summary>Holds up the finalizers of others.</summary>
    sealed class Slow
    {
        ~Slow() => Thread.Sleep(1);
    }

    /// <summary>What the Ruby program of a run refers to.</summary>
    sealed class Shared
    {
        public readonly RBasic[] Objects = new RBasic[20];
        public readonly long[] Numbers = new long[20];
    }

    /// <summary>One thread of it.</summary>
    sealed class Program(int seed, Shared shared)
    {
        readonly Random R = new(seed);
        readonly RBasic[] Objects = shared.Objects;
        readonly long[] Numbers = shared.Numbers;

        static long NumberOf(RBasic o) =>
            o switch
            {
                RString s => BitConverter.ToInt64(s.B),
                Numbered n => n.N,
                DataObject d => ((long*)Layout.DataOf(d.Slot))[Fields * 3],
                _ => -2,
            };

        static void Check(Field f)
        {
            Assert.Equal(f.Number, NumberOf(Handles.Object(f.Value)));
            Assert.Equal((ulong)Handles.Of(Handles.Object(f.Value)), f.Value);
            if (f.Bytes != null)
                Assert.Equal(f.Number, *(long*)f.Bytes);
        }

        Field New()
        {
            long n = Interlocked.Increment(ref numbers);
            if (n % 100 == 0)
                _ = new Slow();
            switch (R.Next(3))
            {
                case 0:
                    var s = new RString([.. BitConverter.GetBytes(n), .. new byte[R.Next(100)]]);
                    var slot = Handles.Of(s);
                    return new Field { Value = (ulong)slot, Number = n, Bytes = R.Next(2) == 0 ? null : Handles.Bytes(slot, s) };
                case 1:
                    return new Field { Value = (ulong)Handles.Of(new Numbered(n)), Number = n };
                default:
                    var d = new DataObject(RT.CObject) { Mark = 1, Free = 2 };
                    var at = (long*)NativeMemory.AllocZeroed(Fields * 24 + 8);
                    at[Fields * 3] = n;
                    Layout.SetData(Handles.Of(d), 1, (nint)at);
                    Interlocked.Increment(ref made);
                    return new Field { Value = (ulong)d.Slot, Number = n };
            }
        }

        /// <summary>A C function.</summary>
        public void Call(int depth)
        {
            Handles.Enter(code);
            try
            {
                var locals = new List<Field>();
                for (int steps = R.Next(1, 30); steps > 0; steps--)
                {
                    Field Any() => locals[R.Next(locals.Count)];
                    Field* Struct()
                    {
                        for (int i = 0; i < 5 && locals.Count > 0; i++)
                            if (Handles.Object(Any().Value) is DataObject d)
                                return (Field*)Layout.DataOf(d.Slot);
                        return null;
                    }
                    int at = R.Next(Objects.Length);
                    switch (R.Next(10))
                    {
                        case 0:
                            locals.Add(New());
                            break;
                        case 1 or 2: // an argument, or the result of a call
                            lock (shared)
                                if (Objects[at] != null)
                                    locals.Add(new Field { Value = (ulong)Handles.Of(Objects[at]), Number = Numbers[at] });
                            break;
                        case 3 or 4 when Struct() is var from && from != null: // reads a struct, without any call of the API
                            if (from[at % Fields].Value != 0)
                                locals.Add(from[at % Fields]);
                            break;
                        case 5 when Struct() is var to && to != null:
                            to[at % Fields] = R.Next(4) == 0 ? default : Any();
                            break;
                        case 6 when Struct() is var a && a != null && Struct() is var b && b != null: // from one struct to another
                            (a[at % Fields], b[at / Fields % Fields]) = (default, a[at % Fields]);
                            break;
                        case 7 when locals.Count > 0:
                            Check(Any());
                            break;
                        case 8 when locals.Count > 0:
                            var f = Any();
                            lock (shared)
                                (Objects[at], Numbers[at]) = (Handles.Object(f.Value), f.Number);
                            break;
                        case 9 when depth < 4:
                            Handles.Leave();
                            try
                            {
                                Ruby(depth + 1);
                            }
                            finally
                            {
                                Handles.Return();
                            }
                            break;
                    }
                }
                foreach (var f in locals)
                    Check(f);
            }
            finally
            {
                Handles.Exit();
            }
        }

        public void Ruby(int depth)
        {
            for (int n = R.Next(4); n > 0; n--)
                Call(depth);
            lock (shared)
                Objects[R.Next(Objects.Length)] = null;
            if (R.Next(100) == 0)
                GC.Collect(R.Next(3));
        }
    }

    static LifetimeTests()
    {
        _ = RubyEngine.Shared;
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void ObjectsLiveAsLongAsCNeedsThem(int threads, bool stress)
    {
        FreeAll();
        Handles.Stress = stress;
        (made, freed, tooEarly) = (0, 0, 0);
        Run(threads);
        for (int i = 0; i < 20 && freed < made; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Handles.Stress = true;
            Handles.Enter(code);
            Handles.Exit();
        }
        Handles.Stress = false;
        Assert.True(made > 1000);
        Assert.Equal(0, tooEarly);
        Assert.Equal(made, freed);
        GC.Collect();
        Assert.InRange(Handles.Counts().Slots, 0, 100);
        Assert.Equal(0, Handles.Counts().Data);
    }

    static void InC(Action body)
    {
        Handles.Enter(code);
        try
        {
            body();
        }
        finally
        {
            Handles.Exit();
        }
    }

    [Fact]
    public void BytesOfAStringStayInPlaceUntilItGetsOthers() =>
        InC(() =>
        {
            var s = new RString("hello"u8.ToArray());
            var slot = Handles.Of(s);
            var at = Handles.Bytes(slot, s);
            Assert.Equal("hello\0"u8, new ReadOnlySpan<byte>(at, 6));
            GC.Collect();
            Assert.True(at == Handles.Bytes(slot, s));
            at[0] = (byte)'j';
            Assert.Equal((byte)'j', s.B[0]);

            s.Set("other bytes"u8.ToArray());
            s.Resize(5); // no room for a zero without changing the space
            Assert.Equal("other\0"u8, new ReadOnlySpan<byte>(Handles.Bytes(slot, s), 6));

            var shared = "one two"u8.ToArray();
            var part = new RString(shared, 3) { Shared = true };
            Assert.Equal("one\0"u8, new ReadOnlySpan<byte>(Handles.Bytes(Handles.Of(part), part), 4));
            Assert.Equal("one two"u8, shared); // whoever else has them sees no zero
        });

    [Fact]
    public void ReadingAStringLeavesItsBytesInPlace() =>
        InC(() =>
        {
            var s = new RString([.. Enumerable.Repeat((byte)'a', 100)]);
            var slot = Handles.Of(s);
            RT.Threads = false; // a match from before the first other thread keeps the buffer itself
            Handles.Bytes(slot, s);
            var match = new RMatch(null, s, [0, 100]);
            RT.Threads = true;
            var at = Handles.Bytes(slot, s);
            Assert.False(match.B == s.B);
            var before = s.Settled;
            Assert.Equal(100, s.Sp.Length);
            Assert.True(at == Handles.Bytes(slot, s));
            at[0] = (byte)'Z'; // C may do this without telling anybody
            Assert.Equal((byte)'Z', s.Settled.B[0]);
            Assert.Equal((byte)'a', before.B[0]);
            s.SetByte(1, (byte)'Y');
            Assert.True(at == Handles.Bytes(slot, s));
            s.Set(new byte[200]);
            Assert.False(at == Handles.Bytes(slot, s));
        });

    [Fact]
    public void VariablesOfCKeepObjects()
    {
        var variable = (ulong*)NativeMemory.AllocZeroed(8);
        Handles.AddVariable((nint)variable);
        InC(() => *variable = (ulong)Handles.Of(new Numbered(42)));
        Handles.Stress = true;
        for (int i = 0; i < 3; i++)
        {
            InC(() => { });
            GC.Collect();
        }
        InC(() => Assert.Equal(42, ((Numbered)Handles.Object(*variable)).N));
        Handles.RemoveVariable((nint)variable);
        InC(() => { });
        Handles.Stress = false;
        GC.Collect();
        Assert.Null(Handles.PeekForMark(*variable));
        NativeMemory.Free(variable);
    }

    [Fact]
    public void AnyNumberCanBeMarked() =>
        InC(() =>
        {
            var random = new Random(1);
            for (int i = 0; i < 1000; i++)
                Handles.MarkMaybe((ulong)random.NextInt64()); // rb_gc_mark_maybe, of memory that may not exist
        });

    [Fact]
    public void ManyStructsStartACollection()
    {
        for (int i = 0; i < 300; i++)
            InC(() =>
            {
                var d = new DataObject(RT.CObject) { Free = -1 }; // RUBY_DEFAULT_FREE
                Layout.SetData(Handles.Of(d), 1, NativeMemoryUse.AllocateZeroed(1 << 20));
            });
        Assert.InRange(NativeMemoryUse.Used, 0, 150 << 20);
    }

    /// <summary>Dead objects are found while the program goes on: it would stop for long if there are many others.</summary>
    [Fact]
    public void ManyObjectsDoNotStopTheProgram()
    {
        FreeAll();
        var kept = Enumerable.Range(0, 40_000).Select(i => new Numbered(i)).ToArray();
        InC(() =>
        {
            foreach (var o in kept)
                Handles.Of(o);
        });
        long blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index,
            most = 0;
        for (int i = 0; i < 3000; i++)
        {
            InC(() =>
            {
                for (int n = 0; n < 500; n++)
                    NewNumber(n);
            });
            if (i % 10 == 0)
                Thread.Sleep(1);
            most = Math.Max(most, Handles.InUse);
        }
        Assert.InRange(most, 65536, 250_000); // of 1.5 million
        Assert.Equal(blocking, GC.GetGCMemoryInfo(GCKind.FullBlocking).Index);
        GC.KeepAlive(kept);
    }

    /// <summary>The collections in the background leave gaps between the objects. When there is more of those than of objects, they are closed.</summary>
    [Fact]
    public void GapsBetweenObjectsAreClosed()
    {
        FreeAll();
        var kept = Enumerable.Range(0, 40_000).Select(i => new Numbered(i)).ToArray();
        var parts = Enumerable.Range(0, 100_000).Select(i => new byte[1000]).ToArray();
        InC(() =>
        {
            foreach (var o in kept)
                Handles.Of(o);
        });
        CollectAll();
        for (int i = 0; i < parts.Length; i++)
            if (i % 5 > 1)
                parts[i] = null;
        long blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
        for (int i = 0; i < 2000 && blocking == GC.GetGCMemoryInfo(GCKind.FullBlocking).Index; i++)
        {
            InC(() =>
            {
                for (int n = 0; n < 500; n++)
                    NewNumber(n);
            });
            Thread.Sleep(1);
        }
        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        Assert.NotEqual(blocking, info.Index);
        Assert.InRange(info.Index - GC.GetGCMemoryInfo(GCKind.Background).Index, 1, 8); // .NET alone does it later
        Assert.InRange(info.FragmentedBytes, 0, 32 << 20); // of 60 MB
        GC.KeepAlive(kept);
        GC.KeepAlive(parts);
    }

    // ---- single cases that random programs do not reach

    static void CollectAll()
    {
        for (int i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>All mark functions are asked, after a call that does nothing.</summary>
    static void Look()
    {
        Handles.Stress = true;
        try
        {
            InC(() => { });
        }
        finally
        {
            Handles.Stress = false;
        }
    }

    /// <summary>Everything dead is freed, also of earlier tests. What the test then frees is counted from 0.</summary>
    static long FreeAll()
    {
        for (int i = 0; i < 3; i++)
        {
            Look();
            CollectAll();
        }
        return Interlocked.Exchange(ref freed, 0);
    }

    static void InRuby(Action body)
    {
        Handles.Leave();
        try
        {
            body();
        }
        finally
        {
            Handles.Return();
        }
    }

    static void OnAnotherThread(Action body)
    {
        Exception error = null;
        var t = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        t.Start();
        t.Join();
        if (error != null)
            throw new Exception("the other thread failed", error);
    }

    static ulong NewNumber(long n) => (ulong)Handles.Of(new Numbered(n));

    static ulong NewStruct()
    {
        var slot = Handles.Of(new DataObject(RT.CObject) { Mark = 1, Free = 2 });
        Layout.SetData(slot, 1, (nint)NativeMemory.AllocZeroed(Fields * 24));
        return (ulong)slot;
    }

    /// <summary>The first field of a struct, which C reads and writes without the API.</summary>
    static ref ulong In(ulong value) => ref ((Field*)Layout.DataOf((byte*)value))->Value;

    static long? NumberAt(ulong value) => (Handles.PeekForMark(value) as Numbered)?.N;

    static bool IsStruct(ulong value) => Handles.PeekForMark(value) is DataObject; // in a method of its own, whose variables keep nothing alive

    /// <summary>A struct that the Ruby program refers to, and its VALUE.</summary>
    static (RBasic Keep, ulong Value) KeptStruct()
    {
        RBasic keep = null;
        ulong value = 0;
        InC(() =>
        {
            value = NewStruct();
            keep = Handles.PeekForMark(value);
        });
        return (keep, value);
    }

    [Fact]
    public void ASuspendedCallKeepsWhatItReadWhateverOtherCallsSaw()
    {
        RT.Threads = true;
        var (keep, d) = KeptStruct();
        using var stored = new ManualResetEventSlim();
        using var seen = new ManualResetEventSlim();
        using var removed = new ManualResetEventSlim();
        long? found = null;
        var reader = new Thread(() =>
        {
            stored.Wait();
            InC(() =>
            {
                ulong variable = In(d);
                InRuby(() =>
                {
                    InC(() => Handles.Of(Handles.Object(In(d)))); // this call began later, and ends first
                    seen.Set();
                    removed.Wait();
                });
                found = NumberAt(variable);
            });
        });
        reader.Start();
        OnAnotherThread(() =>
            InC(() =>
            {
                In(d) = NewNumber(7);
                InRuby(() =>
                {
                    stored.Set();
                    seen.Wait();
                });
                In(d) = 0;
            })
        );
        Look();
        CollectAll();
        removed.Set();
        reader.Join();
        Assert.Equal(7, found);
        GC.KeepAlive(keep);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatMovesWhileNetCollectsStaysAlive(bool toVariable)
    {
        var (first, from) = KeptStruct();
        var (second, to) = KeptStruct();
        var variable = (ulong*)NativeMemory.AllocZeroed(8);
        Handles.AddVariable((nint)variable);
        InC(() => In(from) = NewNumber(8));
        Look();
        InC(() =>
        {
            (toVariable ? ref *variable : ref In(to)) = In(from);
            In(from) = 0;
        });
        code.CollectsInMark = true;
        Look();
        code.CollectsInMark = false;
        Assert.Equal(8, NumberAt(toVariable ? *variable : In(to)));
        Handles.RemoveVariable((nint)variable);
        NativeMemory.Free(variable);
        GC.KeepAlive((first, second));
    }

    [Fact]
    public void ACallCanStoreWhatOnlyItKept()
    {
        RT.Threads = true;
        var (first, from) = KeptStruct();
        var (second, to) = KeptStruct();
        InC(() => In(from) = NewNumber(9));
        Look();
        InC(() =>
        {
            ulong variable = In(from);
            InRuby(() =>
            {
                OnAnotherThread(() =>
                {
                    InC(() => In(from) = 0);
                    Look();
                });
                CollectAll();
            });
            Assert.Equal(9, NumberAt(variable));
            In(to) = variable;
        });
        CollectAll();
        Look();
        CollectAll();
        Assert.Equal(9, NumberAt(In(to)));
        GC.KeepAlive((first, second));
    }

    [Fact]
    public void ACallKeepsWhatItReadAfterRubyCodeMadeIt()
    {
        var (keep, d) = KeptStruct();
        InC(() =>
        {
            InRuby(() => InC(() => In(d) = NewNumber(10)));
            ulong variable = In(d);
            InRuby(() =>
            {
                InC(() => In(d) = 0);
                Look();
                CollectAll();
            });
            Assert.Equal(10, NumberAt(variable));
        });
        GC.KeepAlive(keep);
    }

    [Fact]
    public void ALongCallDoesNotKeepWhatCameLater()
    {
        var (keep, d) = KeptStruct();
        InC(() =>
            InRuby(() =>
            {
                long before = GC.GetTotalMemory(true);
                for (int i = 0; i < 500; i++)
                {
                    InC(() => In(d) = (ulong)Handles.Of(new RString(new byte[100_000])));
                    Look();
                }
                Assert.InRange(GC.GetTotalMemory(true) - before, long.MinValue, 10_000_000); // of 50 MB
            })
        );
        GC.KeepAlive(keep);
    }

    /// <summary>With several threads in C, there is always another call that could have an object.</summary>
    [Fact]
    public void CallsThatAlwaysOverlapDoNotKeepObjectsForever()
    {
        RT.Threads = true;
        long before = GC.GetTotalMemory(true);
        Thread last = null;
        ManualResetEventSlim goOn = null;
        for (int i = 0; i < 300; i++)
        {
            using var inside = new ManualResetEventSlim();
            var end = new ManualResetEventSlim();
            var thread = new Thread(() =>
                InC(() =>
                {
                    Handles.Of(new RString(new byte[100_000]));
                    InRuby(() =>
                    {
                        inside.Set();
                        end.Wait();
                    });
                })
            );
            thread.Start();
            inside.Wait();
            goOn?.Set();
            last?.Join();
            (last, goOn) = (thread, end);
            Look();
        }
        Assert.InRange(GC.GetTotalMemory(true) - before, long.MinValue, 10_000_000); // of 30 MB
        goOn.Set();
        last.Join();
    }

    /// <summary>The same for structs that mention each other.</summary>
    [Fact]
    public void CallsThatAlwaysOverlapDoNotKeepDeadStructsForever()
    {
        FreeAll();
        RT.Threads = true;
        Thread last = null;
        ManualResetEventSlim goOn = null;
        for (int i = 0; i < 100; i++)
        {
            using var inside = new ManualResetEventSlim();
            var end = new ManualResetEventSlim();
            var thread = new Thread(() =>
                InC(() =>
                {
                    ulong a = NewStruct(),
                        b = NewStruct();
                    (In(a), In(b)) = (b, a);
                    InRuby(() =>
                    {
                        inside.Set();
                        end.Wait();
                    });
                })
            );
            thread.Start();
            inside.Wait();
            goOn?.Set();
            last?.Join();
            (last, goOn) = (thread, end);
            CollectAll();
            Look();
        }
        Assert.InRange(freed, 150, 200);
        goOn.Set();
        last.Join();
    }

    /// <summary>All calls use one struct, so any of them could have got something from another. But not what had died before it began.</summary>
    [Fact]
    public void CallsThatShareAStructDoNotKeepWhatDiedBefore()
    {
        FreeAll();
        RT.Threads = true;
        DataObject all = null;
        InC(() => Handles.Of(all = new DataObject(RT.CObject)));
        for (int i = 0; i < 50; i++)
            InC(() =>
            {
                ulong a = NewStruct(),
                    b = NewStruct();
                (In(a), In(b)) = (b, a);
            });
        Look();
        using var inside = new CountdownEvent(2);
        using var end = new ManualResetEventSlim();
        var threads = Enumerable
            .Range(0, 2)
            .Select(_ => new Thread(() =>
                InC(() =>
                {
                    Handles.Of(all);
                    InRuby(() =>
                    {
                        inside.Signal();
                        end.Wait();
                    });
                })
            ))
            .ToList();
        threads.ForEach(t => t.Start());
        inside.Wait();
        CollectAll();
        Look();
        long now = freed;
        end.Set();
        threads.ForEach(t => t.Join());
        Assert.InRange(now, 98, 100);
    }

    [Fact]
    public void DeadStringsAreNotKeptInPlace()
    {
        long before = GC.GetTotalMemory(true);
        for (int i = 0; i < 1000; i++)
            InC(() =>
            {
                var s = new RString(new byte[1 << 20]);
                Handles.Bytes(Handles.Of(s), s);
            });
        Assert.InRange(GC.GetTotalMemory(true) - before, long.MinValue, 200L << 20);
    }

    [Fact]
    public void MarkFunctionsCanUseObjects()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        code.UsesObjectsInMark = true;
        for (int i = 0; i < 20; i++)
        {
            InC(() => In(d) = NewStruct());
            Look();
        }
        Assert.Equal(19, FreeAll());
        code.UsesObjectsInMark = false;
        GC.KeepAlive(keep);
    }

    [Fact]
    public void AFailingMarkFunctionKeepsNothing()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        InC(() => In(d) = NewStruct());
        code.UsesObjectsInMark = code.FailsToMark = true;
        for (int i = 0; i < 3; i++)
            Assert.Throws<InvalidOperationException>(Look);
        code.UsesObjectsInMark = code.FailsToMark = false;
        In(d) = 0;
        Assert.Equal(1, FreeAll());
        GC.KeepAlive(keep);
    }

    /// <summary>C keeps a pointer that it does not mark, as caches do that dfree clears, and uses it before dfree has run.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeadStructThatCFindsAgainLivesOnWithAllItMentions(bool inStruct)
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        ulong found = 0;
        InC(() =>
        {
            found = NewStruct();
            In(found) = NewStruct();
        });
        Look();
        CollectAll(); // both wait for their dfree now
        InC(() =>
        {
            if (inStruct)
                In(d) = found;
            else
                Handles.Object(found);
        });
        Look();
        Assert.Equal(0, freed);
        Assert.True(IsStruct(In(found)));

        In(d) = 0;
        Assert.Equal(2, FreeAll());
        GC.KeepAlive(keep);
    }

    /// <summary>
    /// C moves one struct from another to a third, where a call reads it and then someone removes it. The mark functions have not run since, and .NET has
    /// found the first two dead. Only what the other one mentioned the last time tells that the call can have it.
    /// </summary>
    [Fact]
    public void ASuspendedCallKeepsADeadStructThatItRead()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        var other = OtherWithStruct();
        Look();
        InC(() => (In(d), In(other.Value)) = (In(other.Value), 0));
        other.Keep[0] = null;
        InC(() =>
        {
            ulong variable = In(d);
            InRuby(() =>
            {
                InC(() => In(d) = 0);
                CollectAll(); // both wait for their dfree now
                Look();
                CollectAll();
            });
            Assert.True(IsStruct(variable));
            Assert.Equal(0ul, In(variable));
        });
        Assert.Equal(2, FreeAll());
        GC.KeepAlive(keep);
    }

    /// <summary>
    /// The last struct that mentions something dies, while a call has it in a variable that it read from another one. Something else that is dead mentions that
    /// struct, so the call does not get the struct itself.
    /// </summary>
    [Fact]
    public void ASuspendedCallKeepsWhatADeadStructMentions()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        var from = StructsInARow();
        Look();
        InC(() =>
        {
            Handles.Of(from[0]); // C gets it as an argument
            In(d) = In((ulong)((DataObject)from[0]).Slot);
        });
        from[0] = null;
        InC(() =>
        {
            ulong variable = In(d);
            InRuby(() =>
            {
                InC(() => In(d) = 0);
                for (int i = 0; i < 4; i++)
                {
                    Look();
                    CollectAll();
                }
            });
            Assert.Equal(11, NumberAt(variable));
        });
        GC.KeepAlive(keep);
    }

    /// <summary>C gets something from Ruby that also an old struct mentions, which it has not seen for long. That one dies while a call has it in a variable.</summary>
    [Fact]
    public void ASuspendedCallKeepsWhatAnOldStructMentions()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        var old = StructAndNumber();
        for (int i = 0; i < 3; i++)
            Look();
        InC(() => In(d) = (ulong)Handles.Of(old[1]));
        old[1] = null;
        InC(() =>
        {
            ulong variable = In(d);
            InRuby(() =>
            {
                InC(() => In(d) = 0);
                Look();
                old[0] = null;
                for (int i = 0; i < 4; i++)
                {
                    CollectAll();
                    Look();
                }
            });
            Assert.Equal(11, NumberAt(variable));
        });
        GC.KeepAlive(keep);
    }

    static RBasic[] StructAndNumber()
    {
        var (first, value) = KeptStruct();
        RBasic number = null;
        InC(() => number = Handles.Object(In(value) = NewNumber(11)));
        return [first, number];
    }

    /// <summary>The first mentions a number, and a dead one mentions the first.</summary>
    static RBasic[] StructsInARow()
    {
        var (first, value) = KeptStruct();
        InC(() =>
        {
            In(value) = NewNumber(11);
            In(NewStruct()) = value;
        });
        return [first];
    }

    static (RBasic[] Keep, ulong Value) OtherWithStruct()
    {
        var (other, value) = KeptStruct();
        InC(() => In(value) = NewStruct());
        return ([other], value);
    }

    [Fact]
    public void AFailingFreeFunctionDoesNotStopTheOthers()
    {
        FreeAll();
        InC(() =>
        {
            for (int i = 0; i < 10; i++)
                NewStruct();
        });
        Look();
        CollectAll();
        code.FailsToFree = true;
        Assert.Throws<InvalidOperationException>(Look);
        Assert.Equal(9, freed);
        Look();
    }

    /// <summary>GC.start</summary>
    [Fact]
    public void ACollectionOnRequestFreesAtOnce()
    {
        FreeAll();
        var (keep, d) = KeptStruct();
        InC(() =>
        {
            In(d) = NewStruct();
            In(NewStruct()) = NewStruct();
        });
        Handles.CollectAll();
        Assert.Equal(2, freed);
        Assert.True(IsStruct(In(d)));
        InC(() =>
        {
            ulong variable = NewStruct();
            InRuby(Handles.CollectAll);
            Assert.True(IsStruct(variable));
        });
        Assert.Equal(2, freed);
        Handles.CollectAll();
        Assert.Equal(3, freed);
        GC.KeepAlive(keep);
    }

    /// <summary>A struct may own something scarce that nobody counts.</summary>
    [Fact]
    public void WhenNetHasCollectedDeadStructsAreFreedSoon()
    {
        FreeAll();
        for (int round = 1; round <= 2; round++) // the second time after an odd number of calls: it must not depend on that
        {
            InC(() => NewStruct());
            for (int i = 0; i < 400; i++)
            {
                if (i % 100 == 99)
                    CollectAll();
                InC(() => InRuby(() => { }));
            }
            Assert.Equal(round, freed);
        }
    }

    [Fact]
    public void AStructThatCNeverSawJustDies()
    {
        InC(() => _ = new DataObject(RT.CObject) { Mark = 1, Free = 2 });
        CollectAll();
        Look();
    }

    static void Run(int threads)
    {
        Exception error = null;
        var shared = new Shared();
        RT.Threads = threads > 1;
        var all = Enumerable
            .Range(0, threads)
            .Select(i => new Thread(() =>
            {
                try
                {
                    var p = new Program(i + 1, shared);
                    for (int n = 0; n < 1000 / threads && error == null; n++)
                        p.Ruby(0);
                }
                catch (Exception e)
                {
                    error ??= e;
                }
            }))
            .ToList();
        all.ForEach(t => t.Start());
        all.ForEach(t => t.Join());
        if (error != null)
            throw new Exception("a run failed", error);
    }
}
