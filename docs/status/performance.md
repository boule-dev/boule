# Performance

Part of the [status](../status.md) of Boule. Measured on 2026-12-28, main f0ee2e3, the published build with .NET 11.0.1 on linux-x64 (cloud VM, 4 vCPUs of a 2.3 GHz Xeon), against
Ruby 4.0.10, unless a line says otherwise.

Compared with YJIT (`ruby --disable-gems --yjit`). Each benchmark repeats its work and reports the fastest round, so this is the speed after warming up. Median of three runs; above 1 Boule is faster.

`bench/language.rb`, 20 benchmarks, geometric mean **1.27**:

| Faster | | About the same | | Slower | |
|---|---|---|---|---|---|
| mandelbrot | 10.0x | calls of different `area` methods | 0.94x | binary trees | 0.66x |
| `times` with a block | 3.9x | fib(30) | 0.86x | many small objects | 0.56x |
| `break` out of `each` | 3.6x | | | `Enumerator#next` | 0.54x |
| `map`, `select`, `sum` | 3.2x | | | switching Fibers | 0.51x |
| sieve | 3.1x | | | ordinary code inside a Fiber | 0.50x |
| nbody | 2.6x | | | `raise` and `rescue` | 0.22x |
| string interpolation, integer hash | 2.4x, 2.3x | | | 1000! (big Integers) | 0.18x |

`while`, String keys that are counted and appending to a String are 1.3 to 1.8 times faster.

`bench/collections.rb`, 47 benchmarks, geometric mean **1.28**; 1.25 for Strings and Arrays, 1.31 for Hashes:

- Much faster (over 2x): `length` of a UTF-8 String (61x), `Hash#count`, `find`, `each`, `sum` and `map` (2.9 to 8.5x), `Array#include?` (2.8x), Hashes with Integer keys (2.1 to 2.3x)
- Much slower (under 0.6x): `pack` and `unpack` (0.34x), `split` with a String or a regex (0.4x), looking up String keys (0.39x), `push` and `pop` (0.42x), `Hash#min_by` (0.42x), sorting Strings (0.44x),
  `merge` with a block (0.48x), `Hash#each` with one parameter (0.52x), sorting Integers (0.57x)

**Exceptions** are slow because of .NET itself. A `raise` that is rescued in the same method takes 2 us (YJIT 0.5), through 10 methods 7 us (0.9), through 50 methods 20 us (1.8). Once a program mentions `backtrace`, it
takes 9, 16 and 37 us, and 24 and 55 us through 10 and 50 methods if it also asks for the backtrace (YJIT 12 and 30).

**Threads** run at the same time: on the 4 vCPUs, four that compute `fib` take 2 to 5% longer than one, so they do almost four times the work. With four that fill Hashes with new Strings it was only about 1.5 times, because
they share the garbage collector.

Without dynamic PGO (`DOTNET_TieredPGO=0`, one run), `fib` takes 1.5 times as long and a `times` loop 1.3 times.

## Start-up

Whole process, median of 21:

| | first run | cached (`BOULE_CACHE`) | ruby | ruby --disable-gems |
|---|---|---|---|---|
| `puts 1` | 58 ms | 46 ms | 36 ms | 7 ms |
| small script | 80 ms | 58 ms | 36 ms | 7 ms |
| 3,200 lines | 193 ms | 92 ms | 53 ms | 22 ms |

An empty .NET program takes 20 ms (this and the number of types are from 2026-12-27). More than half of the rest is .NET loading types, about 3,000 of them for `puts 1`; how to keep that small is in [architecture.md](../architecture.md#start-up). Plain `ruby` loads
RubyGems at every start. Boule has a smaller `Gem` and only loads the rest when a program asks for it, which is part of the difference to `--disable-gems`.

What `require` adds, median of 15, with `ruby --disable-gems` in brackets: `date` 8 ms (0.2), `socket` 17 (3), `ffi` 23, `fiddle` 29, `openssl` 40 (17), `optparse` with `uri` 42 (13), `Pathname` 43 (built in), `ripper` 44 (4), `json` 45 (2), `erb` 50 (2),
`yaml` 57 (7), `net/http` 103 (29), `prism` 136 (25; without native code, which would take 62 MB more). `ffi` and `fiddle` were not in the Ruby that this was compared with.

Files that give a string to `class_eval` or `eval` cannot be compiled in advance, so `delegate`, `erb`, `fileutils`, `forwardable`, `json/common`, `net/protocol`, `pathname`, `pp`, two files of `psych` and one of `prism` are compiled at each start that
requires them. The build lists them.

On one linux-arm64 machine (4 CPUs, mean of 10, 2026-12-27), `puts 1` takes 39 ms in the published build and 122 ms with `dotnet boule.dll`.

## Things that were tried and rejected

- **DLR CallSite**: about 2.5x slower than an inline cache in emitted IL.
- **OS threads as fibers**: 650 ns per switch pair in isolation, against 42 ns for runtime async. End to end, Boule's switches
  cost 110 - 170 ns, about the same as CRuby.
- **Translating patterns to .NET Regex as the only engine**: cannot express recursion, `\K`, absent operators or byte offsets.
- **.NET's NonBacktracking regex mode**: .NET 11.0.1 returns wrong matches. `new Regex("_?a", RegexOptions.NonBacktracking)`
  on `"_bAcab _Ba"` gives index 9; the correct answer is 4.
- **Exceptions for `break`**: 40x slower than the sentinel.
- **Avoiding delegates for builtins**: suspected of slowing start-up; registering 1,100 takes under 2 ms.
