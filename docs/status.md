# Status

Target: Ruby **4.0.10**. The numbers are from 2026-12-28, main f0ee2e3, on linux-x64.

| | |
|---|---|
| ruby/spec, language | 2688 / 2692 (99.9%) |
| ruby/spec, core | 21590 / 22238 (97.1%) |
| ruby/spec, library | 4796 / 5107 (93.9%) |
| speed after warming up, geometric mean | 1.27 times YJIT (20 benchmarks of the language), 1.28 times (47 of Strings, Arrays and Hashes) |
| start of `puts 1` | 58 ms (`ruby` 36 ms, `ruby --disable-gems` 7 ms) |

| Document | What it has |
|---|---|
| [compatibility](status/compatibility.md) | how much of ruby/spec passes, by class and library, and how to measure it |
| [language](status/language.md) | gaps: syntax, `eval` and bindings, refinements, classes and methods, backtraces, debugging, options of the command |
| [core-classes](status/core-classes.md) | gaps: numbers, Strings, encodings, regexes, time, memory |
| [threads-and-io](status/threads-and-io.md) | gaps: Fibers, threads, processes, signals, files, sockets |
| [standard-library](status/standard-library.md) | what `require` finds, and gaps of single libraries such as `openssl` |
| [platforms](status/platforms.md) | arm64, macOS, Windows |
| [performance](status/performance.md) | benchmarks, start-up, what was tried and rejected |
| [gems](gems.md) | installing gems, C extensions |
| [interop](interop.md#not-yet) | what is missing between Ruby and .NET |

## Missing altogether

- `Ractor`, `Ruby::Box`, `RubyVM` and `TracePoint`. `# shareable_constant_value` freezes constants, but its error class has no constant without Ractor
- `Fiber#transfer` and the Fiber scheduler (`Fiber.set_scheduler`, `Fiber.schedule`)
- `fork`, see [Processes](status/threads-and-io.md#processes-and-signals)
- `trace_var`, `untrace_var`, `set_trace_func`, `syscall`, `Regexp.timeout`, `Regexp.linear_time?`, `String#crypt`, and `p` and `P` in `pack` and `unpack`

## Before the first stable release

From then on, DLLs built from Ruby must run on all later versions with the same major number ([how](architecture.md#compatibility-of-compiled-code)).

- Save DLLs with `test/compat/save.py`
- Make `EmbedRubySource` false by default, because the source is then no longer needed
- Not known: whether later versions of .NET run code compiled for the runtime-async of .NET 11
