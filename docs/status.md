# Status

Target: Ruby **4.0.10**. The numbers are from linux-x64, 2027-01-01 (commit 58b9c89), unless a line says otherwise.

| | |
|---|---|
| ruby/spec, language | 2692 / 2692 (100%) |
| ruby/spec, core | 22265 / 22302 (99.8%) |
| ruby/spec, library | 5102 / 5112 (99.8%) |
| ruby/spec, C API | 1618 / 1639 (98.7%) as machine code, 1593 (97.2%) as IL |
| speed after warming up, geometric mean | 1.82 times YJIT (20 benchmarks of the language), 1.34 times (47 of Strings, Arrays and Hashes). On another VM the first was 1.5, mostly because YJIT took less time there |
| the same on linux-arm64, 2026-12-29 (commit 096d1b5) | 1.68 times YJIT (language), but 0.65 times for the 26 programs of ruby-bench; 1.26 times over all 114 benchmarks, [with JRuby and TruffleRuby](status/performance.md#compared-with-other-implementations) |
| start of `puts 1` | 65 ms (`ruby` 42 ms, `ruby --disable-gems` 9 ms) |

| Document | What it has |
|---|---|
| [compatibility](status/compatibility.md) | how much of ruby/spec passes, by class and library, and how to measure it |
| [language](status/language.md) | gaps: syntax, `eval` and bindings, refinements, classes and methods, backtraces and error messages, TracePoint and `set_trace_func`, debugging, options of the command |
| [core-classes](status/core-classes.md) | gaps: numbers, Strings, encodings, regexes, time, memory |
| [threads-and-io](status/threads-and-io.md) | gaps: Fibers and the Fiber scheduler, threads, Ractors, processes, signals, files, sockets |
| [standard-library](status/standard-library.md) | what `require` finds, and gaps of single libraries such as `openssl` |
| [platforms](status/platforms.md) | what was tested where, arm64, Alpine Linux, macOS, Windows |
| [performance](status/performance.md) | benchmarks, other implementations of Ruby, start-up, what was tried and rejected |
| [gems](gems.md) | installing gems, C extensions |
| [interop](interop.md#not-yet) | what is missing between Ruby and .NET |

## Known limits

.NET cannot do these:

- **`fork`**, and with it `IO.popen("-")`. `Process.daemon` works for programs that are started with `--allow-daemon`, see [Processes](status/threads-and-io.md#processes-and-signals)
- **What CRuby tells about its heap**: `ObjectSpace.count_objects`, `GC.stat_heap`, compaction and the like, see [Memory](status/core-classes.md#memory)
- **Stop a long call of .NET or C code** from another thread, see [Threads](status/threads-and-io.md#threads)

And one that was chosen: a **Ractor** may use constants and global variables that can change, which CRuby refuses, see [Ractors](status/threads-and-io.md#ractors).

## Missing altogether

- `Ruby::Box`
- `RubyVM`, on purpose: gems take a Ruby that has it for CRuby. [What Rails and `power_assert` need of it](gems.md#while-a-program-runs) works without
- the library `continuation`

## Before the first stable release

From then on, DLLs built from Ruby must run on all later versions with the same major number ([how](architecture.md#compatibility-of-compiled-code)).

- Save DLLs with `test/compat/save.py`
- Make `EmbedRubySource` false by default, because the source is then no longer needed
- Not known: whether later versions of .NET run code compiled for the runtime-async of .NET 11
