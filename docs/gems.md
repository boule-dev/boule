# Gems and C extensions

How gems work in Boule, and where that differs from CRuby. The commands are in the [README](../README.md#build-and-run), examples in
[examples/gems](../examples/gems), [examples/installing_gems.rb](../examples/installing_gems.rb), [examples/gem_versions.rb](../examples/gem_versions.rb) [examples/c_extension.rb](../examples/c_extension.rb) and [examples/cpp_extension.rb](../examples/cpp_extension.rb).

## Installing

`boule gem` and `boule bundle` are CRuby's RubyGems and Bundler, also for signed gems.

- `boule gem install` makes no documents unless `--document` asks for them, because that takes many times as long as installing.
- Boule comes with these gems of CRuby 4.0.10, in the same versions, and as there they count as installed: `abbrev`, `base64`, `benchmark`, `csv`, `debug`, `drb`, `getoptlong`, `irb`, `matrix`, `minitest`, `mutex_m`, `net-ftp`, `net-imap`,
  `net-pop`, `net-smtp`, `observer`, `power_assert`, `prime`, `rake`, `rbs`, `rdoc`, `readline`, `reline`, `repl_type_completor`, `resolv-replace`, `rexml`, `rinda`, `rss`, `test-unit`, `typeprof`. `boule irb` starts irb, and `boule -S rake` the programs of the others: `rake`, `rbs`, `rdbg`, `rdoc`, `ri`,
  `minitest`, `test-unit`, `typeprof`. `-S` looks for a program in `RUBYPATH` and `PATH`, as in CRuby,
  so a project's own `bin/rake` works, but skips the shell scripts of rbenv. Then come the programs of the gems that Boule has installed, and these. Under Bundler, `boule bundle exec` finds them, too. A newer version that Boule has installed goes first, but not one of a CRuby, and not one whose C extension could not be compiled.
- As in CRuby, `irb` completes with `repl_type_completor`, which knows the types of expressions. With `IRB_COMPLETOR=regexp` in the environment it completes by names only.
- `rbs prototype runtime` works. `rbs prototype rb` and `rbi` say `Not supported on this interpreter (boule).`, because they need `RubyVM::AbstractSyntaxTree`, which Boule does not have.
- Not included, because they have C files: `nkf`, `racc`, `syslog`, `win32ole`.
- In a Gemfile, `platforms: :mri` does not apply to Boule, and `:ruby` does.
- **Variants for a platform.** If a gem is installed both without a platform and for this one, the first is taken, since the second contains a C extension for CRuby. `boule gem install` and `boule bundle install` also choose the
  general variant if the one for this platform is for CRuby, which they see by an upper limit of its `required_ruby_version`; those with a program or a C library, such as `tailwindcss-ruby`, have none. Bundler adds
  the general variant to `Gemfile.lock`, and leaves the others there. If the file must not change (`BUNDLE_FROZEN`), the variant for CRuby is installed without its extension, with a warning.
- If `Gemfile.lock` is from a Bundler before 2.7, `boule bundle` does not install that version, as CRuby would, but goes on with its own. Then the version in the file changes when Bundler writes it.

## While a program runs

- `Gem` and `Bundler` are smaller and have what programs use while they run. A program that requires one of CRuby's files that they lack, such as `bundler/gem_tasks`, `bundler/inline` or
  `rubygems/package`, or uses a constant such as `Bundler::GemHelper`, gets CRuby's own from then on, which takes longer to load. Other threads that need a gem wait meanwhile. A `Gem::Specification`
  that the program got before still works, but its class is another one. Programs built from a Ruby project come without these files, so there it is a LoadError.
- `bundler/setup` needs a `Gemfile.lock` that fits the `Gemfile`, and does not resolve anything itself. It does not set `RUBYOPT`, so another Ruby program that yours starts has to require `bundler/setup` itself.
- In a .NET program that embeds Ruby, `require` alone only finds the gems that come with Boule; `gem` and `bundler/setup` look for installed ones.
- `power_assert` works from version 3.0 on, and so `test-unit` shows the values in a failing `assert { a.size == b }`. Values are only known in blocks of methods named `assert` and `is_asserted_by`;
  for others the message is the code alone. The operator of `a.b += 1` has no value. Older versions are a LoadError, and `test-unit` then says `<false> is not true.`
- `rake compile` of a gem's own repository works. Do not publish what `rake native gem` makes: it is named for the platform, but CRuby cannot load Boule's extension in it.
- A Ruby project (`.rbproj`) packs the gems of its Gemfile into the DLL, without compiled C extensions ([interop.md](interop.md#ruby-projects)). `boule build app.rb -o app.dll` does not.

## debug

`boule -S rdbg`, `require "debug"`, `debugger` and `binding.break` work as in CRuby. Boule comes with version 1.11.1, as Ruby 4.0.10 does, and has its own version of what the gem's C extension does. A newer version that you install or name in the Gemfile goes first; 1.13.3 was tested, too.

- Load the gem at the top of the program, or start the program with `rdbg`. Of methods that run already when it is loaded, the debugger shows where they are, but not always their variables, and it cannot step in them.
- While the gem is loaded, all methods of your program are slower, as the debugger has to know their variables. The standard library and the gems that Boule comes with get slower only where you set breakpoints or step into them.
- In a file with `debugger` or `binding.break`, the methods that contain it and the code outside of methods are slower, also when the gem is not loaded.
- A breakpoint by file and line does not stop in a DLL that `boule build` made, although the debugger says that it is set. Run the `.rb` files instead.
- There is no `fork`, so the debugger cannot follow child processes.
- `break` at a method that is written in C in CRuby shows its place in another way.
- `rdbg --open` and `--attach`, the protocols of VS Code and Chrome, and `debug`, `break`, `next` and the like in irb after a `binding.irb` work, too. VS Code itself was not tried, but the gem's own tests of its protocol pass. On Windows, breakpoints and connections with and without `--port` were tried with debug 1.11.1 and 1.13.3.
- Boule runs threads at the same time. A program that answers the debugger's messages within a millisecond can be told `notStopped`, or have its `pause` ignored; a person is never that fast.

## C extensions

Extensions that were compiled for CRuby cannot be loaded. `boule gem install` and `boule bundle install` compile the C files to IL instead.
If that fails, because of C++, Rust, assembly, a library of the system, or file numbers of the system in C (`rb_io_descriptor`, `rb_thread_fd_select`), they start again and compile to machine code.

- **Needed on Linux** with glibc: version 2.38 or newer and the `libstdc++` of GCC 13.2 or newer, clang (up to version 22) and `make`.
  For machine code also `cc`, for C++ `c++`, for Rust [`cargo`](https://rustup.rs) and `libclang` (`libclang-dev`; without `cargo`, the gem `rb_sys` downloads Rust for itself), and the development packages of the libraries that the gem needs.
- **Needed on Alpine Linux**: clang (up to version 22) and `make`: `apk add clang22 make`. In version 3.25 the package `clang` is newer; Boule finds the other one next to it. For machine code also `gcc` or `g++`, and `musl-dev`.
- **Needed on macOS**: a Mac with Apple silicon and Apple's command line tools (`xcode-select --install`). Libraries come from Homebrew, for example. The clang of Homebrew may be too new: `BOULE_CLANG=/usr/bin/clang` then takes that of Apple.
- **Needed on Windows**: x64, and [MSYS2](https://www.msys2.org), which RubyInstaller comes with: `winget install MSYS2.MSYS2`, then `C:\msys64\usr\bin\bash -lc "pacman -S --needed make patch tcl mingw-w64-ucrt-x86_64-pkgconf"`. It need not be in `PATH`.
  For machine code also `mingw-w64-ucrt-x86_64-gcc`, which has C++, too, and the libraries that the gem needs: `mingw-w64-ucrt-x86_64-postgresql` for `pg`, `mingw-w64-ucrt-x86_64-libmariadbclient` for `mysql2`. The program needs these when it
  runs, too. Boule finds them in MSYS2. Rust is not possible there yet.
- **An archive with the rest**, 35 to 75 MB, is downloaded the first time.
- **If a program is missing**, `boule gem install` names all that are, with the command that installs them. The gem is installed without its extension, since some can do without.
- **Works**: `racc`, `bcrypt`, `websocket-driver`, `msgpack`, `rbs`, `sqlite3` and `nokogiri`. With machine code also `pg`, `mysql2`, `snappy`, `openssl` and `nio4r`, and with these `puma`. `sqlite3` needs `pkg-config` on the machine: without it the
  extension is not compiled, but the gem still counts as installed, with a warning that says so.
  All of these work on Alpine Linux and Windows, too, except `nio4r` on Windows, which has no extension there in CRuby either.
- **Works as well**, but most of these were tried on Linux only:
  - `oj`, `ox`, `bson`, `cbor`, `google-protobuf`, `RedCloth`, `strptime`, `extlz4`, `syck`, `rbtree`, `digest-blake3`, `digest-whirlpool` and `digest-tiger`
  - with machine code `hiredis`, `hiredis-client`, `eventmachine` and with it `thin`, `rugged`, `sassc`, `mini_racer`, `libxml-ruby`, `curb`, `rmagick`, `curses`, `raindrops` and `numo-narray` (which needs a program `ruby` in `PATH` while it is compiled),
    `patron`, and `io-event`. Its selectors in C need a thread of the system for each Fiber that waits, so `async` uses the one in Ruby (`IO.select`) if `IO_EVENT_SELECTOR` does not name another.
    With 100 clients that send lines to and fro it handles about 15,000 lines a second, but 1,200 with `EPoll` (CRuby: 61,000 and 86,000), and 20,000 Fibers that sleep half a second take 1.5 instead of 20 seconds
  - extensions in Rust, not on Windows: `commonmarker`, `selma`, `css_inline`, `tiktoken_ruby`, `prometheus-client-mmap` and `y-rb`
  - the profilers `ruby-prof`, `scout_apm`, `skylight` and `stackprof`. They count no allocations, as Boule has no events for new objects.
    `stackprof` takes its samples where a program looks for signals, at calls and turns of loops, so methods with many of these get a larger share. In the mode `:wall` it reports half of the samples as missed, but none is: each signal first comes to a thread of .NET, which passes it on
  - `grpc` with machine code. It compiles its C++ library itself, which takes half an hour
- **How many**: of 96 popular gems with an extension in C or Rust, 87 gave the same as in CRuby in a few small programs for each, on Linux x64 (2027-01-01). Four work in part: `stackprof` and `datadog` (see profilers
  above; the profiler of `datadog` does not work), `bindex`, whose bindings lack the variables of the code that failed, and `sequel_pg`, which is installed without its extension. Five do not work, see below.
- **Does not work**: Boule has 1224 of the 1293 public functions of CRuby's C API. Missing are those for debuggers (`byebug`, `binding_of_caller`, `debug_inspector`) and for what the threads of the interpreter do (`vernier`),
  among others: [the list](c-api.md) says why. Such gems are installed with a warning, and calling a missing function is a `NotImplementedError`. `unicorn` is compiled, but needs `fork`.
- **Extensions that call functions of another extension**, as `sequel_pg` does with `pg` and `numo-linalg` with `numo-narray`, work on Linux and macOS if both are machine code. If the other one is IL, `require` is a LoadError that says how to compile it again:
  `BOULE_C_EXTENSIONS=native boule gem pristine NAME`. On Windows this is not possible, as in CRuby.
- **C libraries that a gem brings along**, such as libxml2 in `nokogiri`, are compiled as well. `nokogiri` also needs the program `xz` to unpack it (in Debian and Ubuntu the package `xz-utils`).
- **IL** does not use libraries of the system, even if they are installed, and no environment variables such as `CC`, `CFLAGS` and `PKG_CONFIG_PATH`.
- **Machine code** uses all of these. It is slower than IL when C and Ruby call each other often, and only fits
  the system that it was compiled on. If C++ or C crashes, so does the program.
- **`BOULE_C_EXTENSIONS`** set to `il` or `native` allows only one of the two, for `boule gem install` as well as `boule gem pristine NAME`, which compiles again.
- **A gem that can do without a library**, such as `puma` without OpenSSL, becomes machine code if the system has the library with its development package, and IL without it otherwise.
- **When it does not work**: a gem that needs a library that is not installed, for example, is installed without its extension, with a warning, and `require` says so if the gem does not work without.
  After a temporary problem, such as a missing clang, `boule gem pristine NAME` compiles it.

Differences while C code runs:

- An extension that is IL has a C library of its own. It sees the environment variables as they were when the extension was loaded, and only the changes of the current directory that Ruby makes.
  Machine code uses the C library of the system, and sees each change of `ENV`.
- An extension that is IL has a `long double` of 16 bytes on every system. On macOS with ARM processors and on Windows, C usually has only the 8 bytes of a `double`, so the last digits of such a number can differ there.
- In formats such as that of `rb_sprintf`, `%Lf` takes a `long double`, as in C. CRuby reads a `double` there, which is only right where both are the same
- An extension that is IL has the numbers of Linux on macOS and Windows, too: those of errors, signals, sockets, and options such as `File::CREAT`. An error that C reports with `rb_sys_fail` and the like has the
  right class in Ruby. But a plain number that C hands to Ruby or Ruby to C, such as `Errno::EAGAIN::Errno`, may mean something else on the other side.
- `Timeout`, `Thread#raise` and `Thread#kill` end what C does without the lock (`rb_thread_call_without_gvl`), if the extension says how. In IL, that is not possible with `RUBY_UBF_IO`, which
  interrupts a call of the system by a signal: there the call goes on until it is done.
- `Fiber.yield` across a function of C needs a [Fiber scheduler](status/threads-and-io.md#fiber-scheduler) in the thread, otherwise it is a FiberError. With one, each Fiber that waits in C takes a thread of the system, also
  if the program has lost the Fiber, until the Ruby Thread ends. The `ensure` blocks of such Fibers run then.
- Only one thread at a time runs code of extensions, so they work in every Ractor, also those that do not call `rb_ext_ractor_safe`. CRuby raises a `Ractor::UnsafeError` for these.
- C code may cast a function for `rb_ensure`, `rb_protect`, `rb_define_method` and the like, but if it calls a function itself through a pointer of another type, that raises an error.
- If more than 0.1 s pass in C between `rb_str_modify_expand` and `rb_str_set_len`, what other threads append to the same String in that time is lost; CRuby lets them wait.

[architecture.md](architecture.md#c-extensions) says how all this works. C libraries can also be called through `ffi` and `fiddle`, without a compiler.

## concurrent-ruby and Rails

`concurrent-ruby` chooses its classes by `RUBY_ENGINE` and does not know Boule. Boule adds to the gem when it is loaded, so `Concurrent.on_cruby?` is true and its classes are those for CRuby, with
the parts replaced that rely on CRuby's lock ([architecture.md](architecture.md#concurrent-ruby)). `concurrent-ruby-ext` is not used. `RUBY_ENGINE` stays `"boule"`.

With that, Rails 8.1 works as far as tried: `rails new`, a scaffold, migrations with `sqlite3`, and pages and JSON from `puma`. Some types in `zeitwerk` are wrong; Boule knows the right ones
([rbs.md](rbs.md)).
A new app has the gem `openssl`, which is newer than Boule's own. It is compiled if the development package of OpenSSL is there: `libssl-dev` in Debian and Ubuntu, `openssl-dev` in Alpine Linux. Without it, Boule
gives a warning and uses its own ([below](#newer-versions-of-gems-that-boule-has-itself)).
The gem `bootsnap`, which new apps have, loads but caches nothing, as in other Rubies that it does not know: Boule has its own [compile cache](../README.md#compile-cache).
Its command `bootsnap precompile`, which the `Dockerfile` of a new app runs, does nothing.

It takes longer to start than in CRuby. In a new app with a scaffold, `rails runner 'p Post.count'` took 7 s the first time after `boule bundle install`, which compiles the gems, and 3 to 4 s from then on (4 vCPUs, 2027-01-01). CRuby
needs about 0.9 s. Without the [compile cache](../README.md#compile-cache) that `bundle install` leaves, as after an update of Boule, the first three times take 6 to 9 s. `rails server` took 9 to 11 s until its first page the first time, and 4 to 5 s from then on.

The page for errors also shows errors in templates, and marks the part of the line that failed ([architecture.md](architecture.md#rails-page-for-errors)). The console on it (`web-console`)
knows the classes of the app, but not the variables of the code that failed. `binding.console` in that code gives a console with them.

## Newer versions of gems that Boule has itself

As with all [libraries that Boule has](status/standard-library.md), `require` alone finds its own version; a newer one needs a Gemfile or `gem`. If `Gemfile.lock` names another version than the one that is used, there is a warning.

| Gem | A newer version |
|---|---|
| `psych`, `bigdecimal`, `fiddle`, `digest`, `zlib`, `strscan`, `etc`, `io-wait` | is used, together with the C# that Boule has in place of its C code. It takes longer to start, because its Ruby files are not compiled in advance |
| `io-console` | is Boule's C# with the methods that version 0.9 added |
| `json`, `date`, `stringio`, `openssl` | is used if its C files are compiled for Boule, which `boule gem install` and `boule bundle install` do |
| `prism` | is used if its C library is compiled, which these two do as well. This needs a C compiler of the system (`cc`) and `make`, on Linux or macOS |
| `pathname`, `set` | can be activated, but as in CRuby 4.0, `Set` and most of `Pathname` are part of Ruby itself and stay the same |
| the others with C code that Boule has in C# | is not used, only Boule's own works |

They have what is new in that version, but are slower than Boule's own: `json` takes 1.2 to 4.5 times as long for most things and starts about 0.3 s later, `date` and `stringio` take
2 to 10 times as long. A compiled `openssl` needs the development package of OpenSSL (in Debian and Ubuntu `libssl-dev`, in Alpine Linux `openssl-dev`), of the same OpenSSL that .NET finds on that system or an older 3.x, as the gem gets that of .NET when it runs. It has everything that the gem has
in CRuby, also what Boule's own lacks, such as OCSP, PKCS #7 and #12 and TLS sessions, but starts about 0.3 s later. Boule's compiler and `ripper` always use their own Prism.
Boule's own version of a gem is used, with a warning, without a compiler and in a .NET program that embeds
Ruby. It is also used in `bundle exec boule -rjson`, since `-r` on the command line comes before Bundler, and there CRuby already takes the installed gem.
