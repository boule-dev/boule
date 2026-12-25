# Ruby and .NET

First version; the public API may still change. Runnable examples: [examples/embedding](../examples/embedding/Program.cs) (C#
running Ruby), [examples/library](../examples/library) (C# referencing a Ruby project) and [examples/dotnet.rb](../examples/dotnet.rb) (Ruby using .NET).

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
- Blocks of `at_exit` and `END` run when the .NET program ends: when `Main` returns or something calls `Environment.Exit`. Errors in
  them are printed to standard error, and the exit code stays that of the program, also after `exit 3` in a block. They do not run after
  `exit!` or when an unhandled .NET exception ends the program. The program does not end before the blocks do. A block must not call
  `Environment.Exit`: .NET would wait for itself forever. `exit!` works there.
- In a program that `boule run` started, `DotNet::System::Environment.exit` ends the process at once, without `at_exit` blocks. Use `exit`.
- Local variables do not survive from one `Eval` to the next. Methods, classes and globals do.
- Calls may come from any thread and do not exclude each other. How deep Ruby can recurse depends on the calling thread's stack.
- Ruby code can do everything the program can. This is not a sandbox.
- Ruby's output goes to the process's standard output, not to `Console.Out`.

## Ruby projects

Where `RubyEngine` runs code that is only known when the program runs, a Ruby project becomes a DLL that other projects
reference. The compiler then checks calls into it, and editors complete them.

```xml
<!-- Greeter/Greeter.rbproj -->
<Project Sdk="Boule.Sdk/0.0.1">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
```

```ruby
# Greeter/greeter.rb
require_relative "phrases"

module Greeter
  #: (String) -> String
  def self.greet(name) = "#{Phrases.hello}, #{name}"

  # @rbs hour: Integer
  # @rbs return: bool
  def self.open?(hour = 12) = (9...17).cover?(hour)
end
```

```csharp
// App.csproj: <ProjectReference Include="../Greeter/Greeter.rbproj" />
string s = Greeter.Greet("Bob");
bool open = Greeter.Open(8) || Greeter.Open();
```

The packages are not published yet. `eng/pack.sh` builds them into `artifacts/packages`; add that directory as a package source in
a `nuget.config`. `dotnet build`, `dotnet pack` and `dotnet sln add` work as usual.

- **Only methods with an RBS type are exported**, written as [inline comments](https://github.com/ruby/rbs/blob/master/docs/inline.md):
  `#: (String) -> String` or `# @rbs` above the method, or `#: Float` behind it for a return type alone. A type that cannot be
  exported is a build error. `# @rbs skip` leaves out a method or module on purpose.
- Exported are `def self.` methods of modules and classes. They become static methods of a static class of the same name, nested
  like the module. Instance methods are not exported, typed or not. Methods of the module itself that are written in another way
  (`class << self`, `module_function`, `def Name.x`, inside an `if`) are not either; if they have a type, the build warns.
- Names follow the rules of `Bind` backwards: `add_item` is `AddItem`, `empty?` is `IsEmpty()`, `close!` is `Close`. A `?` method with
  parameters gets no `Is`. If two methods end up the same, the build fails.
- Each optional parameter gives one more overload, and Ruby computes the default. Several RBS signatures give overloads too.
- All `.rb` files below the project are in the DLL. The one named like the project runs first, on the first call, and
  requires the others; `<RubyMain>` names a different one. If it raises, the next call tries again.
- While one thread runs a library's files for the first time, others that call the same library wait. So a file must not, while it
  loads, wait for a thread that calls its own library: both would wait forever, as in a static constructor in C#. When two threads
  load libraries that use each other, one of them sees the other library as far as it is defined, instead of waiting forever.
- A process can only load one Ruby DLL of each name, also with several `AssemblyLoadContext`s.
- Types say what C# may pass, and what Ruby returns is checked on every call: `InvalidCastException` if it is something else,
  including nil where the type has no `?`.
  Errors are the same as with `RubyEngine`, and all Ruby code shares the one `RubyEngine.Shared`.

| RBS | parameter | return value |
|---|---|---|
| `Integer`, `Float` | `long`, `double` | the same |
| `String`, `bool` | `string`, `bool` | the same |
| `Array[T]` | `IList<T>` | the same |
| `Hash[K, V]` | `IDictionary<K, V>` | the same |
| `T?` | `T?` | `T?` |
| `untyped` | `object?` | `RubyValue` |
| `void`, `nil` | | `void` |

Collections go by reference in both directions, see [below](#collections). In one, `untyped` is `object?`.

**The Ruby source is in the DLL, readable by anyone who has it.** The compiled code only runs on the exact build of Boule that
made it; any other compiles the source when the DLL loads. `<EmbedRubySource>false</EmbedRubySource>` leaves it out: after an
update of Boule the DLL must then be built again. Files that use `eval`, `binding` or `local_variables` always need their source.

Ruby can use such a DLL, and any C# or F# project, through `DotNet::`: `DotNet::Greeter.Greet("Bob")`.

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
  at a time, so `first(2)` or `break` works on endless ones and is fast on large ones. Dictionaries give `[key, value]` pairs, like Hash.
  Lists are Arrays and dictionaries are Hashes to Ruby, see [Collections](#collections).
- Types are looked up in loaded assemblies and in those deployed with the program whose name matches the namespace.
  `DotNet.load_assembly("Name")`, or a path ending in `.dll`, loads any other.
- .NET classes can be reopened to add Ruby methods, but not inherited from.
- Interfaces are modules: `stream.is_a?(DotNet::System::IDisposable)`, `when DotNet::System::Collections::IList`. Ruby methods added to
  one reach every object that implements it. `ancestors` has them all, except those that are not public and two groups of .NET's
  own that are about types, not objects: `System.Numerics`, such as `INumber<T>`, and `IParsable<T>` and its variants. A method with the
  name of an Array method, such as `first`, on `IList` changes a `List<int>`, but not an `int[]`: there `IList` belongs to
  `System.Array`, which comes after Ruby's Array. A Ruby class that includes one does not implement it for .NET.

## Collections

Lists and dictionaries are never copied behind your back: both languages work on the same object.

**A .NET list in Ruby is an Array, a dictionary is a Hash.** This is true for everything that implements `IList`, `IList<T>`,
`IDictionary` or `IDictionary<K, V>`, including one-dimensional .NET arrays.

```ruby
# prices is a List<int>, stock a Dictionary<string, int>
prices.is_a?(Array)                  # true, and `when Array` matches
prices << 5
prices.map! { |p| p * 2 }            # changes the List<int>
prices == [6, 2, 10]                 # compares the elements
stock.fetch("pen") { 0 }
stock.reject! { |name, n| n == 0 }   # changes the Dictionary
```

- They have all methods of Array and Hash, and those you add to these classes. `class` is still the .NET class, for example
  `DotNet::System::Collections::Generic::List[Int32]`; this is how it is shown, not something you can write. .NET's own methods
  remain: `list.sort` returns a new Array, `list.Sort` sorts the list.
- Methods that return a new collection return a Ruby Array or Hash. So do `to_a`, `to_h`, `dup` and `clone`, which copy.
- What Ruby puts in must fit the element type, otherwise it is a `TypeError` and nothing changes, except that
  `map!` stores one element after the other and stops at the first that does not fit. A `List<int>` cannot be extended past
  its end with gaps, since there is no nil to fill them: `IndexError`.
- A .NET array cannot change its size, and some collections are read-only: `NotSupportedException`. Everything else
  works: `array.sort!`, `array.map!`.
- `==`, `eql?` and `hash` compare the contents, so as a key of a Hash a list counts by what is in it.
- A dictionary keeps its own order and its own way of comparing keys. It has no default value. `dictionary[:pen]` finds `"pen"`.
  All methods that take keys, such as `fetch`, `values_at` or `slice`, look them up this way.
- A block may change the dictionary it iterates over: deleted entries do not come any more, new ones do not come either.
  If .NET code changes it during the iteration, the next step raises .NET's `InvalidOperationException`, as in a `foreach`.
- Methods written for whole collections, such as `insert` or `transform_values!`, take time proportional to the size even if they change one element.
  They then change only that element, which is what an `ObservableCollection` reports. They write when they are done, so a key that
  the block of `transform_values!` deletes from the same dictionary comes back.
- Strings are copies here too. A method that changes the collection, such as `transform_values!`, `map!` or `sort_by!`, stores what its
  block did to a String with `<<`; `each` does not, and neither does `sort_by!` when `break` or an exception leaves its block.
- `to_s` shows the elements. For a type with a text form of its own, such as `JsonObject`, call `ToString`.

**A Ruby Array is an `IList<T>` in .NET, a Hash an `IDictionary<K, V>`**, when a parameter, property or `As<T>()` asks for one of the
interfaces these implement: also `IEnumerable<T>`, `IReadOnlyList<T>`, `IReadOnlyDictionary<K, V>`, `IList` and so on.

```csharp
IList<string> words = ruby.Eval<IList<string>>("$words = %w[a b]");
words.Add("c");                      // $words is now ["a", "b", "c"]
```

- Elements are converted each time they are read. Strings are copies, so changing one with `<<` in Ruby changes the Array, but
  not a `string` that .NET has already read.
- All elements are checked when the collection is passed. If Ruby puts in something else later, reading it is an `InvalidCastException`.
- In a dictionary with string keys, `d["name"]` also finds the key `:name`. New keys become Strings.
  If a Hash has both `:name` and `"name"`, .NET sees the key twice, and `new Dictionary<string, V>(d)` fails.
- A frozen Array or Hash is read-only.
- A parameter of type `T[]`, `List<T>` or `Dictionary<K, V>` can only get a copy, because these types have their own storage.

## Conversions

| Ruby | .NET |
|---|---|
| Integer | any integer type it fits, `BigInteger`, `double`, `float`, `decimal` |
| Float | `double`, `float`, `decimal`; never an integer |
| String, Symbol | `string` (a copy). A String also fits `char` if it has one character, and `byte[]` |
| true, false, nil | `bool`, `null` |
| Array, Hash | `IList<T>`, `IDictionary<K, V>` and their interfaces by reference; arrays, `List<T>`, `Dictionary<K, V>` as a copy |
| anything | `RubyValue`, and `object` when nothing closer fits |

In the other direction numbers, `string`, `char`, `bool` and `null` are converted. All other objects, including `decimal`, enums
and collections, are passed by reference, and the same object is always the same Ruby object (value types excepted).

## Not yet

Generic types and methods, blocks as delegates, events, `ref` and `out`, operators, extension methods, inheriting from .NET
classes, keyword arguments from C#, interfaces with events, generic or `Task` methods in `Bind`, and awaiting a `Task`: a `Task` is returned as an object and nothing waits for it.
