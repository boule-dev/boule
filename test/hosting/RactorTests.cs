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

/// <summary>What Ractors do with objects of .NET, which CRuby does not have.</summary>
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
        Fails("FrozenError", "can't modify frozen", $"{value}.instance_variable_set(:@a, 1)");
        Fails("FrozenError", "can't modify frozen", $"x = {value}; def x.more = 1");
    }

    [Fact]
    public void Structs_that_can_change_are_copied()
    {
        const string size = "size = DotNet::System::Drawing::Size.new(1, 2); ";
        Assert.False(typeof(Size).IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false));
        Check("[false, false]", size + "[size.frozen?, Ractor.shareable?(size)]");
        Check("[true, false]", size + "[Ractor.make_shareable(size, copy: true).frozen?, size.frozen?]");
    }

    [Theory]
    [InlineData("DotNet::System::Text::StringBuilder.new")]
    [InlineData("DotNet::System::Collections::ArrayList.new")]
    [InlineData("DotNet::Boule::Tests::Pair.new('a', [1])")]
    [InlineData("DotNet::Boule::Tests::Handle.new(1)")]
    public void Others_cannot_be_shared(string value)
    {
        Fails("Ractor::Error", "can not copy", $"Ractor.make_shareable({value}, copy: true)");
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
            text.Append("b")
            [text.frozen?, Ractor.shareable?(text), text.to_string]
            """
        );
        Check("[1, 2]", "list = Ractor.make_shareable(DotNet::System::Collections::ArrayList.new); list << 1 << 2; list.to_a");
        Fails("FrozenError", "can't modify frozen", "Ractor.make_shareable(DotNet::System::Collections::ArrayList.new).instance_variable_set(:@a, 1)");
        // one that the program has frozen before stays so
        Fails("FrozenError", "can't modify frozen", "list = DotNet::System::Collections::ArrayList.new.freeze; Ractor.make_shareable(list); list << 1");
    }

    /// <summary>The library itself makes its types shareable, and freezing a module does so with its functions.</summary>
    [Fact]
    public void Objects_of_ffi_can_be_shared() =>
        Check(
            "[true, 5, true, true, false]",
            """
            require "ffi"
            module RactorTestC
              extend FFI::Library
              ffi_lib FFI::Library::LIBC
              attach_function :abs, [:int], :int
              class Point < FFI::Struct; layout :x, :int, :name, [:char, 4]; end
              freeze
            end
            [Ractor.shareable?(FFI::TypeDefs), RactorTestC.abs(-5), Ractor.shareable?(FFI::Type::INT), Ractor.shareable?(Ractor.make_shareable(RactorTestC::Point.layout)),
             Ractor.shareable?(FFI::MemoryPointer.new(4))]
            """
        );
}
