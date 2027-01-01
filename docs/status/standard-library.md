# Standard library

Part of the [status](../status.md) of Boule. What `require` finds, and where it differs from CRuby.

- Boule's own, in C# and Ruby: `stringio`, `strscan`, `socket`, `monitor`, `etc`, `fcntl`, `io/console`, `io/nonblock`, `io/wait`, `rbconfig`, `ffi`, `json`, `zlib`, `cgi/escape`, `erb/escape`,
  `prism` 1.8.2, `ripper`, `coverage`, `pty`
- CRuby's files: `date`, `delegate`, `did_you_mean`, `digest`, `English`, `erb`, `error_highlight`, `expect`, `fileutils`, `find`, `forwardable`, `ipaddr`, `net/http`, `objspace`, `open3`, `open-uri`,
  `openssl`, `optparse`, `pathname`, `pp`, `prettyprint`, `psych`, `random/formatter`, `resolv`, `securerandom`, `shellwords`, `singleton`, `syntax_suggest`, `tempfile`, `time`, `timeout`, `tmpdir`,
  `tsort`, `un`, `uri`, `weakref`, `yaml`
- Gems that are always there: `bigdecimal` 4.0.1, `fiddle` 1.1.8, `logger` 1.7.0, `ostruct` 0.6.3, `pstore` 0.2.1. As in CRuby, a program that uses Bundler finds these only if its Gemfile, or a gem in it,
  names them
- Gems that count as installed, in the versions of CRuby 4.0.10: `csv`, `debug`, `irb`, `minitest`, `rake`, `rbs`, `rdoc`, `test-unit`, `typeprof` and 21 more ([list](../gems.md#installing))
- `set`, `rational` and the like are always there

Of what CRuby has without a gem, only `continuation` is missing. Of its gems, `nkf`, `racc`, `syslog` and `win32ole` do not come with Boule, because they have C files.
`racc` can be installed ([gems](../gems.md#c-extensions)).

## Differences

- **`openssl`**: this is about the version that comes with Boule. A newer one from a gem has everything if its C files are compiled ([gems](../gems.md#newer-versions-of-gems-that-boule-has-itself)).
  Boule's has TLS 1.2 and 1.3 for clients and servers on .NET's `SslStream` (older versions if a program asks and the system allows them), checking, reading and making certificates, requests and CRLs,
  RSA and elliptic curve keys (signatures, encryption, key agreement, encrypted keys), `Cipher` with AES, triple DES and ChaCha20, digests, HMAC, PBKDF2, HKDF, scrypt, `BN` and ASN.1
  - Missing are `PKCS7`, `PKCS12`, OCSP, timestamps, SPKI, `Config`, `Provider`, DH, DSA, Ed25519 and X25519, RSA keys with another exponent than 65537, computing with `EC::Point`, `to_text`, checking
    CRLs in a `Store`, ciphers such as Camellia, and extensions for rare purposes given in words. They raise an error, most of them NotImplementedError, or are not defined
  - A server that chooses the ALPN protocol or the certificate in a callback refuses the connection, and callbacks for sessions are never called
  - A TLS session cannot be read or set, and none is resumed. A server that refuses the certificate of a client closes the connection without saying why
  - Making a PSS signature with a salt of another length than the hash, and `private_decrypt` with PKCS #1 padding, take about 70 ms with a key of 2048 bits, because .NET does not have them. New RSA
    keys need a multiple of 8 bits
  - Several threads can write to one SSLSocket, where CRuby can raise an error. Some error messages differ. Groups of ciphers such as `HIGH` stand for the usual selection
- **`digest`** uses .NET's hash functions, which on Linux need the OpenSSL library (only `RMD160` does not)
- **`rbs prototype rb`** and `rbi` do not work, because they need `RubyVM::AbstractSyntaxTree`
- **`ripper`** works with the parser of Boule, which is Prism, not with CRuby's older one
  - Compared with CRuby over 6,621 files (gems, the standard library, ruby/spec and Boule; 849,000 lines), `Ripper.sexp` and `sexp_raw` differed for one, which has `a === b != c`: CRuby's Ripper does not
    accept that, though CRuby itself does. `Ripper.lex` differed for 192, in the state of 914 of 6 million tokens, all spaces and comments. Other files can have differences that these do not
  - A subclass of `Ripper` gets the same events in the same order as in CRuby, but `Ripper` reads the whole program before the first one. Warnings come with the token that they are about
  - For a program with a syntax error it gets only the tokens and the errors, and there can be more or other errors and other tokens after the first
  - For some errors that CRuby finds only after parsing, such as `def f(a, a)`, `Ripper#parse` returns nil, where CRuby has a tree
  - `Ripper#state` in a parser event can differ, and `yydebug = true` prints nothing. `Prism::BACKEND` is `:FFI` (`:CEXT` in CRuby)
- **`ffi` and `fiddle`**: x64 and arm64 only (Windows only tested in Wine, macOS only on arm64). No `long double`, no `ffi/tools` and no `Fiddle::MemoryView`. The gem's own specs (`test/ffi/run.py
  --spec`): 4982 pass on Linux (also Alpine), of 4996 on CRuby. Fiddle's tests (`--fiddle`, Ruby 3.4.8): 197 of 201 pass, 23 are skipped. The rest need parts of the test harness, or symbols of CRuby itself
- **`Marshal`** reads and writes the same data as CRuby. The messages of Boule's own exceptions are UTF-8, where some of CRuby's are US-ASCII, so the bytes differ
- **`zlib`** is zlib 1.4 rewritten in C#, and compresses to the same bytes. `GzipReader#each_line` and the other `each` methods without a block remember their arguments, which CRuby forgets
- **`coverage`** counts the same as CRuby, also for SimpleCov, with a few exceptions: the Ruby files that come with Boule and code from DLLs are not measured, `when true` in a `case` without a value
  counts once (twice in CRuby), a condition that is always true can have a line or branch that CRuby leaves out, and the methods in the result have another order. SimpleCov's `track_tests`, which is
  off by default, does not work
- **`objspace`** lacks what .NET cannot tell, see [Memory](core-classes.md#memory)
