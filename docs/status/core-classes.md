# Numbers, strings, time and memory

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Numbers

- An Integer has at most 2^31 bits. `1 << 2**40` is a RangeError (NoMemoryError in CRuby)
- `Random::Base` is missing
- `Integer("5", nil)` is 5 (TypeError), and `"0_/0+".to_r` is 0 (ZeroDivisionError)
- `sample(random: nil)` and `shuffle(random: nil)` work (NoMethodError)

## Strings, encodings and regexes

- All 103 encodings and their conversions are those of CRuby. A few things differ on purpose:
  - Some steps of a conversion copy characters unchanged, for example those to CESU-8, UTF8-MAC and the encodings of Japanese mobile phones. CRuby loses the first bytes of a character there
    if it comes in two pieces, as in `"aéa".encode("CESU-8", xml: :text)`. Boule keeps them
  - `valid_encoding?` looks at the bytes that `encode` made. CRuby takes all of them for valid
  - `Encoding.default_external` is UTF-8 whatever the locale says. `Encoding.find("locale")` follows the locale
- `[Object].inspect` is in UTF-8, not US-ASCII. The encoding of the `inspect` of a Struct can differ if `Encoding.default_external` is not UTF-8
- A String with invalid bytes is found by `include?`, `index`, `split` and the like. CRuby never finds it
- `succ` differs for broken halves of GB18030 characters and for combining marks in old single-byte encodings
- If a program has started other threads, it is no error to change a String in the block of its own `sub!`, `gsub` or `scan`; the method goes on with the text that it had
- The String keys of a Hash are copies of their own, not the object that `-"text"` gives
- Regexes:
  - Characters that stand for several letters do not match these where case is ignored: `ß` and `ss`, `ﬆ` and `st`
  - A match against text in an encoding other than UTF-8 converts all of it each time
  - `Regexp.linear_time?` answers for Boule's engine, so for some patterns it is true where CRuby says false
  - Where CRuby has a bug, Boule can differ: `/[[^\D]]/` matches `é` there, though `/[^\D]/` does not. A loop such as `(?:a|\b){20,22}` ends there after an empty round, even before the lower limit
- `$~` and `$_`:
  - `readline` at the end of a file leaves `$_` as it was, where CRuby sets it to nil
  - If a block comes from another method (`each(&b)`), a built-in method that calls one such as `scan` for an Enumerator sets the `$~` of that method
  - `count`, `sort` and other methods without a block, and `next`, do not set `$~` when they run an Enumerator of `scan`
  - An alias of `$~` in another file only works for code compiled after it
  - `:match.to_proc.call`, `each(&:match)` and a Proc made with `method(:=~) >> …` do not set the `$~` of their caller

## Time

- No leap seconds, and nothing beyond about 2 * 10^18 years. `Date` and `DateTime` know years up to 10^15 only, beyond them there is a RangeError
- A time zone comes from the system's zone files or a POSIX rule in `TZ`; where there are neither, as on Windows, from .NET, with its names instead of abbreviations such as `EST`

## Memory

.NET cannot list the objects of a program, has no heaps by object size, and does not say where an object was made. The methods that need this raise a NotImplementedError with the reason:

- `ObjectSpace.each_object`, except for classes and modules, `count_objects` and `_id2ref`
- `GC.stat_heap`, `auto_compact`, `latest_compact_info` and `verify_compaction_references`
- in `objspace`: `dump_all`, `trace_object_allocations`, `reachable_objects_from_root`, the `count_*` methods, and `memsize_of_all` except for classes and modules

`respond_to?` says false for those that never work, unless the file has a `using`.

Different from CRuby:

- `GC.stat` has only the numbers that .NET's collector can give: `count`, `time`, `minor_gc_count` and `major_gc_count`. `GC.config` has only the `implementation`, `.NET`. `GC.latest_gc_info` and `verify_internal_consistency` do not exist
- `GC::Profiler` can miss a collection when several follow each other at once
- `ObjectSpace.memsize_of` gives the size of the .NET object, 80 bytes for a short String (CRuby 40)
- `ObjectSpace.reachable_objects_from` a waiting Fiber lacks the local variables that no block uses
