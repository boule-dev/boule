# Status

Target: Ruby **4.0.10**. The numbers are from 2026-12-28 on linux-x64: language and core from main 5a90433, the rest from main 22c186e.

| | |
|---|---|
| ruby/spec, language | 2692 / 2692 (100%) |
| ruby/spec, core | 22171 / 22238 (99.7%) |
| ruby/spec, library | 5053 / 5107 (98.9%) |
| speed after warming up, geometric mean | 1.25 times YJIT (20 benchmarks of the language), 1.26 times (47 of Strings, Arrays and Hashes) |
| start of `puts 1` | 63 ms (`ruby` 39 ms, `ruby --disable-gems` 8 ms) |

| Document | What it has |
|---|---|
| [compatibility](status/compatibility.md) | how much of ruby/spec passes, by class and library, and how to measure it |
| [language](status/language.md) | gaps: syntax, `eval` and bindings, refinements, classes and methods, backtraces and error messages, TracePoint, debugging, options of the command |
| [core-classes](status/core-classes.md) | gaps: numbers, Strings, encodings, regexes, time, memory |
| [threads-and-io](status/threads-and-io.md) | gaps: Fibers and the Fiber scheduler, threads, processes, signals, files, sockets |
| [standard-library](status/standard-library.md) | what `require` finds, and gaps of single libraries such as `openssl` |
| [platforms](status/platforms.md) | arm64, macOS, Windows |
| [performance](status/performance.md) | benchmarks, start-up, what was tried and rejected |
| [gems](gems.md) | installing gems, C extensions |
| [interop](interop.md#not-yet) | what is missing between Ruby and .NET |

## Known limits

.NET cannot do these:

- **`fork`**, and with it `Process.daemon` and `IO.popen("-")`, see [Processes](status/threads-and-io.md#processes-and-signals)
- **`ObjectSpace.each_object`** for anything but classes and modules, and the other methods that need a list of all objects, see [Memory](status/core-classes.md#memory)

And one of Boule: with a **Fiber scheduler**, a C extension that waits stops the whole thread and not only its Fiber, see [Fiber scheduler](status/threads-and-io.md#fiber-scheduler).

## Missing altogether

- `Ractor`, `Ruby::Box` and `RubyVM`. `# shareable_constant_value` freezes constants, but its error class has no constant without Ractor
- `set_trace_func`
- the libraries `continuation` and `un`

## Before the first stable release

From then on, DLLs built from Ruby must run on all later versions with the same major number ([how](architecture.md#compatibility-of-compiled-code)).

- Save DLLs with `test/compat/save.py`
- Make `EmbedRubySource` false by default, because the source is then no longer needed
- Not known: whether later versions of .NET run code compiled for the runtime-async of .NET 11
