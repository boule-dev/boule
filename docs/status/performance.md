# Performance

Part of the [status](../status.md) of Boule. Measured on 2027-01-01 (commit 58b9c89), the published build with .NET 11.0.1 on linux-x64 (cloud VM, 4 vCPUs of a 2.3 GHz Xeon), against
Ruby 4.0.10, unless a line says otherwise.

Compared with YJIT (`ruby --disable-gems --yjit`). Each benchmark repeats its work and reports the fastest round, so this is the speed after warming up. Median of three runs; above 1 Boule is faster.
Single numbers can be off by a tenth or more, because the speed of this VM varies, and other machines differ more: on another VM the mean for the language was 1.5 and `raise` with `rescue` as fast as in YJIT, mostly
because YJIT took less time there. In turns with the older commit c72fb13,
`bench/language.rb` took 0.91 times as long on average, and `bench/collections.rb` 0.97 times.

`bench/language.rb`, 20 benchmarks, geometric mean **1.82**:

| Faster | | About the same | | Slower | |
|---|---|---|---|---|---|
| mandelbrot | 10.6x | calls of different `area` methods | 0.90x | fib(30) | 0.77x |
| integer hash | 5.6x | many small objects | 0.88x | 1000! (big Integers) | 0.70x |
| nbody | 5.3x | binary trees | 0.82x | `Enumerator#next` | 0.50x |
| `break` out of `each` | 5.0x | | | ordinary code inside a Fiber | 0.49x |
| string interpolation | 3.7x | | | switching Fibers | 0.41x |
| `map`, `select`, `sum` | 3.4x | | | | |
| counting String keys | 3.3x | | | | |
| `times` with a block | 3.1x | | | | |
| sieve, appending to a String | 2.8x | | | | |

`while` and `raise` with `rescue` are 1.7 and 1.8 times faster. The times of YJIT for the two hashes and for appending to a String varied up to twofold between the runs. The benchmarks run one after the other in one process. That slows YJIT down in nbody, which takes it
68 ms here and 24 ms alone; Boule takes 13 ms.

`bench/collections.rb`, 47 benchmarks, geometric mean **1.34**; 1.36 for Strings and Arrays, 1.32 for Hashes:

- Much faster (over 2x): `length` of a UTF-8 String (61x), `Hash#sum` and `count` (8x), `find`, `each` and `map` of a Hash (3.1 to 5.3x), interpolation (3.3x), `Array#include?` (2.8x), `flatten` (2.2x)
- Much slower (under 0.6x): `split` with a String (0.43x), `Hash#min_by` and `Hash#merge` with a block (0.43x), `push` and `pop` (0.45x), looking up String keys (0.51x), `Hash#each` with one parameter (0.54x),
  sorting Integers (0.58x)

**Exceptions** (2026-12-29, commit 096d1b5): a `raise` that is rescued in the same method takes 0.3 us (YJIT 0.5), through 10 methods 0.7 us (0.9), through 50 methods 1.2 us (1.9). Once a file mentions `backtrace`, it
takes 7, 10 and 17 us, and 16 and 30 us through 10 and 50 methods if it also asks for the backtrace (YJIT 12 and 31), because then .NET walks the whole stack. Most errors of builtin methods, such as those of `Float("x")` and
`fetch`, are slower as well, because .NET throws them.

**Threads** run at the same time: on the 4 vCPUs, four that compute `fib` did between two and four times the work of one, depending on how busy the VM was. With four that fill Hashes with new Strings it was only about 1.5
times (measured on 2026-12-28), because they share the garbage collector. To start a Ractor and take its value takes about 180 us (CRuby 50), and to send it an Array of 100,000 Strings 70 ms (19), because each one is copied.

Without dynamic PGO (`DOTNET_TieredPGO=0`, one run on 2026-12-28), `fib` takes 1.5 times as long and a `times` loop 1.3 times.

## Compared with other implementations

Measured on 2026-12-29 (commit 096d1b5) on linux-arm64, a VM with 8 cores of an Apple CPU. CRuby 4.0.10, JRuby 10.1.3.1 (Ruby 4.0.9, OpenJDK 25), TruffleRuby 40.1.1
(Oracle's native build), the last two with up to 3 GB of memory. Each benchmark runs in a process of its own, and the speed is the median of the last 40% of its time.
Since then, `boule` lets .NET allocate [more between two collections](platforms.md#arm64) there, and [long parts and copies of Arrays](../architecture.md#core-classes) share their elements; both are
not in these numbers, nor are the changes of 2026-12-31, with which the 26 programs of ruby-bench took 0.88 times as long on arm64. On x64 their speed went from 0.56 to 0.70 times that of YJIT (one run of each).
Benchmarks that had not settled ran again for up to 45 s, those of ruby-bench 90 s. The numbers above are from another machine, and of the fastest round with all benchmarks in one process, so they differ.

Geometric means, YJIT = 1, higher is faster:

| Benchmarks | | CRuby without JIT | ZJIT | JRuby | TruffleRuby | Boule |
|---|---|---|---|---|---|---|
| language (`bench/language.rb`) | 20 | 0.37 | 0.58 | 0.19 | 6.45 | **1.68** |
| Strings, Arrays, Hashes (`bench/collections.rb`) | 47 | 0.77 | 0.88 | 0.83 | 3.73 | **1.57** |
| regexes (`bench/regex.rb`) | 13 | 0.98 | 0.99 | 0.89 | 3.73 | **1.61** |
| threads | 8 | 0.37 | 0.78 | 1.39 | 3.57 | **0.91** |
| programs of ruby-bench | 26 | 0.39 | 0.54 | 0.66 | 1.97 | **0.65** |
| all | 114 | 0.57 | 0.74 | 0.64 | 3.54 | **1.26** |

- The 8 with threads are `fib` and making many small objects, each with 1, 2, 4 and 8 threads (times below)
- The programs of [ruby-bench](https://github.com/ruby/ruby-bench) say most about ordinary programs. The other 88 are Boule's own small benchmarks, and Boule was often tuned with them
- 17 of the 26 programs are slower than with YJIT, most of all `protoboeuf` (0.06x), `protoboeuf-encode` and `splay` (0.18x), `hexapdf` (0.24x) and `ruby-json` (0.40x). `nqueens`, `lee` and `sudoku` are over
  twice as fast
- Single benchmarks move the means: without `utf8_length` (373x) all are 1.19. TruffleRuby removes the whole work of two language benchmarks, `break` and `raise`; without these two it is at 2.18 and Boule
  at 1.58
- The numbers of JRuby are the least certain: 16 of its benchmarks still changed when their time was over
- Those of Boule may be a little too high: of six benchmarks that had settled, three were 11 to 17% slower when they ran four times as long
- Two regex benchmarks got about 2 times slower on this machine in recent versions: `lookbehind` (0.45x) and `line_anchor` (0.66x). The first has been made much faster since

Threads that each do the same work, in ms, so a flat row means that they run at the same time:

| | `fib`, 1 thread | 2 | 4 | 8 | many small objects, 1 thread | 2 | 4 | 8 |
|---|---|---|---|---|---|---|---|---|
| CRuby without JIT | 18.3 | 36.0 | 72.5 | 146 | 23.2 | 51.5 | 94.6 | 190 |
| YJIT | 2.7 | 5.4 | 10.8 | 21.6 | 18.8 | 44.0 | 96.3 | 200 |
| ZJIT | 4.9 | 9.8 | 19.8 | 39.5 | 19.9 | 38.7 | 82.8 | 158 |
| JRuby without invokedynamic | 8.2 | 8.4 | 8.8 | 9.3 | 18.6 | 22.6 | 27.8 | 37.2 |
| TruffleRuby | 2.6 | 2.8 | 3.1 | 2.9 | 7.2 | 8.8 | 11.4 | 45.2 |
| Boule | 4.4 | 4.6 | 4.8 | 5.4 | 50.0 | 90.3 | 169 | 299 |

Threads that compute gain from every core. Threads that make many objects do not: they are slower than in CRuby, with one thread already, and the time grows with their number. JRuby is shown
with `-Xcompile.invokedynamic=false`, because with its default setting `fib` had not warmed up with one thread. Once warm, the default is faster than Boule: 4.3 ms with 4 threads.

Start-up (median of 21), and for the programs of ruby-bench the median time until a round takes at most 10% longer than after warming up, and the median of the most memory that they used:

| | `puts` of one line | warming up | memory |
|---|---|---|---|
| CRuby without JIT | 26 ms, 4 with `--disable-gems` | 0.30 s | 22 MB |
| YJIT | 25 ms | 0.35 s | 26 MB |
| ZJIT | 25 ms | 0.35 s | 27 MB |
| JRuby | 1139 ms | 1.32 s | 768 MB |
| TruffleRuby | 9 ms | 2.32 s | 1222 MB |
| Boule | 43 ms, 36 with the cache | 2.93 s | 144 MB |

Of the examples in ruby/spec that CRuby passes there, not counting those of the bundled gems, Boule passes 99.8% (30170 of 30221), TruffleRuby 97.5% and JRuby 93.5%. The program that ran them was
[written for Boule](compatibility.md), which favours it.

## Start-up

Measured on 2027-01-01 (commit 58b9c89) on the x64 VM. Whole process, median of 17:

| | without the cache | compiled files in the [cache](../../README.md#compile-cache) | ruby | ruby --disable-gems |
|---|---|---|---|---|
| `puts 1` | 65 ms | 67 ms | 42 ms | 9 ms |
| small script | 86 ms | 80 ms | 41 ms | 9 ms |
| 3,200 lines | 117 ms | 96 ms | 57 ms | 25 ms |

Code that runs for the first time is not compiled, but runs [step by step](../architecture.md#code-that-runs-step-by-step): a file or string once, a method twice, a block 100 times. So programs without the cache start much faster than before, and a string for `eval` that is new each time
takes 20 to 70 us (CRuby 4 to 7). One with a `while`, a pattern, keyword parameters or the like is still compiled, which takes 1.3 ms, and in Fibers all code is. A string that comes again in the same place is compiled once and kept, and then takes
1 to 2 us (CRuby 4). A program of less than half a second that mostly calls blocks can take up to twice as long as if all were compiled at once.

Programs as small as `puts 1` gain nothing from the cache: with it they take as long as without.

The cache is on by default, and saves files while the program goes on, so it can take several runs until all are in it. For programs that load 50 files or more from it, it also keeps a list of the files and
methods that a run used, and the next run compiles these to machine code on other threads, ahead of the program. `boule -e` and standard input are not saved.

An empty .NET program takes 20 ms (this and the number of types are from 2026-12-27). More than half of the rest is .NET loading types, about 3,000 of them for `puts 1`; how to keep that small is in [architecture.md](../architecture.md#start-up). Plain `ruby` loads
RubyGems at every start. Boule has a smaller `Gem` and only loads the rest when a program asks for it, which is part of the difference to `--disable-gems`.

What `require` adds, median of 15, with `ruby --disable-gems` in brackets: `date` 5 ms (0.1), `erb` 13 (3), `Pathname` 13 (built in), `socket` 16 (4), `prism` 18 (29), `json` 24 (2), `yaml` 29 (9), `ffi` 30, `fiddle` 36,
`ripper` 39 (5), `openssl` 42 (20), `optparse` with `uri` 47 (15), `net/http` 78 (34). `ffi` and `fiddle` were not in the Ruby that this was compared with.

The [gems that count as installed](standard-library.md) and `prism` have native code only for what `irb` uses, as all of it would take over 200 MB. `boule irb` shows its prompt after 0.6 s,
or 0.4 s with `IRB_COMPLETOR=regexp`, which completes without types (CRuby 0.2 s). `require "rss"`, which has thousands of strings for `class_eval`, takes 1.2 s (CRuby 0.2).

A new Rails app starts in 3 to 4 s, but in 7 s the first time after `boule bundle install`: [Rails](../gems.md#concurrent-ruby-and-rails).

With `dotnet boule.dll` instead of the published build, `puts 1` took 122 ms on a linux-arm64 machine where the published build took 39 ms (2026-12-27).

An error message costs more the first time, because `did_you_mean`, `error_highlight` and `syntax_suggest` are only loaded then: a program that ends with a NoMethodError takes about 0.1 s longer than an
empty one (CRuby 0.03), and one with a syntax error about 0.38 s longer (CRuby 0.07).

## Memory

.NET lets a program allocate more between two collections if the processor has a large cache, which servers often have. Boule limits that to 16 MB. On a server with a cache of 504 MB, ten larger programs need 0.45 times as much memory with it,
in about the same time on average. A Rails server needs 690 to 740 MB instead of 845 there, and the slowest of 100 requests is faster (68 instead of 110 ms), but it answers 15 to 20% fewer requests in a second. Programs that keep many
objects for a while are slower, up to 3 times. `DOTNET_GCGen0MaxBudget=0` in the environment turns the limit off. With a cache of 32 MB or less nearly nothing changes. More in [architecture.md](../architecture.md#the-size-of-the-youngest-generation).

Objects of 85 KB to 4 MB, such as long Strings, are no longer collected together with the oldest ones. Programs that make many of them are faster, but one that does little else than keep them took 1.2 to 2.5 times as long
([large objects](../architecture.md#large-objects)).

Classes, structs and methods that a program makes while it runs and no longer uses are freed. The machine code of methods from strings, as with `class_eval`, is not, as .NET cannot unload it. But a string that comes again
is only compiled once, and methods that run once or twice have none.

An object lives as long as a variable of a running method has it, as in CRuby. So large Arrays that are converted step by step, each in a variable of its own, all stay until the method ends.

## Things that were tried and rejected

- **DLR CallSite**: about 2.5x slower than an inline cache in emitted IL.
- **OS threads as fibers**: 650 ns per switch pair in isolation, against 42 ns for runtime async. End to end, Boule's switches
  cost 110 - 170 ns, about the same as CRuby.
- **Translating patterns to .NET Regex as the only engine**: cannot express recursion, `\K`, absent operators or byte offsets.
- **.NET's NonBacktracking regex mode**: .NET 11.0.1 returns wrong matches. `new Regex("_?a", RegexOptions.NonBacktracking)`
  on `"_bAcab _Ba"` gives index 9; the correct answer is 4.
- **Exceptions for `break`**: 40x slower than the sentinel.
- **Avoiding delegates for builtins**: suspected of slowing start-up; registering 1,100 takes under 2 ms.
