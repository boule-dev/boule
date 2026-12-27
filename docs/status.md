# Status

Target: Ruby **4.0.10**. Measured on linux-x64 (4 vCPU cloud VM), .NET 11.0.1, against the official Ruby 4.0.10 build.

## Compatibility

ruby/spec at `b53ba1e`, run with `test/spec/mini_mspec.rb`. The denominator is what real Ruby passes with the same harness.

| Area | Pass |
|---|---|
| language | 2687 / 2692 (99.8%) |
| **core/hash** | 552 / 554 (99.6%) |
| **core/struct** | 168 / 168 (100%) |
| **core/array** | 2836 / 2884 (98.3%) |
| **core/string** | 3900 / 3944 (98.9%) |
| **core/encoding**, **core/symbol** | 636 / 636 (100%), 267 / 269 (99.3%) |
| **core/time** | 627 / 643 (97.5%) |
| **core/env**, **core/dir** | 97.5%, 94.2% |
| **library/stringio** | 682 / 694 (98.3%) |
| **library/stringscanner** | 162 / 162 (100%) |
| **library/date**, **datetime**, **time** | 529 / 529 (100%) |
| **library/bigdecimal** | 337 / 337 (100%) |
| **library/zlib**, **library/open3** | 148 / 148, 10 / 10 (100%) |
| **library/ripper** | 2 / 2 (100%) |
| **library/logger**, **openstruct**, **timeout**, **tmpdir**, **pp**, **tempfile** | 100%, but tempfile 43 / 45 |
| **core/marshal** | 504 / 504 (100%) |
| **core/set**, **core/data**, **core/math** | 100%, 98.9%, 100% |
| **core/enumerable** | 473 / 491 (96.3%) |
| core/regexp, core/rational, core/integer | 89% - 94% |
| **core/float** | 256 / 261 (98.1%) |
| core/kernel, core/module, core/complex, core/comparable, core/matchdata, core/exception | 62% - 93% |
| **core/argf** | 109 / 109 (100%) |
| **core/range** | 604 / 605 (99.8%) |
| core/numeric, core/objectspace, core/gc | 89.3%, 70.2%, 53.7% |
| **core/process**, **core/signal** | 252 / 269 (93.7%), 47 / 47 |
| **core/enumerator** | 414 / 414 (100%) |
| **core/method**, **core/unboundmethod**, **core/proc** | 174 / 175, 85 / 85, 174 / 180 |
| **core/file** | 861 / 888 (97.0%) |
| **core/io** | 1577 / 1584 (99.6%) |
| core/fiber | 151 / 204 (74.0%), most of the rest is `transfer` and the scheduler |
| **core/thread**, core/mutex, core/queue, core/sizedqueue, core/conditionvariable, core/threadgroup | 452 / 482 (93.8%) |
| all selected areas | 16989 / 17640 (96.3%) |

The selected areas are language and array, basicobject, class, comparable, enumerable, enumerator, exception, false, fiber,
float, hash, integer, kernel, matchdata, method, module, nil, proc, range, regexp, string, struct, symbol and true under core.
The other areas in the table are not among them.
The rest of `library` and `optional` were never run as a whole. `command_line`, with `--exe`: 124 of 128.

Regex fuzzing: 271,588 of 271,599 matches agree with Onigmo.

## Known gaps

- Parts of Kernel, Module and Exception; Ractor; Ruby::Box
- `Process.setproctitle` changes nothing that `ps` shows
- `Signal.trap` with a string of code sees the variables of the main program only if that mentions `TOPLEVEL_BINDING`. `trap("CHLD", "IGNORE")`
  runs no handler, but does not tell the system to forget processes that ended. SIGTERM ends a program also if it was ignored when the
  program started, because .NET's own handler has already taken its place.
  While `$stdout` waits because nobody reads from its pipe, no signal is handled
- `ObjectSpace.each_object` only knows classes and modules, and `count_objects` is missing. `GC.stat` has only the numbers that .NET's collector can
  give, `GC.config` does not exist
- `const_source_location` of a constant that `autoload` has not loaded yet is `[]`
- Rational and Complex have literals, conversions and arithmetic; some of their methods and corner cases are missing
- `# shareable_constant_value` freezes constants, but there is no Ractor, so its error class has no constant
- `fork`, `Process.daemon` and `IO.popen("-")` raise NotImplementedError, and `respond_to?(:fork)` is false: a copy of the process would have only
  one of the threads that .NET needs, so no Ruby code could run in it. `spawn`, `system`, `exec`, `IO.popen`, `Process.wait` and Open3 work,
  without the options `uid` and `gid`; on macOS `spawn` has no `rlimit_*` options. With `umask:` or `rlimit_*`, and on macOS while `SIGUSR1` is ignored, a shell starts the program: a name given for `$0` is lost, and an emptied environment has `SHLVL`.
- `exec` raises NotImplementedError in a .NET program that embeds Boule, because it would replace that program. Otherwise it first writes what is still in the buffers of `$stdout` and `$stderr`, which CRuby loses. If it fails, the redirections are undone, which CRuby
  does not do
- All 103 encodings and their conversions are those of CRuby. A few things differ on purpose:
  - Some steps of a conversion copy characters unchanged, for example those to CESU-8, UTF8-MAC and the encodings of Japanese mobile phones. CRuby loses the first
    bytes of a character there if it comes in two pieces, as in `"aéa".encode("CESU-8", xml: :text)`. Boule keeps them
  - `valid_encoding?` looks at the bytes that `encode` made. CRuby takes all of them for valid
  - `Encoding.default_external` is UTF-8 whatever the locale says. `Encoding.find("locale")` follows the locale
- `inspect` always answers in UTF-8, whatever `Encoding.default_external` says
- `__method__` and `__callee__` work without a receiver and as `::Kernel.__method__`, but not as `Kernel.__method__`, `send(:__method__)` or `method(:__method__)`.
- Syntax errors and warnings follow CRuby, but without colours on a terminal. An error in code for `eval` lacks the frame of
  `Kernel#eval` in its backtrace. A Symbol literal whose interpolated parts are all literals is only checked when it runs
- `DATA` is a StringIO, not a File, and only exists for a program that runs from source, not from a DLL
- Methods that CRuby writes in Ruby, such as `Kernel#tap`, have no `source_location` here. An attribute knows where it was defined only if `attr_reader` and the like were called without a receiver other than `self`
- Regexes: `ß` / `ss` where case is ignored, `Regexp.timeout` and `Regexp.linear_time?`, and a match against text in an encoding other
  than UTF-8 converts all of it each time; `String#crypt`; pack's `p` and `P`
- `readline` at the end of a file leaves `$_` as it was, where CRuby sets it to nil. If a block comes from another method (`each(&b)`), a built-in
  method that calls one such as `scan` for an Enumerator sets the `$~` of that method. `count`, `sort` and other methods without a block, and `next`,
  do not set it when they run an Enumerator of `scan`. An alias of `$~` in another file only works for code compiled after it. `:match.to_proc.call`,
  `each(&:match)` and a Proc made with `method(:=~) >> …` do not set that of their caller
- `Proc#binding` knows only the variables that some block uses, and `$~` only if the method mentions it, unless the file with the block calls
  `binding` on something, too. A block given to `each`, `map` or the like never has the others, also if an `each` of the program returns it. A
  `return` evaluated in it is always a LocalJumpError. `method(:eval).call` and `eval` under an alias see no local variables, and neither does a
  string that reaches `instance_eval` or `class_eval` in another way than by a call with that name or `send` with a literal one. In a DLL without its
  Ruby source (`EmbedRubySource` false, `boule build`) no string given to these sees them, and a `return` in it ends only that code; the build warns
  about each (BOULE0004)
- `Fiber.yield` inside a string of code raises a `FiberError`
- `Binding#local_variable_set` refuses names that are keywords
- `Thread#raise` and `Thread#kill` reach a thread that runs Ruby code or waits for another thread, but one that is in a long call of .NET
  code, such as reading a file or `sort`, only afterwards. If the main thread is in one, `exit` in another `Thread` ends the program after a
  second without the `ensure` blocks of the main thread. `Thread#priority` has no effect, and there is no `Thread#set_trace_func`
- `Fiber#transfer` and `Fiber::Scheduler` do not exist
- A bare `private` in a class body acts on the methods after it even if the class has its own `self.private` that does not call `super`
- `method(:private).call` does not act on the methods after it. `load(file, module)` ignores the module
- Files using `eval` or `binding` cannot be saved to a DLL or cached. Those that give a string to `instance_eval`, `class_eval` or
  `module_eval` cannot be cached
- Backtraces: errors raised by a C# builtin lack its own frame (`Integer#/`), `rescue in` and `ensure in` frames are not shown,
  and a method defined in a block shows without its class
- Debugging is tested with netcoredbg only, not with Visual Studio or the C# extension's debugger. Variables captured by a
  block appear under `captured` or `this.e` with a `v_` prefix, and netcoredbg shows a value's Ruby form in its `Inspect` member
- `--debug` is ignored for files that use `eval` or `binding`, or give a string to `instance_eval`, `class_eval` or `module_eval`
- Refinements: `Module.used_refinements` lists each one once, where CRuby repeats those of the scopes around. A Proc from
  `:name.to_proc` sees the refinements of the place that made it, in CRuby those of the place that calls it. After `public :m` in
  a refinement, calls go to the method that `m` was then. `import_methods` cannot take a method from a DLL made by `boule build`
  (it needs the source), unless the method is in a file that calls `import_methods` or in code that refinements can reach. It
  cannot take any with `BOULE_EAGER`. `using` through a name that is only known at run time, as in `send(name, M)`, raises
  NotImplementedError
- The standard library: `require` finds `stringio`, `strscan`, `socket`, `monitor`, `etc`, `fcntl`, `io/console`, `io/nonblock`, `io/wait`, `rbconfig`, `ffi`, `fiddle`, `json`, `zlib`, `prism` 1.8.2, `ripper`, and of CRuby's own files `cgi/escape`, `date`, `delegate`, `digest`, `English`, `erb`, `fileutils`, `find`,
  `forwardable`, `ipaddr`, `net/http`, `open3`, `open-uri`, `openssl`, `optparse`, `pathname`, `pp`, `prettyprint`, `psych`, `random/formatter`, `resolv`, `securerandom`, `shellwords`, `singleton`, `tempfile`, `time`, `timeout`,
  `tmpdir`, `tsort`, `uri`,
  `yaml` and the gems `bigdecimal` 4.0.1, `logger` 1.7.0, `ostruct` 0.6.3 and `pstore` 0.2.1; `set`,
  `rational` and the like are always there. Everything else is a LoadError.
  `digest` uses .NET's hash functions, which on Linux need the OpenSSL library (only `RMD160` does not)
  C libraries also work through `ffi` and `fiddle`
- `ripper` works with the parser of Boule, which is Prism, not with CRuby's older one. Compared with CRuby over 6,621 files (gems, the standard library, ruby/spec and Boule; 849,000
  lines), `Ripper.sexp` and `sexp_raw` differed for one, which has `a === b != c`: CRuby's Ripper does not accept that, though CRuby itself does. `Ripper.lex` differed for 192, in the
  state of 914 of 6 million tokens, all spaces and comments. Other files can have differences that these do not. A subclass of `Ripper` gets
  the same events in the same order as in CRuby, but `Ripper` reads the whole program before the first one. For a program with a syntax error it gets only the tokens and the
  errors, and there can be more or other errors and other tokens after the first. Warnings come with the token that they are about. `Ripper#state` in a parser event can differ, and `yydebug = true` prints nothing. `Prism::BACKEND` is `:FFI` (`:CEXT` in CRuby)
- Sockets: `read_nonblock` and `write_nonblock` make a socket non-blocking, as they do with
  pipes, while CRuby on Linux leaves that as it was. `connect` to a UNIX socket whose queue is full waits for room, where CRuby returns as if it were connected
- The command takes the options of `ruby` except `-i`, `-y`, `--dump` and `--copyright`. `--debug` is Boule's own, for debuggers; `-d` sets `$DEBUG`, but does not
  show each exception. Options for CRuby's JIT are ignored, also wrong ones. A few errors that come before the program runs start with its name instead of `boule:`
- `openssl` has TLS 1.2 and 1.3 for clients and servers on .NET's `SslStream` (older versions if a program asks and the system allows them), checking,
  reading and making certificates, requests and CRLs, RSA and elliptic curve keys (signatures, encryption, key agreement, encrypted keys), `Cipher` with AES,
  triple DES and ChaCha20, digests, HMAC, PBKDF2, HKDF, scrypt, `BN` and ASN.1. Missing are `PKCS7`, `PKCS12`, OCSP, timestamps, `Config`, DH, DSA, Ed25519 and
  X25519, RSA keys with another exponent than 65537, computing with `EC::Point`, `to_text`, checking CRLs in a `Store`, extensions for rare purposes given in words,
  and choosing the ALPN protocol or the certificate in a callback. They raise NotImplementedError or are not defined. A TLS session cannot be read or set, and
  none is resumed. Making a PSS signature with a salt of another length than the hash, and `private_decrypt` with PKCS #1 padding, take about 70 ms with a key of 2048 bits,
  because .NET does not have them. New RSA keys have a multiple of 8 bits. Several threads can write to one SSLSocket, where CRuby can raise an error.
  A server that refuses the certificate of a client closes the connection without saying why, and some error messages differ. Groups of ciphers such as
  `HIGH` stand for the usual selection
- Gems: C extensions that were compiled for CRuby cannot be loaded. `boule gem install` and `boule bundle install` compile them to IL instead, with clang (up to version 22), `make` and an archive that they
  download the first time. That works on Linux with glibc 2.38 or newer and the `libstdc++` of GCC 13.2 or newer. Boule has about 330 functions of the C API; `racc`, `bcrypt`, `websocket-driver`, `msgpack`, `rbs` and `nokogiri` work.
  A C library that a gem brings along, such as libxml2 in `nokogiri`, is compiled as well; `nokogiri` also needs the program `xz` to unpack it (in Debian and Ubuntu the package `xz-utils`). Libraries of the system are not used, not even if they are installed,
  and neither are environment variables such as `CC`, `CFLAGS` and `PKG_CONFIG_PATH`. Such a library has a C library of its own:
  it sees the environment variables as they were when the extension was loaded, and only the changes of the current directory that Ruby makes.
  C code may cast a function for `rb_ensure`, `rb_protect`, `rb_define_method` and the like, but if it calls a function itself through a pointer of another type, that raises an error.
  If more than 0.1 s pass in C between `rb_str_modify_expand` and `rb_str_set_len`, what other threads append to the same String in that time is lost; CRuby lets them wait. A gem that needs
  others, C++, or a C library that it does not bring along is installed without its extension, with a warning, and `require` says so if the gem
  does not work without. After a temporary problem, such as a missing clang, `boule gem pristine NAME` compiles it. Boule does not come with RDoc, so `boule gem install` makes no documents unless `--document` asks for them. The commands are CRuby's RubyGems and Bundler, also for signed gems.
  In other programs, `Gem` and `Bundler` are smaller and have what programs use while they run, except after `require "bundler/inline"`. Their `bundler/setup` needs a `Gemfile.lock` that fits the `Gemfile`, and
  does not resolve anything itself. In a Gemfile, `platforms: :mri` does not apply to Boule, and `:ruby` does. If a gem is installed
  both without a platform and for this one, the first is taken, since the second contains a C extension. `boule gem install` and `boule bundle install` also choose the general variant
  if the one for this platform is for CRuby, which they see by an upper limit of its `required_ruby_version`; those with a program or a C library, such as `tailwindcss-ruby`, have none. Bundler adds the general variant to `Gemfile.lock`,
  and leaves the others there. If the file must not change (`BUNDLE_FROZEN`), the variant for CRuby is installed without its extension, with a warning. An installed `psych`, `bigdecimal` or `fiddle`
  is used if it is newer than Boule's, together with the C# that Boule has in place of its C code. It takes longer to start, because its Ruby files are not compiled in advance.
  A newer `io-console` is that C# with the methods that version 0.9 added.
  A newer `json` is used if its C files are compiled for Boule, which `boule gem install` and `boule bundle install` do. It has what is new in that version, but takes 1.2 to 4.5 times as long
  for most things as Boule's own, and starts about 0.3 s later. Without clang, and in a .NET program that embeds Ruby, Boule's own is used, with a warning.
  It is also used in `bundle exec boule -rjson`, since `-r` on the command line comes before Bundler, and there CRuby already takes the installed gem.
  A newer `pathname` or `set` can be activated, too, but as in CRuby 4.0, `Set` and most of `Pathname` are part of Ruby itself and stay the same. Of `date`, `prism` and the other gems
  with C code that Boule has in C#, only its own version works. If `Gemfile.lock` names another version than the one that is used, there is a warning. As with all libraries that Boule has,
  `require` alone finds its own version; a newer one needs a Gemfile or `gem`. In a
  .NET program that embeds Ruby, `require` alone does not look for gems; `gem` and `bundler/setup` do. A Ruby project (`.rbproj`) packs the gems of its
  Gemfile into the DLL, without compiled C extensions, but `boule build app.rb -o app.dll` does not.
  `bundler/setup` does not set `RUBYOPT`, so another Ruby program that yours starts has to require `bundler/setup` itself
- `Date` and `DateTime`: years up to 10^15 only, beyond them a RangeError
- `block_given?` works only under its own name, not through `alias`, `send` or `Kernel.block_given?`
- `Marshal` reads and writes the same data as CRuby. The messages of Boule's own exceptions are UTF-8, where some of CRuby's are US-ASCII, so the bytes
  differ. A `marshal_dump`, `_load` or the like cannot `Fiber.yield`
- `json` 2.18.3: a `to_json`, `on_load` or `as_json` cannot `Fiber.yield`
- `zlib` is zlib 1.4 rewritten in C#, and compresses to the same bytes. `GzipReader#each_line` and the other `each` methods without a block remember their
  arguments, which CRuby forgets. An IO object whose `read` or `write` calls `Fiber.yield` does not work with `GzipReader` and `GzipWriter`
- `-"text"` gives one object for equal Strings, but the String keys of a Hash are copies of their own, and `Symbol#name` makes a new String each time
- A constant after `deprecate_constant` warns once for each line that uses it, where CRuby warns once for each place in the line
- `Etc` knows the users and groups in `/etc/passwd` and `/etc/group` only, and lacks `sysconf` and `confstr`. `Pathname` lacks what `File` lacks.
  `RbConfig.ruby` is the program `boule`, which needs `run` before the file
- `io/console` does not work on Windows, except for `getch` and `getpass` of a `StringIO`
- If another thread closes an IO that `IO.select` waits for, `select` raises an IOError, where CRuby goes on waiting. The option
  `-i` is missing (`ARGF.inplace_mode=` works). `Dir` lacks `chroot`, `fchdir` and `for_fd`
- `IO::Buffer`: a slice goes on working when its buffer is resized and still has these bytes, as in Ruby 4.1; in 4.0 that depends on whether the memory moved.
  An unknown encoding is an ArgumentError in `get_string`, where CRuby takes it for binary. `IO::Buffer.map` does not work on Windows
- .NET on macOS has no AES-CCM, and speaks TLS up to version 1.2 there
- `Thread#raise` and `kill` reach a thread that waits for a file on Linux and macOS, and not one that writes to a full `$stdout`
- With `universal_newline`, `getc` turns `"\r\r"` into two line ends. CRuby drops one, and sometimes a character after a single `"\r"`
- `ffi` and `fiddle`: x64 and arm64 only (Linux on arm64 tested in an emulator, Windows in Wine, macOS on arm64). No `long double`, no `ffi/tools`, and `Fiber.yield` in a block that C calls raises a `FiberError`. The
  gem's own specs (`test/ffi/run.py --spec`): 4982 pass on Linux, of 4996 on CRuby. Fiddle's tests (`--fiddle`, Ruby 3.4.8): 168, and two files stop at `ObjectSpace.each_object`. The rest need parts of
  Ruby outside FFI, such as `ObjectSpace.memsize_of`, or symbols of CRuby itself
- Finalizers run on a thread of their own, and not at exit
- .NET itself needs descriptors to start a thread and to load a part of itself. A program that has used up all of them, and still holds them, can get other errors than `Errno::EMFILE`, or hang
- File names, `ENV` and program arguments are strings of .NET, so bytes in them that are not UTF-8 are lost. On macOS and Windows a name in another encoding becomes UTF-8, as in
  CRuby, but what `File#path`, `File.basename` and `File.expand_path` return is then in UTF-8, too
- macOS: CRuby guesses the offset of local times after 2038 there. Boule takes it from the zone, so times at a change of the clocks can differ
- Windows: tested in Wine only, never on Windows itself. As in CRuby there, `fork`, `File.mkfifo`, `lutime`, `Process.setrlimit`, process groups and the like
  raise NotImplementedError, and only the signals INT, TERM, KILL, ABRT, FPE, ILL and SEGV exist. Different from CRuby:
  - Line ends are as in CRuby, compared with its 4.0.10 for Windows in Wine: text mode writes `"\n"` as `"\r\n"`, reads it back as `"\n"` and ends at Ctrl+Z, and `"b"` and
    `binmode` stop that. Not the same: `pos` after `ungetc` with an encoding to convert from, text that the program wants in UTF-16 or UTF-32 (`"r:utf-8:utf-16le"`) keeps its `"\r"`,
    and what is written before `binmode` but not flushed still gets `"\r\n"`
  - `fcntl`, `ioctl` and `IO::Buffer.map` raise NotImplementedError, and so does `spawn` with `umask:` or `rlimit_*`
  - `Process::UID`, `GID` and `Sys` are missing, and so are `win32ole`, `win32/registry` and `Win32API`
  - Descriptors that a program inherits are 0, 1 and 2 only
  - `UNIXSocket.pair` and `Socket.pair` are made of two sockets that connect to each other
  - A backslash that is the second byte of a character in Shift JIS or the like counts as a separator in paths
- `Time`: no leap seconds, and nothing beyond about 2 * 10^18 years. A time zone comes from the system's zone files or a
  POSIX rule in `TZ`; where there are neither, as on Windows, from .NET, with its names instead of abbreviations such as `EST`
- .NET interop: no creating of generic types, type arguments, expression trees, events, `ref`/`out`, operators or subclassing, and no
  awaiting of Tasks. See [interop.md](interop.md)
- Ruby projects (`.rbproj`): only `def self.` methods with Integer, Float, String, RubyString, Symbol, bool, Array, Hash, untyped and .NET types can be exported;
  no instances, keyword arguments, blocks or XML documentation; no `.rb`
  files inside a `.csproj`. Two builds of the same source differ in a few identifying bytes. Not tried in Visual Studio, Rider or VS Code
- **For the first stable release**: from then on, DLLs built from Ruby must run on all later versions with the same major number
  ([how](architecture.md#compatibility-of-compiled-code)). Save DLLs with `test/compat/save.py`, and make `EmbedRubySource` false by
  default, because the source is then no longer needed. Not known: whether later versions of .NET run code compiled for the
  runtime-async of .NET 11
- `sort {}`, `scrub {}` and `unpack {}` are C#, so a Fiber cannot yield across them. Nor can it yield in a method with a Hash,
  a call or a String that has hundreds of elements, arguments or interpolations which are calls themselves

## Performance

Prototype numbers, relative to YJIT with equal warm-up; above 1 is faster.

| Faster | | Slower | |
|---|---|---|---|
| mandelbrot | 3.7x | fib(30) | 0.75x |
| integer hash, string interpolation | 2.0x | ordinary code inside a Fiber | 0.43x |
| nbody | 2.0x | Enumerator#next | 0.34x |
| break | 1.4x | raise / rescue | 0.28x |

Geometric mean over 20 benchmarks: about 0.9x. Turning dynamic PGO off makes a `times` loop 3.5x slower. Exceptions are slow
because of .NET itself: raise and rescue take 4 to 19 us depending on depth, against 0.7 to 2.4 us for YJIT, and roughly
twice that once a program uses `backtrace`. Parallel threads work, but the test machine was too noisy to give a scaling factor.

Strings and arrays, 23 operations (`bench/collections.rb`): about the same as YJIT overall. Splitting by a regex is 1.4 times
slower, sorting strings and joining 2 to 3 times; interpolation, `include?` and `Array.new {}` are 2 to 3 times faster.

Hashes, 25 operations in the same file: integer lookups, `Hash.new {}` and small literals are as fast as or faster than YJIT; lookups
with String keys, `min_by`, `count` and `find` are about 2 times slower.

Start-up, median of 21, published build, on a 2.3 GHz Xeon:

| | first run | cached | ruby | ruby --disable-gems |
|---|---|---|---|---|
| `puts 1` | 54 ms | 46 ms | 38 ms | 8 ms |
| small script | 75 ms | 60 ms | 38 ms | 8 ms |
| 3,200 lines | 164 ms | 86 ms | 52 ms | 22 ms |

More than half of that is .NET loading types, about 3,000 of them for `puts 1`. Generic types over tuples are the worst, because .NET
has no precompiled code for them. Code that runs at every start should avoid them.

An empty .NET program takes 20 ms. Ruby loads RubyGems by default and Boule has no equivalent yet, so the comparison with plain
`ruby` flatters Boule. Precompiled code needs more calls than JIT-compiled code before it reaches its best tier.

`require` of the standard library, on top of that (x64, median of 15, published build; CRuby in brackets): `ffi` 16 ms (8), `fiddle` 22 ms (2), `erb` 11 ms (3),
`optparse` and `uri` together 50 ms (14), `Pathname` 25 ms (built in), `prism` 180 ms (31; without native code, which would take 62 MB more), `ripper` 60 ms (6). `pathname_builtin.rb`, `erb.rb`, `forwardable.rb` and `delegate.rb` are still compiled at run time.

On one linux-arm64 machine (4 CPUs, mean of 10), `puts 1` takes 39 ms in the published build and 122 ms with `dotnet boule.dll`. The tests
have run on arm64 in an emulator only. While an empty program runs, .NET compiles 61 methods in the published build, the same as on x64, and
624 without native code.

.NET 11 uses native code made ahead of time, its own included, only on arm64 CPUs with the LSE instructions (`grep -c atomics /proc/cpuinfo`
is not 0). Without them, as on a Raspberry Pi 3 or 4, programs work, but start as slowly as without native code.

Unexplained: the first regex use in a process costs about 5 ms.

## Things that were tried and rejected

- **DLR CallSite**: about 2.5x slower than an inline cache in emitted IL.
- **OS threads as fibers**: 650 ns per switch pair in isolation, against 42 ns for runtime async. End to end, Boule's switches
  cost 110 - 170 ns, about the same as CRuby.
- **Translating patterns to .NET Regex as the only engine**: cannot express recursion, `\K`, absent operators or byte offsets.
- **.NET's NonBacktracking regex mode**: .NET 11.0.1 returns wrong matches. `new Regex("_?a", RegexOptions.NonBacktracking)`
  on `"_bAcab _Ba"` gives index 9; the correct answer is 4.
- **Exceptions for `break`**: 40x slower than the sentinel.
- **Avoiding delegates for builtins**: suspected of slowing start-up; registering 1,100 takes under 2 ms.
