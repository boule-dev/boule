# Third-party notices

## Prism

`src/Boule.Verneuil/Ast.g.cs` is generated from the `config.yml` of [Prism](https://github.com/ruby/prism) 1.8.2, and
`eng/build-prism.sh` builds the `libprism` library that ships with Boule. `src/Boule.StandardLibrary/cruby/prism.rb` and `cruby/prism` there are
its Ruby files, unchanged. `lib/prism/ffi.rb` there is partly from the same version. The files in `lib/ripper` except `events.rb`, `pattern.rb` and `syntax.rb` are from
Prism 2.3.0, with changes, and `nodes.rb` there is generated from the `config.yml` of 1.8.2. Prism is distributed under this license. Its first line is the one in 1.8.2, the second the one in 2.3.0:

> Copyright 2022-present, Shopify Inc.
> Copyright 2022-present, Ruby developers
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## RBS

`src/Boule.Verneuil/RbsSchema.g.cs` is generated from the `config.yml` of [RBS](https://github.com/ruby/rbs) 4.4.0, and
`eng/build-rbs.sh` builds the `librbs` library that ships with Boule. RBS is available under the Ruby license or this one, which
Boule uses:

> Copyright (C) 2019 Soutaro Matsumoto. All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions
> are met:
> 1. Redistributions of source code must retain the above copyright
> notice, this list of conditions and the following disclaimer.
> 2. Redistributions in binary form must reproduce the above copyright
> notice, this list of conditions and the following disclaimer in the
> documentation and/or other materials provided with the distribution.
>
> THIS SOFTWARE IS PROVIDED BY THE AUTHOR AND CONTRIBUTORS ``AS IS'' AND
> ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
> IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
> ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR OR CONTRIBUTORS BE LIABLE
> FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
> DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS
> OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
> HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
> LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
> OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
> SUCH DAMAGE.

## ffi

`src/Boule.StandardLibrary/ffi` has the Ruby files of the [ffi](https://github.com/ffi/ffi) gem 1.17.4, with small changes that
[architecture.md](docs/architecture.md#ffi) lists. They are distributed under this license:

> Copyright (c) 2008-2016, Ruby FFI project contributors
> All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions are met:
>     - Redistributions of source code must retain the above copyright
>       notice, this list of conditions and the following disclaimer.
>     - Redistributions in binary form must reproduce the above copyright
>       notice, this list of conditions and the following disclaimer in the
>       documentation and/or other materials provided with the distribution.
>     - Neither the name of the Ruby FFI project nor the
>       names of its contributors may be used to endorse or promote products
>       derived from this software without specific prior written permission.
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
> ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
> WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
> DISCLAIMED. IN NO EVENT SHALL <COPYRIGHT HOLDER> BE LIABLE FOR ANY
> DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
> (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
> LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
> ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
> (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
> SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Fiddle

`src/Boule.StandardLibrary/fiddle` has the Ruby files of [Fiddle](https://github.com/ruby/fiddle) 1.1.8, the version that comes with Ruby 4.0.10,
with small changes that [architecture.md](docs/architecture.md#ffi) lists. Fiddle is available under the Ruby license or this one, which Boule uses:

> Copyright (C) 1993-2013 Yukihiro Matsumoto. All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions
> are met:
> 1. Redistributions of source code must retain the above copyright
>    notice, this list of conditions and the following disclaimer.
> 2. Redistributions in binary form must reproduce the above copyright
>    notice, this list of conditions and the following disclaimer in the
>    documentation and/or other materials provided with the distribution.
>
> THIS SOFTWARE IS PROVIDED BY THE AUTHOR AND CONTRIBUTORS ``AS IS'' AND
> ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
> IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
> ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR OR CONTRIBUTORS BE LIABLE
> FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
> DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS
> OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
> HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
> LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
> OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
> SUCH DAMAGE.

## psych and libyaml

`YamlScanner.cs`, `YamlParser.cs` and `YamlEmitter.cs` in `src/Boule.StandardLibrary` follow
[libyaml](https://github.com/yaml/libyaml) 0.2.6. `cruby/psych.rb` and `cruby/psych` there are Ruby's psych, unchanged, and `Psych.cs`
follows its C files. Both are distributed under this license:

> Copyright (c) 2017-2020 Ingy döt Net\
> Copyright (c) 2006-2016 Kirill Simonov\
> Copyright (c) 2009 Aaron Patterson, et al. (psych)
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Unicode data

`src/Boule.Runtime/Core/NormalizationData.g.cs` is generated from the normalization tables of Ruby 4.0.10, and
`src/Boule.Loupe/UnicodeProperties.bin` from its table of character properties. Both are derived from the Unicode Character Database 17.0.0. The data files are distributed under this license:

> UNICODE LICENSE V3
>
> COPYRIGHT AND PERMISSION NOTICE
>
> Copyright © 1991-2023 Unicode, Inc.
>
> NOTICE TO USER: Carefully read the following legal agreement. BY DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of data files and any associated documentation (the "Data Files") or software and any associated documentation (the "Software") to deal in the Data Files or Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, and/or sell copies of the Data Files or Software, and to permit persons to whom the Data Files or Software are furnished to do so, provided that either (a) this copyright and permission notice appear with all copies of the Data Files or Software, or (b) this copyright and permission notice appear in associated Documentation.
>
> THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF THIRD PARTY RIGHTS.
>
> IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES, OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA FILES OR SOFTWARE.
>
> Except as contained in this notice, the name of a copyright holder shall not be used in advertising or otherwise to promote the sale, use or other dealings in these Data Files or Software without prior written authorization of the copyright holder.

## Onigmo

The parser in `src/Boule.Loupe/Loupe.cs` follows `regparse.c` of [Onigmo](https://github.com/k-takata/Onigmo), as Ruby 4.0.10 has it, for character
classes, nested repeat operators and warnings, and its loops follow `regexec.c`. Onigmo is distributed under this license:

> Copyright (c) 2002-2008  K.Kosako  <sndgk393 AT ybb DOT ne DOT jp>
> Copyright (c) 2011-2016  K.Takata  <kentkt AT csc DOT jp>
> All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions
> are met:
> 1. Redistributions of source code must retain the above copyright
> notice, this list of conditions and the following disclaimer.
> 2. Redistributions in binary form must reproduce the above copyright
> notice, this list of conditions and the following disclaimer in the
> documentation and/or other materials provided with the distribution.
>
> THIS SOFTWARE IS PROVIDED BY THE AUTHOR AND CONTRIBUTORS ``AS IS'' AND
> ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
> IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
> ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR OR CONTRIBUTORS BE LIABLE
> FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
> DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS
> OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
> HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
> LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
> OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
> SUCH DAMAGE.

## Ruby

The files in `src/Boule.StandardLibrary/cruby` are copied from [Ruby](https://github.com/ruby/ruby) 4.0.10 by `eng/update-stdlib.sh`,
unchanged. Files in `src/Boule.StandardLibrary/lib` that are based on Ruby's say so at the top.

`src/Boule.Runtime/Core/Glob.cs` follows `dir.c` of [Ruby](https://github.com/ruby/ruby) 4.0, `StringIO.cs`,
`StringScanner.cs`, `JsonParser.cs` and `JsonGenerator.cs` in `src/Boule.StandardLibrary` follow `stringio.c`, `strscan.c`, and `parser.c`
and `generator.c` of json, `Zlib.cs`, `ZlibStream.cs`, `GzipFile.cs` and `lib/zlib.rb` follow `zlib.c`, `Sockets.cs`, `SocketNames.cs` and `lib/socket.so.rb` follow `ext/socket`, `OpenSsl.cs`, `Keys.cs`, `Ciphers.cs`, `Tls.cs`, `lib/openssl.so.rb` and
the files in `lib/boule/openssl` follow `ext/openssl`, `src/Boule.Cli/RubyOptions.cs` follows `ruby.c`, `Digest.cs`, `lib/digest.so.rb` and
`lib/digest/bubblebabble.rb` follow `digest.c` and `bubblebabble.c`, `Date.cs`, `DateFormat.cs`,
`DateReader.cs`, `lib/date_core.rb` and `lib/boule/date_parser.rb` there follow `date_core.c`, `date_strftime.c`,
`date_strptime.c`, `date_parse.c` and `zonetab.list`, and in `Core` `Strftime.cs`, `Time.cs`, `MathMethods.cs`,
`MarshalWriter.cs`, `MarshalReader.cs` and `MarshalMethods.cs` follow `strftime.c`, `time.c`, `math.c` and `marshal.c`. Ruby is distributed under its own license and this one:

> Copyright (C) 1993-2013 Yukihiro Matsumoto. All rights reserved.
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions
> are met:
> 1. Redistributions of source code must retain the above copyright
>    notice, this list of conditions and the following disclaimer.
> 2. Redistributions in binary form must reproduce the above copyright
>    notice, this list of conditions and the following disclaimer in the
>    documentation and/or other materials provided with the distribution.
>
> THIS SOFTWARE IS PROVIDED BY THE AUTHOR AND CONTRIBUTORS ``AS IS'' AND
> ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
> IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
> ARE DISCLAIMED.  IN NO EVENT SHALL THE AUTHOR OR CONTRIBUTORS BE LIABLE
> FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
> DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS
> OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
> HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
> LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
> OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
> SUCH DAMAGE.

## openssl

The files of [openssl](https://github.com/ruby/openssl) 4.0.2 in `src/Boule.StandardLibrary/cruby` and what follows its `ext/openssl` are copyright (C) 2000-2002
by GOTOU Yuuzou, 2001-2002 by Michal Rokos, 2001-2007 by Technorama Ltd. and others, and distributed under Ruby's license and the one above.

## BearSSL

`GHash` in `src/Boule.StandardLibrary/Ciphers.cs` follows `ghash_ctmul64.c` of [BearSSL](https://bearssl.org) 0.6:

> Copyright (c) 2016 Thomas Pornin <pornin@bolet.org>
>
> Permission is hereby granted, free of charge, to any person obtaining
> a copy of this software and associated documentation files (the
> "Software"), to deal in the Software without restriction, including
> without limitation the rights to use, copy, modify, merge, publish,
> distribute, sublicense, and/or sell copies of the Software, and to
> permit persons to whom the Software is furnished to do so, subject to
> the following conditions:
>
> The above copyright notice and this permission notice shall be
> included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
> EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
> NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS
> BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN
> ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
> CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

## bigdecimal

`src/Boule.StandardLibrary/cruby/bigdecimal.rb` and the files in `cruby/bigdecimal` are copied from the gem
[bigdecimal](https://github.com/ruby/bigdecimal) 4.0.1, unchanged. `BigDecimal.cs` and `Decimal.cs` in `src/Boule.StandardLibrary` follow its
`bigdecimal.c`. It is copyright (C) 2002 by Shigeo Kobayashi and distributed under Ruby's license and the one above.

## logger, ostruct, pstore

`src/Boule.StandardLibrary/cruby/logger.rb`, the files in `cruby/logger`, `cruby/ostruct.rb` and `cruby/pstore.rb` are copied from the gems
[logger](https://github.com/ruby/logger) 1.7.0, copyright (C) 2000-2003, 2005, 2008, 2011 by NAKAMURA, Hiroshi,
[ostruct](https://github.com/ruby/ostruct) 0.6.3 and [pstore](https://github.com/ruby/pstore) 0.2.1, unchanged. All are distributed under Ruby's license and the one above for Ruby's files.

## RubyGems

The files in `src/Boule.StandardLibrary/cruby/rubygems` are copied from [RubyGems](https://github.com/ruby/rubygems) 4.0 as Ruby 4.0.10 has them, unchanged. It is copyright (c) Chad Fowler,
Rich Kilmer, Jim Weirich and others, and distributed under Ruby's license or the MIT license.

`src/Boule.StandardLibrary/rubygems` has all of RubyGems and [Bundler](https://github.com/ruby/rubygems) 4.0.20 as in Ruby 4.0.10. `eng/update-stdlib.sh` copies them; it changes only
the first lines of the programs in `bin` and `exe`. The files in `specifications` come from the gems they describe. Portions of Bundler are copyright
(c) 2010-2019 André Arko and (c) 2009 Engine Yard, and it is distributed under the MIT license below. The directories `vendor` contain parts of Ruby (see above), and these libraries, also under the MIT license:

- [connection_pool](https://github.com/mperham/connection_pool) 2.5.4, copyright (c) 2011 Mike Perham
- [net-http-persistent](https://github.com/drbrain/net-http-persistent) 4.0.6, copyright (c) Eric Hodel, Aaron Patterson
- [pub_grub](https://github.com/jhawthorn/pub_grub) 0.5.0, copyright (c) 2018 John Hawthorn
- [thor](https://github.com/rails/thor) 1.4.0, copyright (c) 2008 Yehuda Katz, Eric Hodel, et al.
- [Molinillo](https://github.com/CocoaPods/Molinillo) 0.8.0, copyright (c) 2014 Samuel E. Giddins

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## zlib

The files in `src/Boule.StandardLibrary/Compression` are [zlib](https://zlib.net) 1.4 (`deflate.c`, `trees.c`, `inflate.c`, `inftrees.c`, `inffast.c`,
`crc32.c` and `adler32.c`) rewritten in C#. They are an altered version and not the original software. zlib is distributed under this license:

> (C) 1995-2026 Jean-loup Gailly and Mark Adler
>
> This software is provided 'as-is', without any express or implied
> warranty.  In no event will the authors be held liable for any damages
> arising from the use of this software.
>
> Permission is granted to anyone to use this software for any purpose,
> including commercial applications, and to alter it and redistribute it
> freely, subject to the following restrictions:
>
> 1. The origin of this software must not be misrepresented; you must not
>    claim that you wrote the original software. If you use this software
>    in a product, an acknowledgment in the product documentation would be
>    appreciated but is not required.
> 2. Altered source versions must be plainly marked as such, and must not be
>    misrepresented as being the original software.
> 3. This notice may not be removed or altered from any source distribution.
>
> Jean-loup Gailly        Mark Adler
> jloup@gzip.org          madler@alumni.caltech.edu
