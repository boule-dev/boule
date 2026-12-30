# Third-party notices

The build takes many Ruby files of Boule's standard library from the gems that `eng/gems/gems.json` lists, and puts the licence files of each gem into
`licenses/<gem>` next to the compiled Boule and in the NuGet package. Two have none in their gems: forwardable is a part of Ruby, under [the same license](#ruby), and for minitest see [below](#minitest).

## minitest

[minitest](https://github.com/minitest/minitest) 6.0.0 has its license in its README, which is not included:

> Copyright (c) Ryan Davis, seattle.rb
>
> Permission is hereby granted, free of charge, to any person obtaining
> a copy of this software and associated documentation files (the
> 'Software'), to deal in the Software without restriction, including
> without limitation the rights to use, copy, modify, merge, publish,
> distribute, sublicense, and/or sell copies of the Software, and to
> permit persons to whom the Software is furnished to do so, subject to
> the following conditions:
>
> The above copyright notice and this permission notice shall be
> included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED 'AS IS', WITHOUT WARRANTY OF ANY KIND,
> EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
> IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
> CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
> TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
> SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Prism

`src/Boule.Verneuil/Ast.g.cs` is generated from the `config.yml` of [Prism](https://github.com/ruby/prism) 1.8.2, and
`eng/build-prism.sh` builds the `libprism` library that ships with Boule. The build adds
its Ruby files from the gem, unchanged. `lib/prism/ffi.rb` there is partly from the same version. The files in `lib/ripper` except `events.rb` and `pattern.rb` are from
Prism 2.3.0, with changes, and `lib/boule/syntax/nodes.rb` is generated from the `config.yml` of 1.8.2. Prism is distributed under this license. Its first line is the one in 1.8.2, the second the one in 2.3.0:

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

## Rilica and musl

The C extension of the gem `rbs`, `bundled/gems/rbs-3.10.0/lib/rbs_extension.so.dll`, is compiled with [Rilica](https://github.com/mayuki/Rilica). It and all other C extensions use two of its assemblies,
`Rilica.Runtime.dll` and `Rilica.LinuxSyscalls.dll`, which are distributed under this license:

> MIT License
>
> Copyright (c) 2026 Mayuki Sawatari
>
> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all
> copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

It also contains parts of the C library [musl](https://musl.libc.org), which is distributed under this one:

> Copyright © 2005-2020 Rich Felker, et al.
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
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
> IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
> CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
> TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
> SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## fpconv

`src/Boule.StandardLibrary/JsonDigits.cs` follows `fpconv.c` of the [json](https://github.com/ruby/json) gem 2.18.3, which is from
[fpconv](https://github.com/night-shift/fpconv). It is distributed under this license:

> Boost Software License - Version 1.0 - August 17th, 2003
>
> Permission is hereby granted, free of charge, to any person or organization
> obtaining a copy of the software and accompanying documentation covered by
> this license (the "Software") to use, reproduce, display, distribute,
> execute, and transmit the Software, and to prepare derivative works of the
> Software, and to permit third-parties to whom the Software is furnished to
> do so, all subject to the following:
>
> The copyright notices in the Software and this entire statement, including
> the above license grant, this restriction and the following disclaimer,
> must be included in all copies of the Software, in whole or in part, and
> all derivative works of the Software, unless such copies or derivative
> works are solely in the form of machine-executable object code generated by
> a source language processor.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE, TITLE AND NON-INFRINGEMENT. IN NO EVENT
> SHALL THE COPYRIGHT HOLDERS OR ANYONE DISTRIBUTING THE SOFTWARE BE LIABLE
> FOR ANY DAMAGES OR OTHER LIABILITY, WHETHER IN CONTRACT, TORT OR OTHERWISE,
> ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
> DEALINGS IN THE SOFTWARE.

## ffi

Boule contains the Ruby files of the [ffi](https://github.com/ffi/ffi) gem 1.17.4, with small changes that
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

Boule contains the Ruby files of [Fiddle](https://github.com/ruby/fiddle) 1.1.8, the version that comes with Ruby 4.0.10,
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
[libyaml](https://github.com/yaml/libyaml) 0.2.6. The Ruby files of psych are from the gem, unchanged, and `Psych.cs`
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

## Tables for encodings

`src/Boule.Runtime/Core/Transcoders.bin` is generated from the conversion tables of Ruby 4.0.10 (`enc/trans`). Ruby made them from tables of others, which
have these notices.

GB 2312 and GB 12345:

> This mapping data was created from files provided by Unicode, Inc. (The Unicode Consortium). The files were used to create a product supporting Unicode, as explicitly permitted in the files' copyright notices. Please note that Unicode, Inc. never made any claims as to fitness of these files for any particular purpose, and has ceased to publish the files many years ago.

JIS X 0201, JIS X 0208 and JIS X 0212:

> © 2015 Unicode®, Inc.
>
> For terms of use, see http://www.unicode.org/terms_of_use.html

JIS X 0213:

> Copyright (C) 2001 earthian@tama.or.jp, All Rights Reserved.
> Copyright (C) 2001 I'O, All Rights Reserved.
> Copyright (C) 2006 Project X0213, All Rights Reserved.
> You can use, modify, distribute this table freely.

Big5 and Big5-HKSCS:

> Copyright (C) 2001-2005, International Business Machines Corporation and others. All Rights Reserved.

## Ruby

The files in `src/Boule.StandardLibrary/cruby` are copied from [Ruby](https://github.com/ruby/ruby) 4.0.10 by `eng/update-stdlib.sh`,
unchanged. The gems that the build adds, except those named elsewhere in this file, are parts of Ruby, too; `timeout` has a change that
Ruby 4.0.10 made (`eng/gems/patches/timeout.patch`). Files in `src/Boule.StandardLibrary/lib` that are based on Ruby's say so at the top.

These files follow C files of Ruby 4.0. There is a line for each subject, sorted by name, so that new ones do not all go to the same place.

In `src/Boule.Runtime/Core`:

- `ComplexParser.cs`: `complex.c`
- `Glob.cs`: `dir.c`
- `MarshalWriter.cs`, `MarshalReader.cs`, `MarshalMethods.cs`: `marshal.c`
- `MathMethods.cs`: `math.c`
- `Strftime.cs`: `strftime.c`
- `Time.cs`: `time.c`
- `Transcoder.cs`, `TranscoderState.cs`, `Converter.cs`, `ConverterMethods.cs`: `transcode.c` and `enc/trans/*.trans`

In `src/Boule.Cli`:

- `RubyOptions.cs`: `ruby.c`

In `src/Boule.StandardLibrary`:

- `Date.cs`, `DateFormat.cs`, `DateReader.cs`, `lib/date_core.so.rb`, `lib/boule/date_parser.rb`: `date_core.c`, `date_strftime.c`, `date_strptime.c`, `date_parse.c` and `zonetab.list`
- `Digest.cs`, `lib/digest.so.rb`, `lib/digest/bubblebabble.rb`: `digest.c` and `bubblebabble.c`
- `Escapes.cs`: `ext/cgi/escape/escape.c` and `ext/erb/escape/escape.c`
- `Etc.cs`, `lib/etc.so.rb`: `ext/etc/etc.c`
- `JsonParser.cs`, `JsonGenerator.cs`: `parser.c` and `generator.c` of json
- `OpenSsl.cs`, `Keys.cs`, `Ciphers.cs`, `Tls.cs`, `lib/openssl.so.rb`, the files in `lib/boule/openssl`: `ext/openssl`
- `Sockets.cs`, `SocketNames.cs`, `lib/socket.so.rb`: `ext/socket`
- `StringIO.cs`: `stringio.c`
- `StringScanner.cs`: `strscan.c`
- `Zlib.cs`, `ZlibStream.cs`, `GzipFile.cs`, `lib/zlib.so.rb`: `zlib.c`

Ruby is distributed under its own license and this one:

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

The files of [openssl](https://github.com/ruby/openssl) 4.0.2 that the build adds and what follows its `ext/openssl` are copyright (C) 2000-2002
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

The build adds the Ruby files of the gem
[bigdecimal](https://github.com/ruby/bigdecimal) 4.0.1, unchanged. `BigDecimal.cs` and `Decimal.cs` in `src/Boule.StandardLibrary` follow its
`bigdecimal.c`. It is copyright (C) 2002 by Shigeo Kobayashi and distributed under Ruby's license and the one above.

## logger, ostruct, pstore

The build adds the Ruby files of the gems
[logger](https://github.com/ruby/logger) 1.7.0, copyright (C) 2000-2003, 2005, 2008, 2011 by NAKAMURA, Hiroshi,
[ostruct](https://github.com/ruby/ostruct) 0.6.3 and [pstore](https://github.com/ruby/pstore) 0.2.1, unchanged. All are distributed under Ruby's license and the one above for Ruby's files.

## RubyGems

The build adds all of [RubyGems](https://github.com/ruby/rubygems) and Bundler 4.0.20 from the gem `rubygems-update`, unchanged. RubyGems is copyright (c) Chad Fowler,
Rich Kilmer, Jim Weirich and others, and distributed under Ruby's license or the MIT license.

`eng/update-stdlib.sh` copies the programs in `src/Boule.StandardLibrary/rubygems` from Ruby 4.0.10 and changes only their first lines. The files in `specifications` there come from the gems they describe. Portions of Bundler are copyright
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

## did_you_mean, error_highlight, syntax_suggest

The build adds the Ruby files of the gems [did_you_mean](https://github.com/ruby/did_you_mean) 2.0.0, copyright (c) 2014-2016 Yuki Nishijima,
[error_highlight](https://github.com/ruby/error_highlight) 0.7.2, copyright (c) 2021 Yusuke Endoh, and
[syntax_suggest](https://github.com/ruby/syntax_suggest) 2.0.3, copyright (c) 2020 schneems, with one line changed in each. All are distributed under the MIT license, which is in
`licenses` next to the compiled Boule.

## pty

`src/Boule.StandardLibrary/Pty.cs` and `lib/pty.rb` there follow `ext/pty/pty.c` of [Ruby](https://github.com/ruby/ruby) 4.0.10, which has this notice:

> (c) Copyright 1998 by Akinori Ito.
>
> This software may be redistributed freely for this purpose, in full
> or in part, provided that this entire copyright notice is included
> on any copies of this software and applications and derivations thereof.
>
> This software is provided on an "as is" basis, without warranty of any
> kind, either expressed or implied, as to any matter including, but not
> limited to warranty of fitness of purpose, or merchantability, or
> results obtained from use of this software.

## .NET

Boule comes with `System.Reflection.MetadataLoadContext.dll` of [.NET](https://github.com/dotnet/runtime), which is distributed under the MIT license:

> Copyright (c) .NET Foundation and Contributors
>
> All rights reserved.
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Zig and mingw-w64

`eng/build-native.sh` builds the C libraries of the packages with [Zig](https://ziglang.org), which links parts of its own runtime library into them. Zig is distributed under the MIT license,
the same text as [that of .NET](#net), with this notice:

> Copyright (c) Zig contributors

The libraries for Windows also have the start code of [mingw-w64](https://www.mingw-w64.org), under this license:

> With exception of certain parts that are prominently marked as being
> in the Public Domain, BSD, or LGPL this Software is provided under the
> Zope Public License (ZPL) Version 2.1.
>
> Copyright (c) 2009 - 2013 by the mingw-w64 project
>
> See the AUTHORS file for the list of contributors to the mingw-w64 project.
>
> This license has been certified as open source. It has also been designated
> as GPL compatible by the Free Software Foundation (FSF).
>
> Redistribution and use in source and binary forms, with or without
> modification, are permitted provided that the following conditions are met:
>
>    1. Redistributions in source code must retain the accompanying copyright
>       notice, this list of conditions, and the following disclaimer.
>    2. Redistributions in binary form must reproduce the accompanying
>       copyright notice, this list of conditions, and the following disclaimer
>       in the documentation and/or other materials provided with the
>       distribution.
>    3. Names of the copyright holders must not be used to endorse or promote
>       products derived from this software without prior written permission
>       from the copyright holders.
>    4. The right to distribute this software or to use it for any purpose does
>       not give you the right to use Servicemarks (sm) or Trademarks (tm) of
>       the copyright holders.  Use of them is covered by separate agreement
>       with the copyright holders.
>    5. If any files are modified, you must cause the modified files to carry
>       prominent notices stating that you changed the files and the date of
>       any change.
>
> Disclaimer
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS ``AS IS'' AND ANY EXPRESSED
> OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES
> OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO
> EVENT SHALL THE COPYRIGHT HOLDERS BE LIABLE FOR ANY DIRECT, INDIRECT,
> INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
> LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA,
> OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
> LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
> NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE,
> EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
