# Compatibility with ruby/spec

Part of the [status](../status.md) of Boule. Measured on 2026-12-28 with the published build on linux-x64, against Ruby 4.0.10: language and core on main 5a90433, library and command_line on main 22c186e.

ruby/spec at `b53ba1e`. An example counts if real Ruby passes it with the same harness (`test/spec/mini_mspec.rb`); files that do not load, crash or take over 15 seconds count
as failed.

| Part | Pass |
|---|---|
| language | 2692 / 2692 (100%) |
| core | 22171 / 22238 (99.7%) |
| library | 5053 / 5107 (98.9%) |
| command_line | 126 / 128 (98.4%) |

The harness skips examples that need another Ruby program, except in `command_line`. `optional` was not run.

## Core

All parts of core pass completely, except for these:

| core | Pass | |
|---|---|---|
| module | 1059 / 1060 | 99.9% |
| io | 1581 / 1584 | 99.8% |
| time | 642 / 643 | 99.8% |
| thread | 379 / 381 | 99.5% |
| proc | 179 / 180 | 99.4% |
| kernel | 2136 / 2150 | 99.3% |
| regexp | 247 / 251 | 98.4% |
| tracepoint | 77 / 79 | 97.5% |
| process | 254 / 269 | 94.4% |
| gc | 37 / 41 | 90.2% |
| objectspace | 74 / 94 | 78.7% |

The 67 examples that fail:

| Examples | About | |
|---|---|---|
| 26 | `fork`, and methods that the specs test with it, such as `Process.daemon` and `IO.popen("-")` | .NET cannot do it, see [Processes](threads-and-io.md#processes-and-signals) |
| 20 | `ObjectSpace.each_object` for ordinary objects | .NET cannot do it, see [Memory](core-classes.md#memory) |
| 6 | an alias of `eval`, `method(:eval).call`, `module_eval` through `send`, `ruby2_keywords` of a copied Proc, two labels in backtraces | details, see [language](language.md) |
| 4 | `Regexp.linear_time?` | they describe CRuby's engine and only run if `RUBY_ENGINE` is `ruby`. Boule gives the expected answers |
| 4 | `GC.config`, `GC.auto_compact` and two numbers of `GC.stat` | .NET's collector does not have them |
| 4 | `set_trace_func` (missing), and `caller`, which shows methods that CRuby hides | |
| 2 | `TracePoint#inspect` for the start and end of a thread | pass in some runs |
| 1 | leap seconds in the zone `right/UTC` | .NET has none |

## Library

These are not complete: cgi 39 / 43, etc 32 / 50 (`sysconf` and `confstr`), objectspace 21 / 38, openssl 159 / 164, rbconfig 21 / 27, rubygems 0 / 2, socket 1417 / 1419. In command_line, the two that fail
are about `--debug`, which means something else in Boule.

## To measure again

Publish as in the [README](../../README.md#build-and-run), then
`BOULE="$PWD/artifacts/dist/boule run" python3 test/spec/run.py --spec <ruby/spec> core language library`, and `--exe command_line`. Nothing else should run meanwhile, or files reach the limit of 15 seconds.

Regex fuzzing (`test/fuzz`, before the changes of 2026-12-28): 271,588 of 271,599 matches agree with Onigmo.
