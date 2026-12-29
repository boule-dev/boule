# Performance

Part of the [status](../status.md) of Boule. Measured on 2026-12-29 (commit 096d1b5), the published build with .NET 11.0.1 on linux-x64 (cloud VM, 4 vCPUs of a 2.3 GHz Xeon), against
Ruby 4.0.10, unless a line says otherwise.

Compared with YJIT (`ruby --disable-gems --yjit`). Each benchmark repeats its work and reports the fastest round, so this is the speed after warming up. Median of three runs; above 1 Boule is faster.
Single numbers can be off by a tenth or more, because the speed of this VM varies.

`bench/language.rb`, 20 benchmarks, geometric mean **1.47**:

| Faster | | About the same | | Slower | |
|---|---|---|---|---|---|
| mandelbrot | 10.2x | calls of different `area` methods | 0.92x | fib(30) | 0.79x |
| nbody | 5.0x | | | binary trees | 0.75x |
| `break` out of `each` | 3.5x | | | 1000! (big Integers) | 0.59x |
| `times` with a block | 3.4x | | | many small objects | 0.57x |
| sieve | 2.8x | | | `Enumerator#next` | 0.51x |
| integer hash | 2.4x | | | ordinary code inside a Fiber | 0.50x |
| `map`, `select`, `sum` | 2.4x | | | switching Fibers | 0.43x |
| string interpolation | 2.1x | | | | |

`while`, String keys that are counted, `raise` with `rescue`, and appending to a String are 1.3 to 1.7 times faster. The benchmarks run one after the other in one process. That slows YJIT down in nbody, which takes it
68 ms here and 24 ms alone; Boule takes 14 ms.

`bench/collections.rb`, 47 benchmarks, geometric mean **1.45**; 1.25 for Strings and Arrays, 1.68 for Hashes:

- Much faster (over 2x): `length` of a UTF-8 String (61x), `Hash#count`, `find`, `each`, `sum`, `values`, `map` and `group_by` (2.5 to 14x), `Array#include?` (2.7x), interpolation (2.2x), reading Integer keys (2.2x)
- Much slower (under 0.6x): `split` with a String (0.35x) and with a regex (0.48x), sorting Strings (0.42x) and Integers (0.54x), `push` and `pop` (0.43x), looking up String keys (0.53x), `Hash#each` with one parameter
  (0.53x)

**Exceptions**: a `raise` that is rescued in the same method takes 0.3 us (YJIT 0.5), through 10 methods 0.7 us (0.9), through 50 methods 1.2 us (1.9). Once a file mentions `backtrace`, it
takes 7, 10 and 17 us, and 16 and 30 us through 10 and 50 methods if it also asks for the backtrace (YJIT 12 and 31), because then .NET walks the whole stack. Most errors of builtin methods, such as those of `Float("x")` and
`fetch`, are slower as well, because .NET throws them.

**Threads** run at the same time: on the 4 vCPUs, four that compute `fib` did between two and four times the work of one, depending on how busy the VM was. With four that fill Hashes with new Strings it was only about 1.5
times (measured on 2026-12-28), because they share the garbage collector. To start a Ractor and take its value takes about 180 us (CRuby 50), and to send it an Array of 100,000 Strings 70 ms (19), because each one is copied.

Without dynamic PGO (`DOTNET_TieredPGO=0`, one run on 2026-12-28), `fib` takes 1.5 times as long and a `times` loop 1.3 times.

## Start-up

Whole process, median of 21:

| | without the cache | compiled files in the [cache](../../README.md#compile-cache) | ruby | ruby --disable-gems |
|---|---|---|---|---|
| `puts 1` | 67 ms | 57 ms | 39 ms | 8 ms |
| small script | 97 ms | 73 ms | 39 ms | 8 ms |
| 3,200 lines | 223 ms | 108 ms | 56 ms | 24 ms |

The cache is on by default, and saves files while the program goes on, so it can take several runs until all are in it. `boule -e` and standard input are not saved.

An empty .NET program takes 20 ms (this and the number of types are from 2026-12-27). More than half of the rest is .NET loading types, about 3,000 of them for `puts 1`; how to keep that small is in [architecture.md](../architecture.md#start-up). Plain `ruby` loads
RubyGems at every start. Boule has a smaller `Gem` and only loads the rest when a program asks for it, which is part of the difference to `--disable-gems`.

What `require` adds, median of 15, with `ruby --disable-gems` in brackets: `date` 11 ms (0.1), `socket` 17 (3), `erb` 18 (2), `ffi` 31, `fiddle` 36, `openssl` 44 (18), `ripper` 44 (4), `optparse` with `uri` 48 (14),
`Pathname` 52 (built in), `json` 67 (2), `yaml` 77 (8), `net/http` 136 (32), `prism` 162 (28; without native code, which would take 62 MB more). `ffi` and `fiddle` were not in the Ruby that this was compared with.

Files that give a string to `class_eval` or `eval` cannot be compiled in advance, so `delegate`, `erb`, `fileutils`, `forwardable`, `json/common`, `net/protocol`, `pathname`, `pp`, two files of `psych` and one of `prism` are compiled at each start that
requires them. The build lists them.

On one linux-arm64 machine (4 CPUs, mean of 10, 2026-12-27), `puts 1` takes 39 ms in the published build and 122 ms with `dotnet boule.dll`.

An error message costs more the first time, because `did_you_mean`, `error_highlight` and `syntax_suggest` are only loaded then: a program that ends with a NoMethodError takes about 0.1 s longer than an
empty one (CRuby 0.03), and one with a syntax error about 0.38 s longer (CRuby 0.07).

## Things that were tried and rejected

- **DLR CallSite**: about 2.5x slower than an inline cache in emitted IL.
- **OS threads as fibers**: 650 ns per switch pair in isolation, against 42 ns for runtime async. End to end, Boule's switches
  cost 110 - 170 ns, about the same as CRuby.
- **Translating patterns to .NET Regex as the only engine**: cannot express recursion, `\K`, absent operators or byte offsets.
- **.NET's NonBacktracking regex mode**: .NET 11.0.1 returns wrong matches. `new Regex("_?a", RegexOptions.NonBacktracking)`
  on `"_bAcab _Ba"` gives index 9; the correct answer is 4.
- **Exceptions for `break`**: 40x slower than the sentinel.
- **Avoiding delegates for builtins**: suspected of slowing start-up; registering 1,100 takes under 2 ms.
