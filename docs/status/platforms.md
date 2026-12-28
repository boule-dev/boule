# Platforms

Part of the [status](../status.md) of Boule. What is different on arm64, macOS and Windows.

## arm64

- Linux: core and language gave the same as on x64 but for one example that CRuby itself does not pass there (2026-12-28, main f8237af, an Apple CPU: 23981 / 24929). `test/differential` differs in four snippets, none
  of them because of Boule
- .NET 11 uses native code made ahead of time, its own included, only on arm64 CPUs with the LSE instructions (`grep -c atomics /proc/cpuinfo` is not 0). Without them, as on a Raspberry Pi 3 or 4, programs work, but
  start as slowly as without native code

## macOS

Tested on arm64 only.

- .NET has no AES-CCM there, and speaks TLS up to version 1.2
- `spawn` has no `rlimit_*` options
- CRuby guesses the offset of local times after 2038 there. Boule takes it from the zone, so times at a change of the clocks can differ
- A file name in another encoding becomes UTF-8, as in CRuby, but what `File#path`, `File.basename` and `File.expand_path` return is then in UTF-8, too. The same goes for Windows

## Windows

Tested in Wine only, never on Windows itself. As in CRuby there, `fork`, `File.mkfifo`, `lutime`, `Process.setrlimit`, process groups and the like raise NotImplementedError, and only the signals INT, TERM, KILL, ABRT, FPE,
ILL and SEGV exist. Different from CRuby:

- Line ends are as in CRuby, compared with its 4.0.10 for Windows in Wine: text mode writes `"\n"` as `"\r\n"`, reads it back as `"\n"` and ends at Ctrl+Z, and `"b"` and `binmode` stop that. Not the same: `pos` after
  `ungetc` with an encoding to convert from, text that the program wants in UTF-16 or UTF-32 (`"r:utf-8:utf-16le"`) keeps its `"\r"`, and what is written before `binmode` but not flushed still gets `"\r\n"`
- `fcntl`, `ioctl` and `IO::Buffer.map` raise NotImplementedError, and so does `spawn` with `umask:` or `rlimit_*`
- `io/console` does not work, except for `getch` and `getpass` of a `StringIO`
- `Process::UID`, `GID` and `Sys` are missing, and so are `win32ole`, `win32/registry` and `Win32API`
- Descriptors that a program inherits are 0, 1 and 2 only
- `UNIXSocket.pair` and `Socket.pair` are made of two sockets that connect to each other
- A backslash that is the second byte of a character in Shift JIS or the like counts as a separator in paths
