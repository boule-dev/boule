# Platforms

Part of the [status](../status.md) of Boule. What is different on arm64, macOS and Windows. Linux needs glibc 2.27 or newer, so Alpine Linux does not work. C extensions of gems are only compiled on Linux
([gems](../gems.md#c-extensions)).

## arm64

- Linux: 24957 of the 24993 examples for core and language in ruby/spec that CRuby passes there (2026-12-29, commit 096d1b5, an Apple CPU; on x64 24956 of 24994). `test/differential` passed but for
  four of its 773 snippets (`gem_bigdecimal`, `openssl_tls`, `range_ends`, `numeric_step`), none of them because of Boule (2026-12-28, commit 5a90433)
- How fast it is there: [compared with other implementations](performance.md#compared-with-other-implementations)
- .NET 11 uses native code made ahead of time, its own included, only on arm64 CPUs with the LSE instructions (`grep -c atomics /proc/cpuinfo` is not 0). Without them, as on a Raspberry Pi 3 or 4,
  programs work, but start as slowly as without native code

## macOS

Tested on arm64 only, not on Macs with an Intel CPU.

- .NET has no AES-CCM there, and speaks TLS up to version 1.2
- `spawn` has no `rlimit_*` options
- CRuby guesses the offset of local times after 2038 there. Boule takes it from the zone, so times at a change of the clocks can differ
- `Dir.pwd` keeps the letters and accents of a name apart if the program entered the directory by such a name. CRuby composes them
- `boule -r` with a name that is not UTF-8 is an ArgumentError (LoadError in CRuby)

## Windows

Tested in Wine only, never on Windows itself. As in CRuby there, `fork`, `Process.daemon`, `File.mkfifo`, `lutime`, `Process.setrlimit`, process groups and the like raise NotImplementedError, and only
the signals INT, TERM, KILL, ABRT, FPE, ILL and SEGV exist. Different from CRuby:

- Line ends are as in CRuby, compared with its 4.0.10 for Windows in Wine: text mode writes `"\n"` as `"\r\n"`, reads it back as `"\n"` and ends at Ctrl+Z, and `"b"` and `binmode` stop that. Not the
  same: `pos` after `ungetc` with an encoding to convert from, text that the program wants in UTF-16 or UTF-32 (`"r:utf-8:utf-16le"`) keeps its `"\r"`, and what is written before `binmode` but not
  flushed still gets `"\r\n"`
- `fcntl`, `ioctl` and `IO::Buffer.map` raise NotImplementedError, and so does `spawn` with `umask:` or `rlimit_*`
- `io/console` does not work, except for `getch` and `getpass` of a `StringIO`
- `Process::UID`, `GID` and `Sys` are missing, and so are `win32ole`, `win32/registry` and `Win32API`
- Descriptors that a program inherits are 0, 1 and 2 only
- `UNIXSocket.pair` and `Socket.pair` are made of two sockets that connect to each other
