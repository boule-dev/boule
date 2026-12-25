# Ruby and .NET

First version; the public API may still change. Runnable examples: [examples/embedding](../examples/embedding/Program.cs) (C#
running Ruby) and [examples/dotnet.rb](../examples/dotnet.rb) (Ruby using .NET).

## Ruby from C#

Reference `src/Boule.Hosting`. The public API is the namespace `Boule`. Types in `Boule.Runtime` and `Boule.Verneuil` are
public only because compiled Ruby needs them; they are not part of the API and change without notice.

```csharp
var ruby = RubyEngine.Shared;                       // one per process, started on first use

long n = ruby.Eval<long>("(1..10).sum");
RubyValue list = ruby.Eval("[3, 1, 2]");            // any Ruby object
int[] sorted = list.Call<int[]>("sort");

ruby.SetGlobal("$order", order);                    // by reference
ruby.Load("rules.rb");
string s = ruby.Call<string>("describe", order, 10); // a method defined at the top level

try { ruby.Eval("raise ArgumentError, 'no'"); }
catch (RubyException e) when (e.IsA("ArgumentError"))
{
    Console.WriteLine($"{e.ClassName}: {e.Message}\n{string.Join("\n", e.RubyBacktrace)}");
}
```

An interface gives the calls types and completion:

```csharp
public interface IShop
{
    string Describe(Order order, int width);        // describe
    bool IsOpen { get; }                            // is_open?, open? or is_open
    [RubyName("close!")] void Close();
}

IShop shop = ruby.Bind<IShop>();                    // top-level methods
IShop other = ruby.Eval("Shop.new").Bind<IShop>();  // methods of an object
```

`Bind` checks at once that every method exists and takes that number of arguments, and throws `MissingMethodException` if not.
Types are only checked when a call returns. A method redefined later is picked up.

- Every Ruby error arrives as `RubyException`, also syntax errors and stack overflow.
- An exception from .NET code that Ruby called arrives as it was thrown, also if Ruby rescued it and raised it again. Its stack
  trace runs from C# through the Ruby methods into C#. `RubyException.BacktraceOf(e)` gives the Ruby files and lines.
- `ruby.LineNumbersInStackTraces = true` puts files and lines into .NET stack traces too, for Ruby code loaded after it. The
  code runs as fast, but takes longer to compile: about 0.1 s more at the start, and more for large files, because every
  method is compiled at once instead of on its first call. Code that uses `eval` or `binding`, or has more than about 8 million characters of strings, stays without lines.
- `exit` raises `SystemExit` instead of ending the program. `exit!` still ends it.
- Local variables do not survive from one `Eval` to the next. Methods, classes and globals do.
- Calls may come from any thread and do not exclude each other. How deep Ruby can recurse depends on the calling thread's stack.
- Ruby code can do everything the program can. This is not a sandbox.
- Ruby's output goes to the process's standard output, not to `Console.Out`.

## .NET from Ruby

Public types are constants under `DotNet`. No `require` is needed.

```ruby
date = DotNet::System::DateTime.new(2026, 12, 25)
date.add_days(7).to_string("yyyy-MM-dd")            # or AddDays, ToString
date.day_of_week == DotNet::System::DayOfWeek::Friday

begin
  DotNet::System::Int32.parse("ruby")
rescue DotNet::System::FormatException => e         # a StandardError
  e.message
end
```

- `include DotNet::System::Text` makes the types of a namespace available by their short names, in a class, a module or the
  whole program. At the top level Ruby's own `String`, `Array` and so on win. Inside a class or module that includes
  `DotNet::System`, .NET's win.
- Members have their .NET name and a snake_case one. Redefining either in Ruby changes both, unless
  Ruby has already defined the other one itself: then each keeps its own definition.
- Ruby's own methods win over a snake_case name; the .NET name always reaches .NET's: `obj.send` is Ruby's, `obj.Send` is
  .NET's. This concerns `class`, `clone`, `display`, `dup`, `extend`, `freeze`, `hash`, `initialize`, `inspect`, `itself`,
  `method`, `methods`, `send`, `tap` and `then`; for static members also `allocate`, `ancestors`, `constants`, `include`,
  `name`, `new`, `prepend`, `private`, `public` and `superclass`; for collections everything in `Enumerable` and the methods below.
- Properties and fields read and write like attributes, indexers like `[]`. Enum members and constants are Ruby constants.
- Overloads are chosen by the arguments, exact types first. A call that fits two equally well raises `ArgumentError`.
- Arrays, lists and other `IEnumerable`s have `each`, `size`, `empty?` and Ruby's `Enumerable`. They are read one element
  at a time, so `first(2)` or `break` works on endless ones. Dictionaries give `[key, value]` pairs, like Hash. Those with
  positions (`IList`) also have `[]` with negative positions and ranges, `[]=`, `<<`, `push`, `pop`, `at`, `last`, `index`,
  `each_index`, `join` and `reverse`. What Ruby adds must fit the element type. `list.sort` and `list.reverse` return a new
  Ruby Array, `list.Sort` and `list.Reverse` change the list. They are not Ruby Arrays; `to_a` makes one, a copy.
- Types are looked up in loaded assemblies and in those deployed with the program whose name matches the namespace.
  `DotNet.load_assembly("Name")`, or a path ending in `.dll`, loads any other.
- .NET classes can be reopened to add Ruby methods, but not inherited from.

## Conversions

| Ruby | .NET |
|---|---|
| Integer | any integer type it fits, `BigInteger`, `double`, `float`, `decimal` |
| Float | `double`, `float`, `decimal`; never an integer |
| String, Symbol | `string` (a copy). A String also fits `char` if it has one character, and `byte[]` |
| true, false, nil | `bool`, `null` |
| Array, Hash | arrays, `List<T>`, `Dictionary<K, V>` and their interfaces (a copy) |
| anything | `RubyValue`, and `object` when nothing closer fits |

In the other direction numbers, `string`, `char`, `bool` and `null` are converted. All other objects, including `decimal`, enums
and collections, are passed by reference, and the same object is always the same Ruby object (value types excepted).

## Not yet

Generic types and methods, blocks as delegates, events, `ref` and `out`, operators, extension methods, inheriting from .NET
classes, keyword arguments from C#, interfaces with events, generic or `Task` methods in `Bind`, and awaiting a `Task`: a `Task` is returned as an object and nothing waits for it.
