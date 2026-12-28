# Performance

Part of the [status](../status.md) of Boule. Measured on 2026-12-28, main 22c186e, the published build with .NET 11.0.1 on linux-x64 (cloud VM, 4 vCPUs of a 2.3 GHz Xeon), against
Ruby 4.0.10, unless a line says otherwise.

Compared with YJIT (`ruby --disable-gems --yjit`). Each benchmark repeats its work and reports the fastest round, so this is the speed after warming up. Median of three runs; above 1 Boule is faster.
Single numbers can be off by a tenth or more, because the speed of this VM varies. The geometric means were 1.27 and 1.28 on main f0ee2e3, which is the same within that.

`bench/language.rb`, 20 benchmarks, geometric mean **1.25**:

| Faster | | About the same | | Slower | |
|---|---|---|---|---|---|
| mandelbrot | 10.1x | calls of different `area` methods | 0.93x | binary trees | 0.77x |
| integer hash | 5.7x | fib(30) | 0.86x | many small objects | 0.57x |
| `times` with a block | 4.0x | | | `Enumerator#next` | 0.50x |
| sieve | 3.1x | | | ordinary code inside a Fiber | 0.50x |
| `break` out of `each` | 2.6x | | | switching Fibers | 0.44x |
| nbody | 2.5x | | | 1000! (big Integers) | 0.22x |
| `map`, `select`, `sum` | 2.4x | | | `raise` and `rescue` | 0.20x |

`while`, string interpolation, String keys that are counted and appending to a String are 1.1 to 1.8 times faster.

`bench/collections.rb`, 47 benchmarks, geometric mean **1.26**; 1.16 for Strings and Arrays, 1.38 for Hashes:

- Much faster (over 2x): `length` of a UTF-8 String (61x), `Hash#count`, `find`, `each`, `fetch`, `sum`, `map` and `values` (2.1 to 8.8x), `Array#include?` (2.7x), reading Integer keys (2.2x) and Hashes with a
  default (2.4x), interpolation (2.2x)
- Much slower (under 0.6x): `pack` and `unpack` (0.29x), `push` and `pop` (0.34x), sorting Strings (0.42x) and Integers (0.44x), `Hash#min_by` (0.46x), looking up String keys (0.48x), `Hash#each` with one parameter
  (0.49x), `merge` with a block (0.58x), `split` with a regex (0.59x)
- Not in the benchmarks: `String#count` takes 7 to 9 ns for each byte (CRuby 0.2)

**Exceptions** are slow because of .NET itself. A `raise` that is rescued in the same method takes 2 us (YJIT 0.6), through 10 methods 7 us (1.4), through 50 methods 21 us (1.9). Once a program mentions `backtrace`, it
takes 9, 17 and 38 us, and 27 and 62 us through 10 and 50 methods if it also asks for the backtrace (YJIT 12 and 32).

**Threads** run at the same time (measured on main f0ee2e3): on the 4 vCPUs, four that compute `fib` take 2 to 5% longer than one, so they do almost four times the work. With four that fill Hashes with new Strings it was only about 1.5 times, because
they share the garbage collector.

Without dynamic PGO (`DOTNET_TieredPGO=0`, one run), `fib` takes 1.5 times as long and a `times` loop 1.3 times.

## Start-up

Whole process, median of 21:

| | first run | cached (`BOULE_CACHE`) | ruby | ruby --disable-gems |
|---|---|---|---|---|
| `puts 1` | 63 ms | 55 ms | 39 ms | 8 ms |
| small script | 91 ms | 70 ms | 39 ms | 8 ms |
| 3,200 lines | 208 ms | 104 ms | 55 ms | 24 ms |

An empty .NET program takes 20 ms (this and the number of types are from 2026-12-27). More than half of the rest is .NET loading types, about 3,000 of them for `puts 1`; how to keep that small is in [architecture.md](../architecture.md#start-up). Plain `ruby` loads
RubyGems at every start. Boule has a smaller `Gem` and only loads the rest when a program asks for it, which is part of the difference to `--disable-gems`.

Ruby itself was slower by 3 ms in this measurement than in the one before (main f0ee2e3), where `puts 1` took 58 ms.

What `require` adds, median of 15, with `ruby --disable-gems` in brackets: `date` 7 ms (0.3), `socket` 22 (3), `ffi` 27, `fiddle` 34, `optparse` with `uri` 47 (14), `Pathname` 49 (built in), `ripper` 51 (4), `openssl` 56 (19),
`json` 62 (2), `erb` 62 (3), `yaml` 68 (9), `net/http` 141 (31), `prism` 168 (29; without native code, which would take 62 MB more). `ffi` and `fiddle` were not in the Ruby that this was compared with.

Files that give a string to `class_eval` or `eval` cannot be compiled in advance, so `delegate`, `erb`, `fileutils`, `forwardable`, `json/common`, `net/protocol`, `pathname`, `pp`, two files of `psych` and one of `prism` are compiled at each start that
requires them. The build lists them.

On one linux-arm64 machine (4 CPUs, mean of 10, 2026-12-27), `puts 1` takes 39 ms in the published build and 122 ms with `dotnet boule.dll`.

An error message costs more the first time, because `did_you_mean`, `error_highlight` and `syntax_suggest` are only loaded then: a program that ends with a NameError takes about 25 ms longer than one that prints a line,
and one with a syntax error about 0.35 s longer (CRuby 0.08).

## Things that were tried and rejected

- **DLR CallSite**: about 2.5x slower than an inline cache in emitted IL.
- **OS threads as fibers**: 650 ns per switch pair in isolation, against 42 ns for runtime async. End to end, Boule's switches
  cost 110 - 170 ns, about the same as CRuby.
- **Translating patterns to .NET Regex as the only engine**: cannot express recursion, `\K`, absent operators or byte offsets.
- **.NET's NonBacktracking regex mode**: .NET 11.0.1 returns wrong matches. `new Regex("_?a", RegexOptions.NonBacktracking)`
  on `"_bAcab _Ba"` gives index 9; the correct answer is 4.
- **Exceptions for `break`**: 40x slower than the sentinel.
- **Avoiding delegates for builtins**: suspected of slowing start-up; registering 1,100 takes under 2 ms.
