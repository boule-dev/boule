# Boule.Cli

The command `boule`: Ruby 4 on .NET, with RubyGems and Bundler. **This is a preview.**

```sh
dotnet tool install --global Boule.Cli --prerelease
boule -e 'puts RUBY_DESCRIPTION'
boule app.rb                    # takes the options of CRuby's `ruby`
boule irb                       # an interactive Ruby
boule gem install sinatra       # and all else that `gem` and `bundle` do
boule bundle install
boule build app.rb -o app.dll
```

Installing it needs the .NET 11 SDK. For Linux, macOS and Windows, x64 and arm64. Windows on arm64 and Macs with an Intel CPU are tested with a few programs only. On Alpine Linux gems with C code are not compiled yet.

Gems with C code also need a few programs, such as `clang` and `make`. They work on Linux with glibc 2.38 or newer, macOS with Apple silicon and Windows with x64: [more about gems](https://github.com/boule-dev/boule/blob/main/docs/gems.md#c-extensions).

To run Ruby inside a .NET program use the package `Boule`, and to build Ruby projects (`.rbproj`) `Boule.Sdk`.
