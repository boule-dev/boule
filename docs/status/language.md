# Language, classes and the command

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Language, eval and bindings

- Syntax errors and warnings follow CRuby. A Symbol literal whose interpolated parts are all literals is only checked when it runs. There is no
  deprecation warning for a String literal that is changed
- `block_given?` works under its own name and as `Kernel.block_given?`, but not through `alias` or `send`, or with `self.` in front
- Code for `eval`, `instance_eval` and the like sees no local variables if only running the program tells that it is code: `send(name, code)` with a name that is not a literal, or an alias of `eval`
  that another file made. Constants, `@@a` and `def` are right there, but `return` is a LocalJumpError. In a block of `define_method`, `yield` in such a string is a LocalJumpError, too, where CRuby
  has a SyntaxError
- `Module.nesting` in a string for `instance_eval` begins with the singleton class of the object, in CRuby with its class
- `Proc#binding` knows only the variables that some block uses, and `$~` only if the method mentions it, unless the file with the block calls `binding` on something, too. A block given to `each`,
  `map` or the like never has the others, also if an `each` of the program returns it. A `return` evaluated in it is always a LocalJumpError
- `Binding#local_variable_set` refuses names that are keywords
- In a program made by `boule build`, `DATA` is a StringIO and has no `path`; for the DLL of a single file (`boule build x.rb`) it is a File as long as the source is still where it was. Without the
  source (that DLL alone, or `EmbedRubySource` false) `DATA.pos` counts from the `__END__` line, and `rewind` goes there. `DATA.lineno` is 0 in a program from standard input, in CRuby the line
- The DLL of a single file keeps the path that `boule build` got as its `__FILE__`
- Refinements:
  - `Module.used_refinements` lists each one once, where CRuby repeats those of the scopes around
  - A Proc from `:name.to_proc` sees the refinements of the place that made it, in CRuby those of the place that calls it
  - Where refinements are active, `&:name` refuses protected methods, which CRuby allows there
  - After `public :m` in a refinement, calls go to the method that `m` was then
  - `import_methods` cannot take a method from a DLL made by `boule build` (it needs the source), unless the method is in a file that calls `import_methods` or in code that refinements can
    reach. It cannot take any with `BOULE_EAGER`
  - `using` through a name that is only known at run time, as in `send(name, M)`, raises NotImplementedError

## Classes and methods

- `method(:private).call` does not act on the methods after it
- `source_location` of builtin methods that both CRuby and Boule write in Ruby, such as `Kernel#tap`, is a line in Boule's own `<internal:prelude>`. Others that CRuby writes in Ruby, such as
  `Array#first`, have none. An attribute knows where it was defined only if `attr_reader` and the like were called without a receiver other than `self`
- A constant after `deprecate_constant` warns once for each line that uses it, where CRuby warns once for each place in the line
- Methods, blocks and files can have any length, but only 65,535 variables that blocks or `binding` use; more are a StandardError (TypeLoadException). Code nested more than about 22,000 levels deep is a
  SystemStackError when it is loaded
- A recursion that never ends gets deeper than in CRuby before its SystemStackError, but at most about 100,000 methods deep. Methods that Boule has in C# count as well, so through blocks of `sort` it is about 11,000 levels. Methods with hundreds of
  local variables get less deep, and so do Threads. The error mostly comes within a second, but if each level is an `eval` of a new string
  that has to be compiled, such as one with a `while`, it takes 1.4 ms for each. An error through 2,000 levels of `sort` takes over 10 s if the Fiber was suspended inside of them. A recursion through the comparison of .NET's `List<T>.Sort` ends the program instead
- With `-w`, a block that may be ignored gets a warning although a method of the same name uses its block, if that one is in another file and never defined. CRuby shows none then
- `self[0], self[1] = 5, 6` can call a private `[]=`, which is a NoMethodError in CRuby
- Implicit conversions, `==`, `hash` and the like of the program are now and then called once more or once less than in CRuby, for example by `grep`, `tally` and `divmod`

## Backtraces and error messages

- These builtin methods have no line of their own, because one piece of C# makes several of them: most of `Math` (`sin`, `exp`, but not `sqrt` and `log`), `upcase` and its relatives, and what `attr_reader` and the like define
- Methods that CRuby hides or shows in another way: `"" << x`, `[1][nil]` and `h[1]` with a default block have a line. `Array.new` and `Class#new`
  with a block have none, and `max`, `min` and `minmax` have none for the `each` that they call, nor has `sum` without a block, such as that of an Enumerator or a Struct; `(1..2).sum` shows as `Range#sum`. A copy that `module_function` made is `M#foo`, not `M.foo`
- In a method called from a `rescue`, or from an `ensure` after an error, `caller(2)` begins one level further out than in CRuby, which counts the `rescue` as a level of its own
  ([why](../architecture.md#line-numbers-and-backtraces))
- An error in code for `eval` lacks the frame of `Kernel#eval` if it is a syntax error
- The report of an error that nobody rescues lacks the method that waited for a Fiber scheduler, unless the program asks for a backtrace somewhere
- `did_you_mean`, `error_highlight` and `syntax_suggest` are CRuby's, but are loaded when the first message is shown. Before that, `NameError.ancestors` and `Gem.loaded_specs` do not have them. A .NET
  program that embeds Ruby does not get them, and in DLLs made by older versions of Boule nothing is marked

## TracePoint and set_trace_func

All events, targets and `binding` work. `set_trace_func` is built on it and has the same differences; `Thread#set_trace_func` and `add_trace_func` are missing. A TracePoint costs nothing while it is off,
except in files that mention `TracePoint`, where blocks at the top level are slower. Different from CRuby:

- `line`, `b_call` and `b_return` are missing in code that already runs when the TracePoint is enabled, unless its file mentions `TracePoint`; the next call of a method has them. They are also missing
  in files of a DLL without its Ruby source (`EmbedRubySource` false) that do not mention it, where a target is a NotImplementedError, and in methods of a DLL that see refinements
- A block that a method gets and returns as a Proc cannot be a target, unless it is a lambda or made with `proc`
- `binding` is nil for `c_call`, `raise`, `rescue`, `class` and `end`, and `self` is not known for `raise`, `rescue` and `fiber_switch`
- `c_call` is for all methods that Boule comes with, also those that CRuby writes in Ruby. Calls that are compiled to something else give no event: operators of numbers, `[]` of an Array,
  `block_given?`, `binding`, `eval`, `send` and `__id__`. The gem `power_assert` works without them ([gems](../gems.md#while-a-program-runs))
- In about 1 of 60 random programs a `line` or `return` event differs, mostly for unusual code such as `nil&.x`
- `caller` in the block lacks the method that is called. An error raised at `thread_end` is lost. After a SystemStackError some `return` events are missing
- For `c_call`, asking for `lineno` or `path` takes about 11 us, 30 times as long as in CRuby

## Debugging

- The gem `debug` works, in irb and in editors, too: [what is different](../gems.md#debug)
- .NET debuggers: this is tested with netcoredbg only, not with Visual Studio or the C# extension's debugger. Variables captured by a block appear under `captured` or `this.e` with a `v_` prefix, and netcoredbg
  shows a value's Ruby form in its `Inspect` member

## The command

- It takes the options of `ruby` except `-y`, `--dump` and `--copyright`
- `--debug` is Boule's own, for debuggers; `-d` sets `$DEBUG`, but does not show each exception
- Options for CRuby's JIT are ignored, also wrong ones
- A few errors that come before the program runs start with its name instead of `boule:`
- `RbConfig.ruby` is the program `boule`, which needs `run` before a file that has the name of a command
