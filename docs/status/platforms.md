# Platforms

Part of the [status](../status.md) of Boule. What is different on arm64, Alpine Linux, macOS and Windows. Other Linux systems need glibc 2.27 or newer.

How much of it was tested, with `core` and `language` of ruby/spec counted against CRuby 4.0.10 on the same system:

| | ruby/spec | C extensions of gems |
|---|---|---|
| Linux x64 | 24957 of 24994, see [compatibility](compatibility.md) | IL and machine code |
| Linux arm64 | 24958 of 24993 | IL and machine code |
| Alpine Linux x64 | 30043 of 30091, with `library` | IL and machine code |
| Alpine Linux arm64 | only the tests of the packages and of C extensions | IL and machine code |
| macOS, Apple silicon | 25050 of 25089 | IL and machine code |
| macOS, Intel | only the tests of the packages | no |
| Windows x64 | 29477 of 29493, with `library` | IL and machine code, but not Rust |
| Windows arm64 | only a short test of the packages | no |

The numbers of Linux and Windows are of 2027-01-01 (commit 58b9c89), those of Alpine Linux and macOS of 2026-12-30. On macOS, `test/differential` passed on 2027-01-01 but for 17 of its 1181 snippets, the same as before.

What C extensions need is in [gems](../gems.md#c-extensions).

## arm64

- On Linux and macOS, the command `boule` and programs of `boule build` tell .NET to allocate 16 MB between two collections of the youngest generation, because .NET takes 6 MB at most on Apple's processors. On Linux machines whose largest cache has 32 MB or more, .NET chooses the size itself, up to 16 MB. Trees of many
  small Arrays take 0.64 times as long with it. Single pauses get longer if many old objects are in use and change: 28 instead of 18 ms with 300,000 of them, 80 to 87 instead of 43 ms with 3 million.
  In programs that the .NET SDK makes, .NET starts with its own size, but may go up to 16 MB if many objects stay in use
- `test/differential` passed on Linux but for two of its 1193 snippets (`gem_bigdecimal`, `numeric_step`), neither of them because of Boule (2027-01-01, commit 58b9c89)
- How fast it is there: [compared with other implementations](performance.md#compared-with-other-implementations)
- .NET 11 uses native code made ahead of time, its own included, only on arm64 CPUs with the LSE instructions (`grep -c atomics /proc/cpuinfo` is not 0). Without them, as on a Raspberry Pi 3 or 4,
  programs work, but start as slowly as without native code

## Alpine Linux

It needs the packages `libstdc++` and, for names of time zones, `tzdata`. `boule gem install` compiles C extensions there. Where CRuby itself behaves differently with musl, such as in `String#crypt`,
Boule does the same.

- If a Fiber scheduler has `address_resolve`, `Addrinfo.getaddrinfo` with a name that it resolves gives no entry for `SOCK_RAW`, but a canonical name. Numeric addresses are as in CRuby

## macOS

- .NET has no AES-CCM there, and speaks TLS up to version 1.2
- `spawn` has no `rlimit_*` options
- CRuby guesses the offset of local times after 2038 there. Boule takes it from the zone, so times at a change of the clocks can differ
- `Dir.pwd` keeps the letters and accents of a name apart if the program entered the directory by such a name. CRuby composes them
- `boule -r` with a name that is not UTF-8 is an ArgumentError (LoadError in CRuby)

## Windows

Tested on Windows Server 2025. As in CRuby there, `fork`, `Process.daemon`, `File.mkfifo`, `lutime`, `Process.setrlimit`, process groups and the like raise NotImplementedError, and only
the signals INT, TERM, KILL, ABRT, FPE, ILL and SEGV exist. Of the 16 examples of ruby/spec that fail, 14 fail on Linux, too. The others are `Time#dst?`, where CRuby takes `America/Los_Angeles` in `TZ` for
a zone "ric" with a summer time, and `$LOAD_PATH.resolve_feature_path("etc")`, which finds `etc.so` and not `etc.dll`. Different from CRuby:

- The console keeps all characters, and `$stdin.external_encoding` is UTF-8. CRuby uses the code page of the console, such as IBM437, and characters that it does not have become `?`
- An open file can be renamed and deleted, which CRuby refuses
- Text mode is as in CRuby. Not the same: `pos` after `ungetc` with an encoding to convert from, text that the program wants in UTF-16 or UTF-32 (`"r:utf-8:utf-16le"`) keeps its `"\r"`, and what is
  written before `binmode` but not flushed still gets `"\r\n"` (compared in Wine only)
- `spawn` with `rlimit_*` raises NotImplementedError. `win32ole` and `Win32API` are missing, and `File::FNM_SHORTNAME` does nothing
- Descriptors that a program inherits are 0, 1 and 2 only
- `Errno::EWOULDBLOCK` is the same class as `Errno::EAGAIN`, as on other systems. CRuby has two there
- C extensions as machine code are tested with `pg`, `mysql2`, `google-protobuf`, `eventmachine`, `snappy`, `puma`, `openssl` and `unf_ext`, which gave the same as in CRuby. `grpc` was not tried
- `UNIXSocket.pair` and `Socket.pair` are made of two sockets that connect to each other
- `https` and other TLS connections trust the certificates that Windows trusts. `SSL_CERT_FILE` replaces them
- The private key of a TLS server, or of a client that shows a certificate, is in a file of the user while the program runs, encrypted by Windows. It stays if the program is killed. The certificates of
  `extra_chain_cert` stay in the user's Windows store for intermediate authorities, and in the computer's if the program may do that. .NET does this; they are not trusted as roots
