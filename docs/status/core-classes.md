# Numbers, strings, time and memory

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Numbers

- `1.to_s(1)` never ends, and only SIGKILL stops it. `1.to_s(0)` is a ZeroDivisionError (both ArgumentError in CRuby)
- `Integer.sqrt(-1)` is a NoMemoryError (`Math::DomainError`), and `2.pow(3, -12)` gives 8 (-4)
- `5 & 0.5` is a TypeError with a message of .NET, and `&`, `|` and `^` do not call `coerce`
- `Complex#infinite?` is always nil, dividing a Complex by an infinite number gives NaN, and arithmetic with a Complex does not call `coerce`
- `".5".to_r` is 0, and `Rational(0) ** Rational(-1, 2)` is Infinity (ZeroDivisionError)
- `[Float::NAN].include?(Float::NAN)` is false (true, as it is the same object), and `1.between?(Float::NAN, 2)` is false (ArgumentError)
- `Random` cannot save its state (`Random#state`, `left`), and there is no `Random::Base`

## Strings, encodings and regexes

- All 103 encodings and their conversions are those of CRuby. A few things differ on purpose:
  - Some steps of a conversion copy characters unchanged, for example those to CESU-8, UTF8-MAC and the encodings of Japanese mobile phones. CRuby loses the first bytes of a character there
    if it comes in two pieces, as in `"aéa".encode("CESU-8", xml: :text)`. Boule keeps them
  - `valid_encoding?` looks at the bytes that `encode` made. CRuby takes all of them for valid
  - `Encoding.default_external` is UTF-8 whatever the locale says. `Encoding.find("locale")` follows the locale
- `inspect` of an Array or Hash answers in UTF-8 also if `Encoding.default_external` is EUC-JP, UTF-16 or the like
- File names, `ENV` and program arguments are strings of .NET, so bytes in them that are not UTF-8 are lost. `File.basename` and the like answer in UTF-8, whatever the encoding of the path
- An unknown encoding in the mode of a file (`"r:nope"`) is an ArgumentError, where CRuby warns and goes on
- With `universal_newline`, `getc` turns `"\r\r"` into two line ends. CRuby drops one, and sometimes a character after a single `"\r"`
- The String keys of a Hash are copies of their own, not the object that `-"text"` gives, and `Symbol#name` makes a new String each time. `+"text"` can give the literal itself
- Regexes: `ß` does not match `ss` where case is ignored, and a match against text in an encoding other than UTF-8 converts all of it each time
- `MatchData#deconstruct_keys` gives all names instead of those asked for, `values_at` takes no Range, and `begin`, `end` and `offset` accept an index of -1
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

- `ObjectSpace.each_object` only knows classes and modules, and `count_objects` and `_id2ref` are missing
- `GC.stat` has only the numbers that .NET's collector can give: `count`, `time`, `minor_gc_count` and `major_gc_count`. `GC.config`, `stat_heap`, `auto_compact`, `latest_gc_info`,
  `latest_compact_info`, `measure_total_time=`, the `verify_*` methods and `GC::Profiler` do not exist
