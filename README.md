<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/logo-dark.svg">
    <img alt="Boule" src="assets/logo.svg" width="420">
  </picture>
</h1>

**Ruby 4 for .NET.** Boule compiles Ruby to .NET IL and runs it on the CLR. The website is [boule.dev](https://boule.dev).

> [!IMPORTANT]
> **This is a preview.** Until version 1.0 the .NET API can change, and DLLs made from Ruby may have to be built again for a later version.

> A *boule* is the single crystal of synthetic ruby grown by the Verneuil process: chemically real ruby, made another way.
> That is also why the compiler is called **Verneuil**. The regex engine is **Loupe**, after the magnifier used to inspect gems.

It runs real programs and passes all of ruby/spec's `language` examples and 99.8% of those for the core classes.
[docs/status.md](docs/status.md) says what is missing.

## Install

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). For Linux, macOS and Windows, x64 and arm64.

```sh
dotnet tool install --global Boule.Cli --prerelease
boule -e 'puts RUBY_DESCRIPTION'
boule app.rb                            # takes the options of CRuby's `ruby`
boule irb                               # an interactive Ruby
boule gem install sinatra               # and all else that `gem` and `bundle` do
```

To use Ruby in a .NET program:

```sh
dotnet add package Boule --prerelease
```

To start a Ruby project:

```sh
dotnet new install Boule.Templates
dotnet new boule-console -o Hello       # a program: dotnet run --project Hello -- Ada
dotnet new boule-classlib -o Greeter    # a library for C#, F# and Visual Basic
```

Such projects (`.rbproj`) use the package `Boule.Sdk`, see [docs/interop.md](docs/interop.md#ruby-projects).

### Good to know first

- **Rails** 8.1 works, but starts in about 4 s where CRuby needs one, and the first start takes twice as long. More in [docs/gems.md](docs/gems.md#concurrent-ruby-and-rails).
- **There is no `fork`**: .NET does not allow it. Use `spawn` or `Thread`; servers such as Puma run with threads instead of workers.
- **Gems with C code** are compiled when they are installed, on Linux, macOS with Apple silicon and Windows with x64, and not all of them work: [docs/gems.md](docs/gems.md#c-extensions).
- **Windows** on arm64 and Macs with an Intel CPU are tested with a few programs only: [docs/status/platforms.md](docs/status/platforms.md).
- **Alpine Linux** needs the packages `libstdc++` and, for time zones, `tzdata`.

[docs/status.md](docs/status.md) has the rest.

## Build and run

Needs the .NET 11 SDK, a C compiler, curl and, for the first build, a network. For the gem `rbs`, which `typeprof` and the completion of `irb` use, also clang and `make` on Linux
([details](docs/gems.md#c-extensions)); without them there is a warning, and all else works. Works on Linux and macOS, x64 and arm64. The build for
Windows is made there, too: see the end of this section.

```sh
eng/build-prism.sh                      # the Ruby parser, once
eng/build-rbs.sh                        # the parser of RBS types, once
dotnet build Boule.slnx -c Release      # downloads the gems of the standard library, once, into artifacts/gems/cache

alias boule="dotnet $PWD/src/Boule.Cli/bin/Release/net11.0/boule.dll"
boule app.rb                            # takes the options of CRuby's `ruby`: -e, -r, -I, -n, -w...; boule -h shows them
boule -r json -e 'puts JSON.generate([1, nil])'
boule -ne 'print if /error/' app.log
boule build app.rb -o app.dll && boule app.dll
boule --debug app.rb                    # unoptimised, with symbols for a .NET debugger
```

`boule run app.rb` is the same as `boule app.rb`, and also runs a file with the name of a command, such as `build`.

Boule comes with CRuby's RubyGems and Bundler to install gems, so no CRuby is needed:

```sh
boule gem install sinatra               # everything that CRuby's `gem` and `bundle` do
boule bundle install
boule bundle exec rake
```

`csv`, `irb`, `rake`, `minitest` and most others that CRuby installs with itself are there already ([docs/gems.md](docs/gems.md#installing)).
`require "bundler/setup"` or just `require` then finds them, also gems that an installed CRuby has. Gems go to `~/.local/share/gem/boule`, and their programs
to `bin` in the directory that `boule gem env home` prints. These programs need `boule` in `PATH`. To type `gem` and `bundle` alone, put the directory `rubygems/bin` next to Boule into `PATH`.

The C files of gems are compiled to .NET code if `clang` (up to version 22) and `make` are installed (for `nokogiri` also `xz`), on Linux with glibc 2.38 or newer and
the `libstdc++` of GCC 13.2 or newer (Ubuntu 24.04, Debian 13), on Alpine Linux, or on macOS with Apple silicon. On Windows, `make` of MSYS2 is enough for these. If something is missing, `boule gem install` says how to get it. The first time, Boule downloads the rest of the compiler,
35 to 75 MB, to `~/.local/share/boule`. Boule has 95% of [CRuby's C API](docs/c-api.md): most gems with C files work, such as `racc`, `bcrypt`, `msgpack` and `nokogiri`. The others are installed without their
C extension, with a warning; many have Ruby code to use instead. See [examples/c_extension.rb](examples/c_extension.rb).
Gems with C++ or Rust, or with libraries or file numbers of the system, such as `snappy` and `nio4r`, are compiled to machine code by the system's own compiler (`cc`, `c++`, `cargo`; on Windows gcc of MSYS2, and not for Rust): [examples/cpp_extension.rb](examples/cpp_extension.rb).
See [examples/gems](examples/gems), [examples/installing_gems.rb](examples/installing_gems.rb) and [docs/gems.md](docs/gems.md) for the limits.

A self-contained build with ahead-of-time compiled runtime and prelude, which starts much faster:

```sh
dotnet publish src/Boule.Cli -c Release -r linux-x64 --self-contained -o artifacts/dist      # or linux-arm64, osx-arm64, osx-x64: that of the machine
artifacts/dist/boule run app.rb
(cd examples/convert && ../../artifacts/dist/boule build && out/convert 10 km mi)      # makes a program that needs neither Boule nor .NET, see docs/interop.md
```

Either machine can also publish for the other, given a C cross compiler such as `gcc-aarch64-linux-gnu` for the two parsers and the program that starts Boule:

```sh
eng/build-prism.sh linux-arm64 && eng/build-rbs.sh linux-arm64       # CC names the compiler if it is not aarch64-linux-gnu-gcc
dotnet publish src/Boule.Cli -c Release -r linux-arm64 --self-contained -o artifacts/dist-arm64
```

For macOS that compiler can be Zig: `CC="zig cc -target aarch64-macos" eng/build-prism.sh osx-arm64`, the same with `eng/build-rbs.sh`, then publish with `-r osx-arm64`.
For Alpine Linux it is `CC="zig cc -target aarch64-linux-musl -dynamic"` with `linux-musl-arm64`, or `x86_64-linux-musl` with `linux-musl-x64`.
For Windows it is `CC="zig cc -target x86_64-windows-gnu"` with `win-x64`, or `aarch64-windows-gnu` with `win-arm64`. The program is then `boule.exe`.

Each platform needs a directory of its own. On arm64 the start is only faster if the CPU has the LSE instructions, see
[docs/status/platforms.md](docs/status/platforms.md#arm64).

## Ruby and .NET together

```csharp
using Boule;

var ruby = RubyEngine.Shared;
ruby.Eval("def greet(name) = \"Hello, #{name}\"");
string s = ruby.Call<string>("greet", "Ada");
```

```ruby
builder = DotNet::System::Text::StringBuilder.new
puts builder.append("Hello").append("!").to_s
```

A Ruby project (`.rbproj`) builds into a DLL or into [a program](docs/interop.md#programs). C# and F# projects reference it like any other project and see typed methods:

```ruby
module Greeter
  #: (String) -> String
  def self.greet(name) = "Hello, #{name}"
end
```

```csharp
string s = Greeter.Greet("Ada");
```

Methods check such types whenever they are called, also from Ruby; see [docs/rbs.md](docs/rbs.md).

See [docs/interop.md](docs/interop.md) and [examples](examples).

## Layout

| Path | What |
|---|---|
| `src/Boule.Verneuil` | the compiler: Prism AST to IL |
| `src/Boule.Runtime` | object model, method dispatch, fibers, core classes, and `prelude.rb` (the core methods written in Ruby) |
| `src/Boule.StandardLibrary` | the standard library: what a program has to `require` |
| `src/Boule.Loupe` | Onigmo-compatible regex engine, with System.Text.RegularExpressions as an optional second engine |
| `src/Boule.Hosting` | `RubyEngine`, for running Ruby inside a .NET program |
| `src/Boule.Build` | builds Ruby projects into DLLs for C# and F#: RBS types, public classes |
| `src/Boule.CApi` | CRuby's C API, for the C extensions of gems, which `boule gem install` compiles to IL or machine code |
| `src/Boule.Sdk` | the MSBuild SDK behind `.rbproj` |
| `src/Boule.Cli` | the `boule` command |
| `test` | differential tests, regex fuzzing and the ruby/spec runner, all judged by a reference Ruby; `test/hosting` covers .NET interop, `test/library` Ruby projects, `test/compat` old DLLs, `test/cache` the compile cache, `test/examples` the examples, `test/console` programs in a terminal, `test/ffi` calls to C, `test/capi` the C API and the lifetime of objects that C extensions use, `test/backtrace` backtraces of hot code |
| `bench` | benchmarks |

## Test

The tests compare against a real Ruby 4.0. Point `RUBY` at one:

```sh
export RUBY="/path/to/ruby-4.0 --disable-gems"
python3 test/differential/run.py
python3 test/fuzz/run.py
python3 test/spec/run.py --spec /path/to/ruby/spec language      # --exe command_line for the options of the command
python3 test/console/run.py                       # io/console, in a terminal of its own
python3 test/cli/run.py                           # options of the command, RUBYOPT
python3 test/cli/daemon.py                        # Process.daemon with --allow-daemon: signals, terminals, pipes
python3 test/gems/run.py                          # boule gem and boule bundle, without a network; with BOULE_C_COMPILER, gems with C files, too
python3 test/debug_gem/run.py                     # sessions with the gem debug, which the reference Ruby has to have
python3 test/gems/list.py                         # how the build unpacks the gems of the standard library
```

Code that runs for the first time is not compiled, see "Code that runs step by step" in [architecture.md](docs/architecture.md). So most of what these run does not test the compiler: run the
differential tests and ruby/spec again with `BOULE_STEPS=0`, which compiles everything.

On GitHub, [tests.yml](.github/workflows/tests.yml) runs the differential tests and `test/hosting` for each pull request.

New differential snippets go in a file for their subject in `test/differential/cases/`, such as `range.txt`, not at the end of `cases.txt`.

.NET interop has its own tests, which need no reference Ruby:

```sh
dotnet test test/hosting -c Release
dotnet test test/library -c Release
dotnet test test/capi -c Release
python3 test/capi/extension/run.py                # C API against CRuby; needs RUBY, clang and Rilica, see the start of the file
python3 test/capi/specs.py --spec /path/to/ruby/spec    # ruby/spec's examples of the C API, which test/spec/run.py does not run; the same requirements
python3 tools/generate-native-api.py --check      # whether that was run after the last change to the C API
BOULE_C_COMPILER=artifacts/c-compiler/files python3 test/capi/signatures.py    # the types of the C API's functions against CRuby's headers
python3 test/cli/build.py                          # programs that `boule build` makes of a .rbproj; needs artifacts/dist
python3 test/examples/run.py                      # runs examples/ and compares the output
eng/pack.sh && python3 test/library/packages.py    # the NuGet packages, built locally. For all platforms: eng/build-native.sh && eng/pack.sh all
eng/pack-command.sh                               # the command as a package for `dotnet tool install`, which packages.py then tests, too
python3 test/library/packages_smoke.py             # a small test of the packages, also of `dotnet new`, that runs on Windows, too
# .github/workflows/packages.yml does these four for all platforms on GitHub. It can publish them to nuget.org, but only if it is told the version
python3 test/ffi/run.py                           # calls C libraries; --spec also runs the specs of the ffi gem
python3 test/compat/run.py                        # DLLs that earlier versions of Boule made
python3 test/cache/run.py                         # the compile cache
python3 test/backtrace/run.py                     # backtraces of hot code; a number adds that many random programs
python3 test/library/steep.py                      # RBS of .NET types; needs "gem install steep"
```

Set `BOULE="artifacts/dist/boule run"` to test the published build instead.

## Environment variables

| Variable | Effect |
|---|---|
| `RUBYLIB=<dir>:<dir>` | directories for `$LOAD_PATH`, after those of `-I` |
| `RUBYOPT=<options>` | options such as `-w` and `-rset`, for every program |
| `RUBYPATH=<dir>:<dir>` | where `boule -S` looks first |
| `BOULE_CACHE=<dir>`, `BOULE_CACHE=off` | keep compiled files in `<dir>`, if it exists, instead of `~/.cache/boule` ([below](#compile-cache)), or nowhere. Use a directory only you can write to: cached DLLs are executed |
| `BOULE_REGEX_ENGINE` | `onig` (default), `auto` (use .NET's engine where semantics match), `nb` (.NET NonBacktracking; see the known .NET bug in docs) |
| `BOULE_REGEX_TIER=<n>` | compile a regex to IL after `n` searches (default 200) |
| `BOULE_EAGER=1` | compile all methods up front |
| `BOULE_LOOPS=0` | call the blocks of `each`, `map` and the like instead of making loops of them, for comparing |
| `BOULE_YIELD=0` | call the program's own methods with a `yield` instead of making them part of their callers, for comparing |
| `BOULE_TYPES=0` | keep all local variables of loops as ordinary values instead of plain numbers, for comparing |
| `BOULE_PIECES=1` | divide the code that Fibers run into as many .NET methods as possible, for tests |
| `BOULE_TIME=1`, `BOULE_TRACE=1` | print start-up timings, .NET stack traces |

## Compile cache

Programs that run for more than half a second, or have a loop that runs often, keep their compiled files, so that the next start is faster. They are in `~/.cache/boule`, on macOS in
`~/Library/Caches/boule`, or on both in `$XDG_CACHE_HOME/boule` if that is set, and on Windows in `%LOCALAPPDATA%\boule\cache`. You can delete the directory at any time. Saving happens beside the
program and ends with it, so a large program can need a few runs until all is saved. With `BOULE_CACHE=<dir>` the first run saves everything, which suits an image for a container.

`boule gem install` and `boule bundle install` compile the files of the gems that they install, on all processors, so the first run of a large program does not have to. `BOULE_CACHE=off` avoids that, too. In an image for a
container where another user runs the program, set `BOULE_CACHE=<dir>` for both, or `off` for the installation: otherwise the files stay unused in the home directory of the first user.

## Debug

The gem [`debug`](https://github.com/ruby/debug) comes with Boule and works as in CRuby, with `rdbg`, `debugger` or `binding.break`, breakpoints, `step`, `next` and `finish`:

```sh
boule -S rdbg app.rb                      # stops at the first line; `help` lists the commands
```

The [VS Code extension for it](https://github.com/ruby/vscode-rdbg) needs to know that Boule runs the program:

```json
{
  "type": "rdbg",
  "request": "launch",
  "name": "Ruby (Boule)",
  "command": "boule",
  "script": "${file}",
  "useBundler": false
}
```

Or write `debugger` into your program where it should stop, and `require "debug"` at its top. A program that does neither is as fast as before. While the gem is loaded, your program is slower.
What is different is in [docs/gems.md](docs/gems.md#debug). `pry` works, too.

For programs that mix Ruby and C#, any .NET debugger can set breakpoints in `.rb` files, step, inspect values and stop at uncaught errors, also inside Fibers.
Use a published build and `run --debug`. For VS Code with a debugger of type `coreclr`:

```json
{
  "type": "coreclr",
  "request": "launch",
  "name": "Ruby (Boule)",
  "program": "/path/to/artifacts/dist/boule",
  "args": ["run", "--debug", "${file}"],
  "cwd": "${workspaceFolder}"
}
```

In watches and conditions, a Ruby value's `Inspect` gives its Ruby form: `price.Inspect == "25"`.
`test/debugger/run.py` runs this against [netcoredbg](https://github.com/Samsung/netcoredbg); the VS Code setup itself is untested.

## Contributing

Bug reports are welcome, above all programs that behave differently in CRuby 4.0. [CONTRIBUTING.md](CONTRIBUTING.md) says how to build, test and propose changes.
Please report security problems [in private](SECURITY.md).

## License

[MIT](LICENSE). See also [third-party notices](THIRD-PARTY-NOTICES.md).
