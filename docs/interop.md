# Ruby and .NET

First version; the public API may still change. Runnable examples:

- [examples/embedding](../examples/embedding/Program.cs): C# running Ruby
- [examples/library](../examples/library): C# referencing a Ruby project
- [examples/dotnet.rb](../examples/dotnet.rb): Ruby using .NET
- [examples/strings](../examples/strings): `string` and `RubyString`
- [examples/collections](../examples/collections/Program.cs): lists and dictionaries used by both languages
- [examples/readonly](../examples/readonly/Program.cs): read-only C# collections in Ruby
- [examples/extensions](../examples/extensions/Program.cs): C# extension methods in Ruby
- [examples/linq](../examples/linq/Program.cs): LINQ and blocks as delegates in Ruby
- [examples/calendar](../examples/calendar): .NET types in the types of Ruby methods

## Ruby from C#

Add the package `Boule` (`dotnet add package Boule --prerelease`), or reference `src/Boule.Hosting` in a clone of this repository. The public API is the namespace `Boule`. Types in `Boule.Runtime` and `Boule.Verneuil` are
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
  method is compiled at once instead of on its first call. Code that has more than about 8 million characters of strings stays without lines.
  A block given to `each`, `map` and the like is often compiled into the method around it and then has no line of its own, and the same goes for the call of a small method: the trace has the line in the small method, not the one that calls it. Ruby backtraces show both.
- `exit` raises `SystemExit` instead of ending the program. `exit!` still ends it. An `exit` in a Ruby `Thread` ends only that thread, and so
  does an error, also with `Thread.abort_on_exception`.
- Blocks of `at_exit` and `END` run when the .NET program ends: when `Main` returns or something calls `Environment.Exit`. Errors in
  them are printed to standard error, and the exit code stays that of the program, also after `exit 3` in a block. They do not run after
  `exit!` or when an unhandled .NET exception ends the program. The program does not end before the blocks do. A block must not call
  `Environment.Exit`: .NET would wait for itself forever. `exit!` works there.
- In a program that the `boule` command started, `DotNet::System::Environment.exit` ends the process at once, without `at_exit` blocks. Use `exit`.
- Local variables do not survive from one `Eval` to the next. Methods, classes and globals do.
- Calls may come from any thread and do not exclude each other. How deep Ruby can recurse depends on the calling thread's stack.
- `Signal.trap` works in a .NET program, too, and other handlers of the program still get the signal, unless Ruby ignores it with `"IGNORE"`. Ruby's
  handlers run on a thread of .NET, so two can run at the same time, also for the same signal. Without `trap`, Ruby does not touch signals.
- Ruby's Arrays, Hashes and Strings can be used by several threads at once, also through .NET's interfaces and `RubyString`: each single operation
  is safe. Two of them in a row, such as `if (!h.ContainsKey(k)) h.Add(k, v)`, need a lock.
- Ruby code can do everything the program can. This is not a sandbox.
- Ruby's output goes to the process's standard output, and `$stderr` and `warn` to its standard error, not to `Console.Out` and
  `Console.Error`. A write that fails raises an `Errno` error in Ruby. What is still in the buffer when a call ends or
  a .NET method is called is flushed too, but if that fails, the buffer is kept and nothing is raised.
  `ruby.SetGlobal("$stdout", writer)` sends what Ruby prints to a `TextWriter` instead.

## Ruby projects

Where `RubyEngine` runs code that is only known when the program runs, a Ruby project becomes a DLL that other projects
reference, or [a program](#programs). The compiler then checks calls into it, and editors complete them.

```xml
<!-- Greeter/Greeter.rbproj -->
<Project Sdk="Boule.Sdk/0.1.0-preview.3">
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

`dotnet new` makes such projects with the package `Boule.Templates`:

```sh
dotnet new install Boule.Templates
dotnet new boule-classlib -o Greeter    # a library, with a module of the same name
dotnet add App reference Greeter        # C# project App can call it
dotnet new boule-console -o Report      # a program, see below
```

`dotnet build`, `dotnet pack` and `dotnet sln add` work as usual. These packages come from nuget.org. To use your own build of them, `eng/pack.sh` makes
them in `artifacts/packages`, for the platform of the machine. They may have the same version as those on nuget.org, so the project needs a `nuget.config` that takes them from that directory only:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="own" value="/path/to/boule/artifacts/packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="own"><package pattern="Boule" /><package pattern="Boule.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

Also set the environment variable `NUGET_PACKAGES` to a directory of its own for this project, and empty it after each `eng/pack.sh`. NuGet's usual one, `~/.nuget/packages`, gets the released `Boule` when
`eng/pack.sh` [compares with it](../CONTRIBUTING.md#changing-the-public-net-api), and an own build in there would be compared with itself.

### Programs

With `<OutputType>Exe</OutputType>` a Ruby project becomes a program, which needs neither Ruby nor the `.rb` files:

```xml
<!-- Report/Report.rbproj -->
<Project Sdk="Boule.Sdk/0.1.0-preview.3">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <RubyEntry Include="report.rb" />
  </ItemGroup>
</Project>
```

`dotnet run -- arguments` runs it, and `dotnet publish -r linux-x64 --self-contained` makes a directory for machines without .NET. Copy the whole directory.
Without `--self-contained` the directory is smaller, but .NET 11 has to be installed where the program runs. With `-r`, Boule and
the program are also compiled to native code, which halves the time to start (`-p:PublishReadyToRun=false` turns that off). That includes the standard library, which makes the program about 70 MB
larger; `<PublishReadyToRunRubyLibrary>false</PublishReadyToRunRubyLibrary>` in the project leaves that part out. C# programs that are published with `PublishReadyToRun` get the same.
For Alpine Linux it is `-r linux-musl-x64` or `linux-musl-arm64`, and the program needs the package `libstdc++` there. [examples/program](../examples/program) is a program.

`-p:PublishSingleFile=true` makes **one file with everything**: .NET, Boule, the standard library, data files and gems, also those with C extensions. See
[examples/single_file](../examples/single_file).

- There can only be one `RubyEntry`, with a launcher that is not in a directory, such as `<RubyEntry Include="bin/rails" Launcher="rails" />`. The file can be renamed and copied anywhere.
- The program starts as fast as one in a directory, and writes nothing to the disk on Linux, so it also runs where it cannot write. On macOS and Windows it writes native libraries, which the
  system only loads from the disk, once into a directory of the user, where Boule also unpacks gems (`BOULE_GEM_DIRECTORY`).
- **`Dir` and `File` see the data files and gems inside** as if they were next to the program, and can read them but not change them. If there is a file of the same name on the disk, they take that one,
  so a file next to the program can replace a configuration inside. Boule's own native libraries always come from the
  inside. The directories are not on the disk: `Dir.chdir` into one fails, and new files need a directory that is there. Use
  `File.expand_path("../x", __dir__)` for them and not `File.join(__dir__, "../x")`, for which the system looks for `__dir__` itself.
- Other programs, and C extensions that open files themselves such as SQLite, do not see what is inside. `ExcludeFromSingleFile="true"` at the `Content` leaves files next to the program.
  A gem that starts a program of its own, or whose C extension needs a library next to it, does not work inside.
- Native libraries of NuGet packages stay next to the program, unless the project has `IncludeNativeLibrariesForSelfExtract`, as for all .NET programs.
- `-p:EnableCompressionInSingleFile=true` makes the file less than half as large, but it starts more slowly and needs about 200 MB more memory.
- `-p:IncludeAllContentForSelfExtract=true` makes a file that unpacks itself into `~/.net` or `DOTNET_BUNDLE_EXTRACT_BASE_DIR` when it first runs, for programs that need all their files on the disk.

Programs allocate up to 16 MB between two collections of .NET's youngest generation. A project can set another limit in bytes with `System.GC.Gen0MaxBudget` in its `runtimeconfig.template.json`, and whoever starts the program with the environment variable
`DOTNET_GCGen0MaxBudget` (in hexadecimal; `0` for .NET's own choice): [why 16 MB](architecture.md#the-size-of-the-youngest-generation).

Launchers for macOS are signed, but not notarized by Apple, so macOS may refuse one that was downloaded.

- There is no main method to define. The program is the top level of the file that `RubyEntry` names, as if `ruby` ran that file: `$0`, `__FILE__ == $0`, `ARGV`, `DATA`,
  `at_exit`, signals and the exit status are the same.
- **Each `RubyEntry` gets a launcher of its own**, named like the file without `.rb`: `report.rb` is started as `report`, and `bin/report` as `bin/report`. The name of the project does not count: `greet.rbproj` with `main.rb` makes `main`. `Launcher` gives
  it another name or place. All launchers of a project share one DLL:

  ```xml
  <RubyEntry Include="bin/*" Exclude="bin/setup.sh" />
  <RubyEntry Include="tools/import.rb" Launcher="bin/import" />
  ```

  `dotnet run` and `dotnet Report.dll` start the first one, and `dotnet run -p:RubyEntry=tools/import.rb` another. A launcher only works where it is and with its name, not renamed or copied to another
  directory; a link to it does. See [examples/several_programs](../examples/several_programs).
- **`Process.daemon`** needs `AllowDaemon="true"`, such as `<RubyEntry Include="bin/rails" AllowDaemon="true" />` for `rails server -d`. With the command it is `boule --allow-daemon server.rb`, also in the
  first line of a script or in `RUBYOPT`. Without it, `Process.daemon` raises NotImplementedError and says so. See [examples/daemon](../examples/daemon).
  - .NET has no `fork`, so such a program has a second process around it from the start, until it becomes a daemon. That costs about 50 ms at the start, and 8 MB of memory. Shells and process managers see
    one program: signals, Ctrl-C, Ctrl-Z and the exit status go through. `$$` is another number than the one that the shell knows, and does not change when the program becomes a daemon.
  - Threads go on in the daemon, where CRuby only keeps the one that calls `Process.daemon`.
  - SIGTSTP, SIGTTIN and SIGTTOU from another program reach a `trap` 100 ms later, so another signal can overtake them. SIGSTOP for the outer process does not stop the program, because no process can pass it on. SIGTSTP does.
  - A signal for `$$` itself and the same one for the process that the shell knows count as one if they come within 300 ms.
  - `fork` still does not work, so neither do gems that make daemons with it, such as `daemons`. A program that systemd or a container runs does not need to be a daemon.
  - Windows has no daemons, in CRuby neither. `AllowDaemon` does nothing there.
- `__dir__` and `require_relative` start from the directory of the program. **Files that the program reads** are listed as `Content`, and are copied to the same place there:

  ```xml
  <Content Include="config/**;public/**" Exclude="**/*.key;**/.env*" />
  ```

  - All files that `Include` matches are copied, and nothing is left out by itself. **Name files with secrets in `Exclude`**, and what else does not belong into the program, such as `**/.DS_Store`.
    The build says so if files named `*.key` or `.env*` are copied. It does not recognize others with secrets.
  - Ruby files are in the DLL and not on the disk, see below. If other programs or C extensions need them as files, list them as `Content` too. The program still runs what is in the DLL. With
    `<EmbedRubySource>false</EmbedRubySource>` those files are empty.
  - A launcher cannot be where there is a data file or directory: with `Content` in `report/`, `report.rb` needs another `Launcher`.
- **`Dir` and `File` see the Ruby files in the DLL**, so `Dir["#{__dir__}/app/**/*.rb"]`, `File.exist?` and `File.stat` work as if they were on the disk, as programs with zeitwerk need. See
  [examples/plugins](../examples/plugins).
  - `File.read` and `File.open` return the source. With `<EmbedRubySource>false</EmbedRubySource>` there is none, and they raise `Errno::EACCES`.
    So does opening one of these files for writing, also with `"w"` or `"a"`, and deleting, renaming or replacing one. New files with other names can be made as usual.
  - If there is a file of the same name on the disk, `Dir` and `File` take that one. `require` still runs what is in the DLL.
  - Other programs, such as `ls`, and C extensions that open files themselves do not see them. `Dir.chdir` into a directory needs one on the disk; those of a program's Ruby files are there.
  - `<ListPackedFiles>false</ListPackedFiles>` in the project turns this off: `Dir` and `File` then only see what is on the disk.
  - The same goes for a library that C# uses, whose files seem to be in `/_/<name>/`. The files of gems are on the disk anyway.
- **Gems**: the gems of a `Gemfile` next to the project file are copied to `vendor/boule/gems` in the program's directory, with the gems that they need, and the program finds no others, whatever is
  installed on the machine. Which gems and files these are is the same as [for a library](#exported-methods). Install them with `boule bundle install`, which also compiles C extensions.
  - `require` finds the gems without Bundler. `bundler/setup` and `Bundler.require` work as well. What the `Gemfile` says is decided when the program is built, also conditions such as
    `if ENV["X"]` in it, and it does not run again. A copy of it is next to the program, for programs that look for one.
  - This includes `csv`, `irb` and the others that [come with Boule but count as installed](gems.md#installing): `require "csv"` needs `gem "csv"` in the `Gemfile`, as under Bundler, and
    `binding.irb` needs `gem "irb"`. A program without a `Gemfile` has them all, which takes 55 MB.
  - C extensions work. The build warns about one that is not compiled for Boule (BOULE0005). Some are compiled to .NET code, which runs everywhere, others to machine code, for which the build says
    `machine code for linux-x64 is in the C extensions of ...`. Build such a program on the system it is for; with another `-r` the build warns (BOULE0008). It also needs the
    libraries of the system that the extension uses.
  - The rest of `vendor` belongs to the project, which can have `Content` there.
  - The program writes nothing when it starts, so its directory can be read-only.
- `RUBYOPT` and `RUBYLIB` do not matter.
- `PublishTrimmed` does not work: .NET cannot see what Ruby code calls and leaves it out, so the program does not start.
- C# can reference it like a library. The first call then runs the file too, so what only the program should do belongs into `if __FILE__ == $0`.
  The build copies its data files to the C# program, but does not make the directories of its Ruby files there, so find data with `File.expand_path("../data/x", __dir__)`, not with
  `File.join`. It can only reference one program: the files of two would be in the same place.
- All `.rb` files in the project's directory are part of the program. `<RubyCompile Remove="test/**" />` in an `ItemGroup` leaves some out.
- MSBuild leaves out everything in a directory `bin`, because it writes there itself. Only a `RubyEntry` there is part of the program. If `.gitignore` has `bin/`, as is usual for .NET,
  git needs `!/bin/` and `/bin/*/` after it.

#### Without the .NET SDK

`boule build` makes the program of a `.rbproj`, too, with nothing but Boule: no .NET SDK, no MSBuild, no packages to download.

```sh
cd Report
boule build                      # the project in this directory, into the directory out next to it
boule build Report.rbproj -o /srv/report
```

The launchers and data files are in the same places as after `dotnet publish -r linux-x64 --self-contained`, and everything else, .NET, Boule, the DLL and the gems, is in `vendor/boule`.
Copy the whole directory, which has about 270 MB for the smallest program. It needs no .NET, and runs on machines with the same system and processor as the one that builds. There are three examples, which `dotnet publish` can build as well:
a command line tool, [examples/convert](../examples/convert), a [daemon](../examples/daemon), a [Sinatra](../examples/sinatra) and a [Rails](../examples/rails) app, whose project files say how to build and start them.
There are no special rules for Rails, but start `bin/rails db:prepare` and other tasks in the program's directory: Rake runs the `Rakefile` of the current directory, as with Ruby.

- The Boule that builds has to be one with its own .NET, such as the command from nuget.org or one published with `--self-contained`, because its files are copied into the program.
- **It only reads a small part of what a project can say**, and stops with an error at everything else, instead of making another program than `dotnet publish` would:

  | | |
  |---|---|
  | items | `RubyEntry` with `Launcher`, `Content` with `CopyToOutputDirectory`, `RubyCompile`, `RbsUncheckedGem`; with `Include`, `Exclude` and `Remove` |
  | properties of the program | `OutputType` (`Exe`), `TargetFramework`, `AssemblyName`, `Version`, `EmbedRubySource`, `ListPackedFiles`, `RbsChecks`, `InvariantGlobalization`, `SelfContained` (`true`) |
  | properties of the build | `Gemfile`, `PackGems`, `BundleWithout`, `EnableDefaultRubyItems`, `DefaultItemExcludes`, `NetTypesRbs`, `NoWarn` |

  So conditions, `$(...)`, imports, references to C# projects and NuGet packages, single files, libraries, and other systems need `dotnet publish`. `Directory.Build.props` and
  `Directory.Build.targets`, which MSBuild reads by itself, only give a warning (BOULE0009), and so does another version of `Boule.Sdk` than that of the command.
- Building again replaces the files that the last build has written, which are listed in `vendor/boule/files.txt`. Others, such as a database that the program made, stay. A directory with files
  that `boule build` did not write is not touched.
- Programs that were built into other directories of the project, with `-o`, are not taken for a part of it, neither by `boule build` nor by `dotnet publish`: their Boule, their gems, and what `files.txt` lists.
  Your own files in there are. `dotnet publish` writes no such list, so the `.rb` files that it has copied as `Content` count as yours. Use a directory in `bin` or outside the project then.
- Boule and .NET are native code in it, but the project and its gems are not: .NET's compiler for that comes with the SDK. A large program starts more slowly than after `dotnet publish -r`.

### Exported methods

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
- **Gems**: with a `Gemfile` next to the project file, its gems are packed into the DLL, all their files included, and the gems that they need ([a program](#programs) has them next to it instead). Run CRuby's
  `bundle install` before the build. The machine that runs the DLL needs neither Ruby nor the gems. A `require` in the project finds them, and `bundler/setup` is not
  needed. The groups `development` and `test` stay out; `<BundleWithout>` names others, and `<PackGems>false</PackGems>` packs nothing.
  Not packed are the directories `test`, `spec`, `ext`, `doc` and the like of each gem, and gems that Boule has itself, such as `json`, `date`, `stringio`, `openssl` and `prism` in any version. Of a gem with `path:` or
  `git:`, only the files that its `.gemspec` lists are packed, or if it lists none, those in its `require_paths` and `bindir`, and always its `LICENSE`, `COPYING` and `NOTICE` (also as `LICENSE.txt` or `LICENSE-MIT`, but not `license.key`). C extensions do not work in a library; the
  build warns about them (BOULE0005), and if Boule uses its own version of a gem instead of the one in `Gemfile.lock` (BOULE0007; `<NoWarn>$(NoWarn);BOULE0007</NoWarn>` turns that off). Many gems read their own files by path, so the first run writes the gems to `boule/gems` in the user's local application data
  (`~/.local/share` on Linux), or to where `BOULE_GEM_DIRECTORY` says; without a writable place there, to a temporary directory at each start.
  Nothing removes old versions from there. If files are missing there, delete the directory, and the next run writes it again. The build does not notice a new
  file in a gem with `path:`, or that only the permissions of one changed; use `dotnet build --no-incremental` then. Two DLLs with different versions of one gem cannot be used in the same process. See [examples/packed_gems](../examples/packed_gems).
- While one thread runs a library's files for the first time, others that call the same library wait. So a file must not, while it
  loads, wait for a thread that calls its own library: both would wait forever, as in a static constructor in C#. When two threads
  load libraries that use each other, one of them sees the other library as far as it is defined, instead of waiting forever.
- A process can only load one Ruby DLL of each name, also with several `AssemblyLoadContext`s.
- Types say what C# may pass, and what Ruby returns is checked on every call: a `RubyException` with a `TypeError` if it is something else,
  including nil where the type has no `?`. Methods [check their types](rbs.md) for Ruby callers too, unless the project says
  `<RbsChecks>false</RbsChecks>`. Then only the generated classes do, and it is an `InvalidCastException`.
  `<RbsUncheckedGem Include="..." />` in an `ItemGroup` turns it off for one gem.
  Errors are the same as with `RubyEngine`, and all Ruby code shares the one `RubyEngine.Shared`.

| RBS | parameter | return value |
|---|---|---|
| `Integer`, `Float` | `long`, `double` | the same |
| `bool` | `bool` | the same |
| `String` | `string` or `RubyString`, see [Strings](#strings) | `string` |
| `RubyString` | `RubyString` | `RubyString` |
| `Symbol` | `string` | `string` |
| `Array[T]` | `IList<T>` | the same |
| `Hash[K, V]` | `IDictionary<K, V>` | the same |
| `DotNet::...`, see [below](#net-types-in-rbs) | the .NET type | the same |
| `T?` | `T?` | `T?` |
| `untyped` | `object?` | `RubyValue` |
| `void`, `nil` | | `void` |

Collections go by reference in both directions, see [below](#collections). In one, `untyped` is `object?`, and a `Symbol` is not
possible yet.

**The Ruby source is in the DLL, readable by anyone who has it.** `<EmbedRubySource>false</EmbedRubySource>` leaves it out.
The compiled code also runs on later versions of Boule. Only if one no longer supports it, which can happen until version 1.0 and
with a new major version, is the source compiled when the DLL loads; without source the DLL must then be built again. The same goes
for a Boule older than the one that built the DLL. A module whose methods another file takes with
`import_methods` always needs its source.

### .NET types in RBS

A type can also be the path of a .NET class, struct, enum or interface, written as in Ruby code. C# then sees exactly that type:

```ruby
DateTime = DotNet::System::DateTime

module Calendar
  #: (DateTime, ?DotNet::System::DayOfWeek) -> DateTime
  def self.next_day(date, day = date.day_of_week)
    date = date.add_days(1)
    date = date.add_days(1) until date.day_of_week == day
    date
  end
end
```

```csharp
DateTime monday = Calendar.NextDay(DateTime.Today, DayOfWeek.Monday);
```

- Types of .NET are always there, those of other projects and packages when the Ruby project references them:
  `<ProjectReference Include="../Model/Model.csproj" />` makes `DotNet::Model::Order` available.
- A constant is a short name, for a type as above or for a namespace: `Generic = DotNet::System::Collections::Generic`. A class
  or other constant of the project with the same name goes first, as in Ruby. `include DotNet::System` makes short names for Ruby code only, not for types.
- Generic types take their arguments in brackets, as deep as needed: `Generic::List[DateTime?]` is `List<DateTime?>`. RBS has no
  way to write `T[]`; that is `DotNet::System::Array[T]`, so `DotNet::System::Array[DotNet::System::Byte]` is `byte[]`.
- Objects go by reference, structs are copied, as always in .NET. Numbers, strings and `bool` are converted as in
  [Conversions](#conversions): with `DotNet::System::Int32`, C# sees an `int` and Ruby an Integer. If Ruby returns one that does not
  fit, it is a `TypeError`.
- `DotNet::System::String` is a `string` without the second overload for `RubyString`. `DotNet::System::Object` as a return type
  is `object`, where `untyped` is a `RubyValue`.
- A Ruby Array returned as `List[T]` or `Array[T]` is copied. As an interface such as `IReadOnlyList[T]`, and as plain `Array[T]`, it is
  the same Array.
- Not possible: static classes, types such as `Span<T>` that only live on the stack, types nested in generic ones, and names that
  begin with a lowercase letter.

[examples/calendar](../examples/calendar) has all of this, also with a type of a C# project.

### Checking Ruby code that uses .NET

Tools that read RBS, such as [Steep](https://github.com/soutaro/steep), need declarations of the .NET types. The build writes them
if the project says where:

```xml
<PropertyGroup>
  <NetTypesRbs>sig/net.rbs</NetTypesRbs>
</PropertyGroup>
```

```ruby
date.add_dayz(1)                    # Type `::DotNet::System::DateTime` does not have method `add_dayz`
```

- The file has the types that the project names in code or in comments, their base types, and the types that their members mention.
  Any other is `untyped` there. All of .NET would be too much for these tools. Each build writes the file again, so there is no need to
  commit it.
- Members are declared the way Ruby sees them: under both names, with Ruby's own classes for numbers, strings and `bool`, lists as Arrays
  and dictionaries as Hashes. What Ruby cannot call is missing, and so are generic methods.
- A short name needs a comment for such tools: `DateTime = DotNet::System::DateTime #: class-alias`, and `#: module-alias` for a namespace.
- Numbers and strings of .NET are other names for Ruby's classes there, so static methods such as `DotNet::System::Int32.parse` are
  reported as missing, although they work. The same goes for `String` and `Double`.
- A Ruby Array where the type says `List[T]`, an interface such as `IReadOnlyList[T]` or `DotNet::System::Array[T]`, a Hash for a `Dictionary` and a Float for
  a `Decimal` are reported too, although Boule converts them. `#: untyped` behind the value, `[1, 2] #: untyped`, stops that. Plain `Array[T]`
  and `Hash[K, V]` need nothing.
- A value whose type is the interface `IReadOnlyList[T]` or `IReadOnlyDictionary[K, V]` itself has only the methods of `Enumerable` and the
  members of the interface there. Others of Array and Hash, such as `last`, are reported as missing, although they work.
- Members that a class only has through an interface, because it implements them explicitly or the interface has the code, are declared,
  but Ruby cannot call them.
- `RubyString` is declared too; a line of your own for it is then one too many.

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
- `using DotNet::MyApp::ListExtensions` makes the extension methods of a static C# class callable in the rest of the file, or of the class
  or module it is in: `static object Second(this IList list)` becomes `list.second`. This includes Ruby's own Strings, Integers, Floats,
  Arrays and Hashes if the method is for a type that shares their storage, or for a string or number: `[1, 2].second` works for `IList` or
  `IEnumerable<int>`, but not for `int[]` or `List<int>`, which an Array is only copied to. `using` names the class, not its namespace as
  in C#. If two classes have the same method for the same type, the last `using` wins. Members of the object win, as in C#, and so do
  Ruby's own methods, so on a list `first` stays Ruby's and an extension `First` is called by that name. Generic ones work too, see
  [LINQ](#blocks-generic-methods-and-linq). What C# would find but Ruby does not: an extension with the name of a member, even if it takes
  other arguments; one for `IEnumerable<object>` or `object[]` on a list or array of another type; and one for `object`, `bool` or `char`
  on Ruby's own objects. One for `IList` is found on a [read-only list](#collections) too, but calling it is an ArgumentError, since the
  list is no `IList`.
- Interfaces are modules: `stream.is_a?(DotNet::System::IDisposable)`, `when DotNet::System::Collections::IList`. Ruby methods added to
  one reach every object that implements it. `ancestors` has them all, except those that are not public and two groups of .NET's
  own that are about types, not objects: `System.Numerics`, such as `INumber<T>`, and `IParsable<T>` and its variants. A method with the
  name of an Array method, such as `first`, on `IList` changes a `List<int>`, but not an `int[]`: there `IList` belongs to
  `System.Array`, which comes after Ruby's Array. A Ruby class that includes one does not implement it for .NET.

## Blocks, generic methods and LINQ

```ruby
using DotNet::System::Linq::Enumerable             # `using System.Linq;` in C#

orders.where { |o| o.total > 100 }.order_by { |o| o.date }.Select { |o| o.customer }
orders.to_dictionary(->(o) { o.id }) { |o| o.total }
orders.FindAll { |o| o.total > 100 }               # not only for LINQ: List<T>.FindAll
```

- A block, or a Proc, lambda or Method as an argument, becomes the delegate that the method asks for. The block is for the last parameter that is
  a delegate. A method of a [Ruby project](#ruby-projects) that is declared to return `DotNet::System::Func[Int32, Int32]` can return a
  lambda. Delegates may have up to four parameters, without `ref` or `out`; expression trees, as in Entity Framework, are not possible.
- Overloads are told apart by the number of block parameters: `where { |x, i| … }` gets the position too. Pairs of a dictionary and tuples
  come apart as in Ruby, `where { |key, value| … }`; to get the position with them, use a lambda, `->(pair, i) { … }`. Elements that are
  Arrays do not come apart by themselves, because that block asks for the position: write `where { |(a, b)| … }`.
- Ruby's truth counts where .NET asks for a `bool`. `break`, `return`, `throw` and exceptions leave the .NET method, unless it is over:
  most of LINQ runs the block only when the result is read, and then `break` is a `LocalJumpError`. `Fiber.yield` does not work in it.
  .NET code in between can get in the way: a `catch (Exception)` also stops a `break`, and what a comparison raises in `List.Sort` or
  `order_by` arrives as .NET's InvalidOperationException. A block that .NET runs on another thread, as `Parallel.For` does, cannot be left
  with `break`, `return` or `throw`.
- Ruby's own methods win as everywhere: `list.select` is Ruby's and filters, `list.Select` is LINQ's. `where`, `order_by`, `skip` and other
  names that Ruby does not have need no capital.
- Type arguments come from the objects: `where` on a `List<int>` gives an `IEnumerable<int>`. An Array counts as `long`, `string` and so
  on if all its elements do, otherwise as `object`; a wrong element that is added before the result is read raises an
  InvalidCastException. Where .NET takes any `T`, an Array is an `IList<object>` and a Hash an `IDictionary<object, object>`, so
  `JsonSerializer.serialize([1, 2])` works; Arrays inside of it are RubyValues, which .NET cannot look into. An overload for `int` goes
  before one for any `T`. What only a block returns is `object`, so `Select` gives `IEnumerable<object>`. Type arguments cannot be given:
  `OfType<T>`, `Cast<T>` and `Array.Empty<T>` raise an ArgumentError.
- What a block returns is not known when the overload is chosen, so `Sum` and `Average` with a block are ambiguous. Use Ruby's `sum`.
- LINQ compares the keys of `order_by`, `distinct_by` or `Join` the way Ruby does. Keys that the result shows, as of `GroupBy` and
  `to_dictionary`, are compared by .NET. .NET objects that are `IComparable`, such as dates, have `<=>`, also for Ruby's `sort` and `max`.

## Strings

A .NET `string` never changes, so in Ruby it is a **frozen** String. A `RubyString` is an ordinary String that both languages can
change; it is never copied on the way.

```ruby
module Logger
  #: (String, String) -> void
  def self.log(buffer, line)
    buffer << line << "\n"
  end
end
```

```csharp
RubyString buffer = "start\n";       // or new RubyString("start\n")
Logger.Log(buffer, "one");           // buffer is now "start\none\n"
buffer.Append("two");                // Ruby sees this too
Console.WriteLine(buffer);

Logger.Log("start", "one");          // RubyException, a FrozenError
```

- Ruby code that wants to change a `string` changes a copy: `+str` or `str.dup`. Reading it works as with any String, also as a key of a Hash.
- A Ruby project states only `String`. A method with such parameters gets two overloads, one with `string` and one with
  `RubyString` for all of them. A `string` among the arguments of the second one becomes a new RubyString, which is not frozen, and
  what Ruby changes in it is lost.
- **The build warns** (BOULE0003) if a method changes a parameter that may be a `string`. It only notices what the method does
  to the parameter itself, not what other methods do that it passes the String to. It says nothing about a parameter that has
  been assigned to before, that the method asks for `frozen?`, or that another RBS type of the method gives another type.
- A returned `String` is a `string`. The type `RubyString` makes it a `RubyString`, and a parameter as well: it then has no
  overload with `string`, and there is no warning for it. `Array[RubyString]` shares the strings in an Array:
  `#: (RubyString, String) -> RubyString`
- Other tools that read RBS, such as Steep, need to know that this is a String. One line in a `.rbs` file says so: `class RubyString = ::String`.
  The [generated declarations](#checking-ruby-code-that-uses-net) have it.
- `RubyString` compares by its text. `AsValue()` gives the `RubyValue`, for `Call`. Everywhere else a type can be chosen, such as
  `As<RubyString>()`, `Bind` or `IList<RubyString>`, it works like in a parameter. Where .NET asks for any `object`, it gets
  the same RubyString back if it passed one, and a `string` for all other Strings.
  New keys of a dictionary with `object` keys are always `string`s.
- C# and Visual Basic choose the overload that fits. So does F#, except where it does not know the argument's type yet or has to
  convert another argument: `List.map Greeter.Greet names`, a literal `null`, or an `int` for a `long` next to a string. Write
  `names |> List.map Greeter.Greet`, `(null: string)` and `3L`.
  With `<LangVersion>preview</LangVersion>` in F# of .NET 11 all of these work, unless the method has several RBS types.

## Collections

Lists and dictionaries are never copied behind your back: both languages work on the same object.

**A .NET list in Ruby is an Array, a dictionary is a Hash.** This is true for everything that implements `IList`, `IList<T>`,
`IDictionary` or `IDictionary<K, V>`, including one-dimensional .NET arrays. A class that has only `IReadOnlyList<T>` or
`IReadOnlyDictionary<K, V>` is a read-only Array or Hash.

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
- A class with only `IReadOnlyList<T>` or `IReadOnlyDictionary<K, V>` can be read like any Array or Hash. Methods that change it, such as
  `<<` or `sort!`, always raise `NotSupportedException`, even if there is nothing to change. `frozen?` is still false, because the
  class may change in other ways: if it has a `Clear`, an `Insert` or an indexer with a setter of its own, `list.clear`,
  `list.insert` and `list[0] = x` use that. `list.dup` is an ordinary Array. A class with both interfaces is an Array.
  Methods that read all elements use the enumerator of the class, not its indexer.
  Runnable example: [examples/readonly](../examples/readonly/Program.cs).
- `==`, `eql?` and `hash` compare the contents, so as a key of a Hash a list counts by what is in it.
- A dictionary keeps its own order and its own way of comparing keys. It has no default value: a key that is not there gives nil, even if the
  indexer of the class would raise or make up a value. `dictionary[:pen]` finds `"pen"`.
  All methods that take keys, such as `fetch`, `values_at` or `slice`, look them up this way. If the class has another indexer, `[]` uses it
  for what cannot be a key: `dictionary[0]` with a `this[int]` besides the string keys.
- A block may change the dictionary it iterates over: deleted entries do not come any more, new ones do not come either.
  If .NET code changes it during the iteration, the next step raises .NET's `InvalidOperationException`, as in a `foreach`.
- Methods written for whole collections, such as `insert` or `transform_values!`, take time proportional to the size even if they change one element.
  They then change only that element, which is what an `ObservableCollection` reports. They write when they are done, so a key that
  the block of `transform_values!` deletes from the same dictionary comes back.
- A `string` in a collection is frozen in Ruby. `list[0] << "x"` is a FrozenError, `list[0] += "x"` stores a new one.
- `to_s` shows the elements. For a type with a text form of its own, such as `JsonObject`, call `ToString`.
  That includes an exception that is a list: `"#{e}"` shows its elements, `e.message` the message.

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

## Ractors

What a [Ractor](../examples/ractors.rb) gets for an object of .NET depends on its type:

| Type | |
|---|---|
| enum, and `readonly struct` with only numbers, strings and such structs, like `Guid` or `DateTime` | the same object. It is frozen from the start, like an Integer, so it has no instance variables or singleton methods |
| another struct with only those, like `System.Drawing.Size` | a copy, or moved |
| all others: classes, and structs that refer to one or have a pointer | `Ractor::Error` |

`Ractor.make_shareable(object)` allows any object, for example a `ConcurrentDictionary`. Ruby then treats it as frozen, but .NET can still change what is in it,
and so can Ruby with its methods: with this call the program says that several threads can use the object at the same time.

## Conversions

| Ruby | .NET |
|---|---|
| Integer | any integer type it fits, `BigInteger`, `double`, `float`, `decimal` |
| Float | `double`, `float`, `decimal`; never an integer |
| String, Symbol | `string` (a copy) |
| String | `RubyString`, by reference. It also fits `char` if it has one character, and `byte[]` |
| true, false, nil | `bool`, `null` |
| Array, Hash | `IList<T>`, `IDictionary<K, V>` and their interfaces by reference; arrays, `List<T>`, `Dictionary<K, V>` as a copy |
| anything | `RubyValue`, and `object` when nothing closer fits |

In the other direction numbers, `string` and `char` (to a frozen String), `bool` and `null` are converted. All other objects, including `decimal`, enums
and collections, are passed by reference, and the same object is always the same Ruby object (value types excepted).

## Not yet

Creating generic types, type arguments for generic methods, events, `ref` and `out`, operators, inheriting from .NET classes,
keyword arguments from C#, interfaces with events, generic or `Task` methods in `Bind`, and awaiting a `Task`: a `Task` is returned as
an object and nothing waits for it. Expression trees are not possible.

In Ruby projects: exporting instance methods, keyword arguments, blocks and XML documentation, and `.rb` files inside a `.csproj`. Two builds of the same
source differ in a few identifying bytes. Projects were not tried in Visual Studio, Rider or VS Code.
