# Compatibility with ruby/spec

Part of the [status](../status.md) of Boule. Measured on 2026-12-29 with the published build on linux-x64 (commit 2884189; `command_line` 096d1b5), against Ruby 4.0.10.

ruby/spec at `b53ba1e`. An example counts if real Ruby passes it with the same harness (`test/spec/mini_mspec.rb`); files that do not load, crash or take over 15 seconds count
as failed.

| Part | Pass |
|---|---|
| language | 2692 / 2692 (100%) |
| core | 22265 / 22302 (99.8%) |
| library | 5102 / 5112 (99.8%) |
| command_line | 126 / 128 (98.4%) |

The harness skips examples that need another Ruby program, except in `command_line`. `optional` was not run.

## Core

All parts of core pass completely, except for these:

| core | Pass | |
|---|---|---|
| io | 1581 / 1584 | 99.8% |
| time | 645 / 646 | 99.8% |
| thread | 380 / 381 | 99.7% |
| kernel | 2142 / 2150 | 99.6% |
| regexp | 247 / 251 | 98.4% |
| tracepoint | 78 / 79 | 98.7% |
| process | 256 / 271 | 94.5% |
| gc | 37 / 41 | 90.2% |

The 37 examples that fail:

| Examples | About | |
|---|---|---|
| 26 | `fork`, and methods that the specs test with it, such as `Process.wait`, `IO::Buffer.map` and `IO.popen("-")` | .NET cannot do it, see [Processes](threads-and-io.md#processes-and-signals) |
| 4 | `Regexp.linear_time?` | they describe CRuby's engine and only run if `RUBY_ENGINE` is `ruby`. Boule gives the expected answers |
| 4 | `GC.config`, `GC.auto_compact` and two numbers of `GC.stat` | .NET's collector does not have them |
| 1 | `TracePoint#inspect` for the start of a thread | passes in some runs, and so does the one for the end |
| 1 | the label of a method made by `module_function` in a backtrace | see [Backtraces](language.md#backtraces-and-error-messages) |
| 1 | leap seconds in the zone `right/UTC` | .NET has none |

## Library

Ten examples fail: six of rbconfig (21 / 27) and the two of rubygems, because Boule is not installed in the directories that CRuby has and brings no `libruby`, and two of socket (1420 / 1422) about
[non-blocking sockets](threads-and-io.md#files-io-and-sockets). Libraries that CRuby 4.0 has as gems, such as `csv` and `drb`, have no examples that run. In command_line, the two that fail are about
`--debug`, which means something else in Boule.

## To measure again

Publish as in the [README](../../README.md#build-and-run), then
`BOULE="$PWD/artifacts/dist/boule run" python3 test/spec/run.py --spec <ruby/spec> core language library`, and `--exe command_line`. Nothing else should run meanwhile, or files reach the limit of 15
seconds.

Regex fuzzing (`test/fuzz`, before the changes of 2026-12-28): 271,588 of 271,599 matches agree with Onigmo.
