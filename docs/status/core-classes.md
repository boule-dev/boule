# Numbers, strings, time and memory

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Numbers

- An Integer has at most 2^31 bits. `1 << 2**40` is a RangeError (NoMemoryError in CRuby)
- `Random::Base` is missing
- `"0_/0+".to_r` is 0 (ZeroDivisionError)
- If the program defines another `Integer#<=>`, `(1..3).max` and `1.clamp(2, 3)` do not use it; `sort`, `max`, `min` and `minmax` of an Array do
- `[1, 0.1, 2].sum(0.0) { ... }` calls the block once for each element. CRuby has a bug there, and calls it twice for one of them
- When two values cannot be compared, the error sometimes names them the other way round
- `sample(random: nil)` and `shuffle(random: nil)` work (NoMethodError)

## Strings, encodings and regexes

- `[[:punct:]]` and `[[:word:]]` differ for a few characters of ISO-8859-1, such as `§` and `²`
- All 103 encodings and their conversions are those of CRuby. A few things differ on purpose:
  - Some steps of a conversion copy characters unchanged, for example those to CESU-8, UTF8-MAC and the encodings of Japanese mobile phones. CRuby loses the first bytes of a character there
    if it comes in two pieces, as in `"aéa".encode("CESU-8", xml: :text)`. Boule keeps them
  - `valid_encoding?` looks at the bytes that `encode` made. CRuby takes all of them for valid
  - `Encoding.default_external` is UTF-8 whatever the locale says. `Encoding.find("locale")` follows the locale
- `[Object].inspect` is in UTF-8, not US-ASCII. The encoding of the `inspect` of a Struct can differ if `Encoding.default_external` is not UTF-8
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

.NET has no slots for objects as CRuby has, and no heaps by object size. The methods that tell about them raise a NotImplementedError with the reason:

- `ObjectSpace.count_objects` and `_id2ref`
- `GC.stat_heap`, `auto_compact`, `latest_compact_info` and `verify_compaction_references`
- in `objspace`: `reachable_objects_from_root`, `dump_shapes` and the `count_*` methods

`respond_to?` says false for those that never work, unless the file has a `using`.

Different from CRuby:

- `ObjectSpace.each_object`, `memsize_of_all` and `dump_all` find all objects, but .NET lists them only for a profiler, so at the first call Boule attaches one to its own process. That takes about 30
  ms, and later calls 3 ms in a small program and 0.6 s with 2 million objects (CRuby 0.05 s). They raise a NotImplementedError if `DOTNET_EnableDiagnostics` is 0 or another profiler is attached;
  classes and modules are found without all this
- `GC.stat` has only the numbers that .NET's collector can give: `count`, `time`, `minor_gc_count`, `major_gc_count`, `total_allocated_objects` and `total_freed_objects`. The last two are guessed from the
  number of bytes, as .NET does not count objects. `GC.config` has only the `implementation`, `.NET`. `GC.latest_gc_info` and
  `verify_internal_consistency` do not exist
- A block of a method that is compiled, so from the third call on, only has the variables of the method that it uses. When the method has ended, objects in the others can be collected while the block still exists
- While `ObjectSpace.trace_object_allocations` is on, literals in a method that is compiled for the first time count as new objects
- `GC::Profiler` can miss a collection when several follow each other at once
- `ObjectSpace.memsize_of` gives the size of the .NET object, 88 bytes for a short String and 176 for an object of an ordinary class (CRuby 40 for both)
- `ObjectSpace.reachable_objects_from` a waiting Fiber lacks the local variables that no block uses
