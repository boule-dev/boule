# RBS types are checked

A method with an RBS type checks its arguments and what it returns, each time it is called. A value that does not fit is a `TypeError`:

```ruby
class Cart
  #: (Integer, ?String) -> Integer
  def add(price, note = nil) = @sum = (@sum || 0) + price
end

Cart.new.add("3")     # add: price has to be Integer, not String (TypeError)
```

To CRuby such types are comments. A program whose types are wrong runs there and raises an error in Boule. To turn the checks off:

| | |
|---|---|
| Ruby project | `<RbsChecks>false</RbsChecks>` in the `.rbproj` |
| command line | `boule run --no-rbs-checks app.rb`, `boule build --no-rbs-checks app.rb` |
| .NET program | `RubyEngine.Shared.RbsChecks = false` before it loads any Ruby code |

Gems are checked like the program itself. If the types of one are wrong, leave out only that gem. The `TypeError` names the gem and has the lines to paste:

| | |
|---|---|
| Ruby project | `<ItemGroup><RbsUncheckedGem Include="cart" /></ItemGroup>` in the `.rbproj`, one for each gem |
| command line | `boule run --no-rbs-checks=cart app.rb`, once for each gem. `boule build --library` has the option, too |

A .NET program that loads the source of a gem while it runs, not from a DLL, can only turn all checks off.

Boule itself leaves out gems that would not do their work otherwise, whatever the options say. The list is `WrongTypes.cs` in `src/Boule.Verneuil`:

| Gem | Why |
|---|---|
| `prism` (seen in 2.3.0) | The types leave out `ErrorRecoveryNode`, which stands for the wrong part of a program with a syntax error. `irb` also calls a visitor with a node that does not fit the type |

If only a few types of a gem are wrong, Boule uses the right ones in their place and checks everything else. A version of the gem with another type for the method is checked by its own:

| Gem | Methods |
|---|---|
| `zeitwerk` 2.7.3 to 2.8.4 | seven, such as `actual_roots`, without which Rails does not start. [Corrected](https://github.com/fxn/zeitwerk/pull/347) for the version after 2.8.4 |

The name for the options is that of the gem, as in the Gemfile, and has to be the whole name: `rack` does not include `rack-test`, nor other gems that `rack` needs. A gem that the
program does not use does not matter. Boule knows the name of a gem from Bundler or RubyGems, also with `path:` and `git:`. If a program adds a
gem to `$LOAD_PATH` itself, the directory has to be named as RubyGems (`gems/rack-3.2.4`) or Bundler (`bundler/gems/rack-0123456789ab`) does.
Programs that another one starts do not get its options, as in CRuby. Put them into `RUBYOPT` for that, for example for `boule bundle exec`:
`RUBYOPT=--no-rbs-checks=cart`.

A DLL keeps what was chosen when it was built, which covers all files that are compiled, packed gems too. The DLL of `boule build app.rb` only contains
that one file, so what it requires is checked unless `boule run app.dll` gets the option. Boule's own standard library is never checked.

## Which types count

[Inline comments](https://github.com/ruby/rbs/blob/master/docs/inline.md) of a `def`: `#: (String) -> Integer` or `# @rbs` directly above it, or
`#: Integer` behind it for what it returns. A `#:` can go on in lines that start with `#|`, as in Sorbet. `# @rbs skip` leaves a method out. Files in `sig/` are not read, and neither are types of
attributes, variables, constants and blocks.

A comment that is no valid type, or does not fit the parameters, is a warning (BOULE0006 in a `.rbproj`), and the method has no checks. Those of gems are only shown if `$VERBOSE` was set to true before, and never in a build. The names in
`(Integer price, String note)` may differ from those of the parameters, but not name another one: then the type is probably out of date.
RDoc's `#:nodoc:` and the like are no types, and neither is `# @rbs override`.

## What fits

- A class or module: its instances and those of subclasses, as with `is_a?`. An Integer is no `Float`, and nil only fits `T?`, `nil` and
  unions with it. An Integer or a Float always fits the type of that name, even where the program has a class of its own with the name.
- `Array[Integer]`: any Array. The elements are not looked at, as that would take long and they can change later. The same goes for all other type
  arguments, for tuples (`[Integer, String]`, an Array), records (a Hash) and `^(Integer) -> String` (a Proc).
- Literals such as `:left | :right`, `singleton(Foo)`, `self`, `instance` and `bool` are compared as they are.
- `untyped`, `void`, `top`, type parameters (`# @rbs generic T` or `#: [T]` above the class), interfaces (`_Each[T]`) and aliases (`string`) fit everything. The last three only exist in RBS.
- .NET types: objects of that type, and Ruby values that Boule converts to it.
- A class that does not exist when the method is called has no instances, so nothing fits. The same goes for one that an `autoload` has not
  loaded yet. The check does not load it.
  In an installed gem, a type that does not exist fits everything instead, so only that parameter or result is not checked.
  Once the class exists, it is. If `$VERBOSE` is true (`-w`), there is one warning for each such place, when a value first
  gets there. A class that waits for its `autoload` exists. Gems with `path:` count as part of the project, unless they are
  packed into a DLL.

`*args: Integer` is about each argument, `**options` about each value. A default value is not checked, only what a caller passes.
A block that the type requires has to be given if the method names it (`&block`); otherwise `yield` complains as always.
With several signatures each value has to fit one of them, but not all the same one.
