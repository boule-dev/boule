# Compatibility with ruby/spec

Part of the [status](../status.md) of Boule. Measured on 2026-12-28, main f0ee2e3, the published build on linux-x64, against Ruby 4.0.10.

ruby/spec at `b53ba1e`. An example counts if real Ruby passes it with the same harness (`test/spec/mini_mspec.rb`); files that do not load, crash or take over 15 seconds count
as failed.

| Part | Pass |
|---|---|
| language | 2688 / 2692 (99.9%) |
| core | 21590 / 22238 (97.1%) |
| library | 4796 / 5107 (93.9%) |
| command_line | 125 / 128 (97.7%) |

`library` includes 224 examples for `coverage` and `objspace`, which Boule does not have. The harness skips examples that need another Ruby program, except in `command_line`.
`optional` was not run.

These parts of core pass completely: argf, binding, builtin_constants, comparable, conditionvariable, data, encoding, enumerator, filetest, marshal, math, method, queue, refinement, set, signal,
struct, systemexit, threadgroup, unboundmethod and warning. The others:

| core | Pass | |
|---|---|---|
| range | 604 / 605 | 99.8% |
| time | 641 / 643 | 99.7% |
| hash | 552 / 554 | 99.6% |
| io | 1578 / 1584 | 99.6% |
| proc | 179 / 180 | 99.4% |
| symbol | 267 / 269 | 99.3% |
| string | 3904 / 3944 | 99.0% |
| float | 258 / 261 | 98.9% |
| array | 2839 / 2884 | 98.4% |
| env | 197 / 201 | 98.0% |
| class | 48 / 49 | 98.0% |
| file | 868 / 888 | 97.7% |
| enumerable | 478 / 491 | 97.4% |
| integer | 575 / 595 | 96.6% |
| main | 26 / 27 | 96.3% |
| exception | 225 / 234 | 96.2% |
| kernel | 2066 / 2150 | 96.1% |
| module | 1017 / 1060 | 95.9% |
| rational | 153 / 160 | 95.6% |
| random | 81 / 85 | 95.3% |
| dir | 309 / 325 | 95.1% |
| thread | 357 / 381 | 93.7% |
| process | 252 / 269 | 93.7% |
| nil | 25 / 27 | 92.6% |
| sizedqueue | 25 / 27 | 92.6% |
| false | 12 / 13 | 92.3% |
| true | 12 / 13 | 92.3% |
| regexp | 231 / 251 | 92.0% |
| basicobject | 153 / 167 | 91.6% |
| numeric | 108 / 121 | 89.3% |
| complex | 123 / 138 | 89.1% |
| mutex | 28 / 32 | 87.5% |
| matchdata | 154 / 186 | 82.8% |
| fiber | 151 / 204 | 74.0% |
| objectspace | 66 / 94 | 70.2% |
| gc | 22 / 41 | 53.7% |
| tracepoint | 0 / 79 | 0.0% |

In fiber, nearly everything that fails is `transfer` and the scheduler. In dir about half is `fchdir` and `fileno`, in process it is mostly `fork`.

In library, these are not complete: cgi 39 / 43, coverage 0 / 186, etc 32 / 50, expect 0 / 6, io-wait 29 / 39, objectspace 0 / 38, openssl 159 / 164, rbconfig 21 / 27, rubygems 0 / 2, securerandom 41 / 42,
socket 1388 / 1419, stringio 690 / 694.

To measure again: publish as in the [README](../../README.md#build-and-run), then
`BOULE="$PWD/artifacts/dist/boule run" python3 test/spec/run.py --spec <ruby/spec> core language library`, and `--exe command_line`.

Regex fuzzing (`test/fuzz`, not repeated on 2026-12-28): 271,588 of 271,599 matches agree with Onigmo.
