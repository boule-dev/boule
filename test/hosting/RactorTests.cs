using System.Drawing;
using Xunit;

namespace Boule.Tests;

public struct Pair(string name, int[] numbers)
{
    public string Name = name;
    public int[] Numbers = numbers;
}

public readonly struct Handle(long address)
{
    public nint Address { get; } = (nint)address;
}

/// <summary>What Ractors do with objects of .NET, and what CRuby does in another way.</summary>
public class RactorTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;

    static void Check(string expected, string code) => Assert.Equal(expected, Ruby.Eval("Warning[:experimental] = false\n" + code).Inspect());

    static void Fails(string error, string message, string code)
    {
        var e = Assert.Throws<RubyException>(() => Ruby.Eval("Warning[:experimental] = false\n" + code));
        Assert.Equal(error, e.ClassName);
        Assert.Contains(message, e.Message);
    }

    [Theory]
    [InlineData("DotNet::System::Guid.Empty")]
    [InlineData("DotNet::System::DateTime.new(2026, 12, 29)")]
    [InlineData("DotNet::System::DayOfWeek::Monday")]
    public void Values_that_cannot_change_are_shared_and_frozen(string value)
    {
        Check("[true, true]", $"x = {value}; [x.frozen?, Ractor.shareable?(x)]");
        Check("true", $"Ractor.new({value}) {{ |x| x.frozen? && Ractor.shareable?(x) }}.value");
        Fails("FrozenError", "can't modify frozen", $"{value}.instance_variable_set(:@a, 1)");
        Fails("FrozenError", "can't modify frozen", $"x = {value}; def x.more = 1");
    }

    [Fact]
    public void Structs_that_can_change_are_copied()
    {
        const string size = "size = DotNet::System::Drawing::Size.new(1, 2); ";
        Assert.False(typeof(Size).IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false));
        Check("[false, false]", size + "[size.frozen?, Ractor.shareable?(size)]");
        Check("[9, 1]", size + "[Ractor.new(size) { |x| x.Width = 9; x.Width }.value, size.Width]");
        Check("[1, Ractor::MovedError]", size + "r = Ractor.new { Ractor.receive.Width }; r.send(size, move: true); [r.value, (size.Width rescue $!.class)]");
    }

    [Theory]
    [InlineData("DotNet::System::Text::StringBuilder.new")]
    [InlineData("DotNet::System::Collections::ArrayList.new")]
    [InlineData("DotNet::Boule::Tests::Pair.new('a', [1])")]
    [InlineData("DotNet::Boule::Tests::Handle.new(1)")]
    public void Others_are_refused(string value)
    {
        Fails("Ractor::Error", "can not copy", $"Ractor.new({value}) {{ }}");
        Fails("Ractor::Error", "can not move", $"Ractor::Port.new.send({value}, move: true)");
        Check("false", $"Ractor.shareable?({value}.freeze)");
    }

    /// <summary>Only the program knows whether threads can use an object at the same time, and says so with make_shareable.</summary>
    [Fact]
    public void The_program_can_vouch_for_an_object()
    {
        Check(
            "[true, true, \"ab\"]",
            """
            text = DotNet::System::Text::StringBuilder.new("a")
            Ractor.make_shareable(text)
            Ractor.new(text) { |x| x.Append("b"); nil }.value
            [text.frozen?, Ractor.shareable?(text), text.to_string]
            """
        );
        Check("[1, 2]", "list = Ractor.make_shareable(DotNet::System::Collections::ArrayList.new); Ractor.new(list) { |x| x << 1 << 2; nil }.value; list.to_a");
        Fails("FrozenError", "can't modify frozen", "Ractor.make_shareable(DotNet::System::Collections::ArrayList.new).instance_variable_set(:@a, 1)");
        // one that the program has frozen before stays so
        Fails("FrozenError", "can't modify frozen", "list = DotNet::System::Collections::ArrayList.new.freeze; Ractor.make_shareable(list); list << 1");
    }

    /// <summary>The library itself makes its types shareable, and freezing a module does so with its functions.</summary>
    [Fact]
    public void Objects_of_ffi_can_be_shared() =>
        Check(
            "[true, 5, 6, true, true, false]",
            """
            require "ffi"
            module RactorTestC
              extend FFI::Library
              ffi_lib FFI::Library::LIBC
              attach_function :abs, [:int], :int
              class Point < FFI::Struct; layout :x, :int, :name, [:char, 4]; end
              freeze
            end
            [Ractor.shareable?(FFI::TypeDefs), RactorTestC.abs(-5), Ractor.new { RactorTestC.abs(-6) }.value, Ractor.shareable?(FFI::Type::INT), Ractor.shareable?(Ractor.make_shareable(RactorTestC::Point.layout)),
             Ractor.shareable?(FFI::MemoryPointer.new(4))]
            """
        );

    /// <summary>CRuby refuses these in all Ractors but the main one.</summary>
    [Fact]
    public void Constants_and_globals_are_not_checked()
    {
        Check("[[\"a\"], 3, 4]", "$ractor_test = 3; class RactorTest; LIST = [+'a']; @@four = 4; def self.four = @@four; end; Ractor.new { [RactorTest::LIST, $ractor_test, RactorTest.four] }.value");
        Check("5", "Ractor.new { $ractor_test = 5 }.value; $ractor_test");
    }

    /// <summary>CRuby crashes.</summary>
    [Fact]
    public void Only_a_port_can_monitor()
    {
        Fails("TypeError", "wrong argument type Integer (expected Ractor::Port)", "Ractor.new {}.monitor(1)");
        Fails("TypeError", "wrong argument type NilClass (expected Ractor::Port)", "Ractor.new {}.unmonitor(nil)");
    }

    [Fact]
    public void An_object_that_a_message_has_twice_moves_once() =>
        Check("[[\"a\", \"a\"], true]", "s = +'a'; port = Ractor::Port.new; port.send([s, s], move: true); all = port.receive; [all, all[0].equal?(all[1])]");

    [Fact]
    public void Elements_of_a_Set_are_copied() =>
        Check("[Set[[1]], Set[[1, 2]]]", "s = Set[[1]]; port = Ractor::Port.new; port << s; t = port.receive; t.first << 2; [s, Set.new(t.to_a)]");

    [Fact]
    public void Ractors_run_at_the_same_time() =>
        Check("[1, 2]", "a = Ractor.new { Ractor.receive << 1; Ractor.receive }; b = Ractor.new(a) { |o| o << (mine = Ractor::Port.new); x = mine.receive; o << 2; x }; [b.value, a.value]");

    [Fact]
    public async Task Threads_of_NET_belong_to_the_main_one() =>
        Assert.Equal("[true, 7]", await Task.Run(() => Ruby.Eval("[Ractor.main?, Ractor.new { 7 }.value]").Inspect()));
}
