# Language, classes and the command

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Language, eval and bindings

- Syntax errors and warnings follow CRuby, but without colours on a terminal. A Symbol literal whose interpolated parts are all literals is only checked when it runs. There is no
  deprecation warning for a String literal that is changed
- `block_given?` works only under its own name, not through `alias`, `send` or `Kernel.block_given?`
- `method(:eval).call` and `eval` under an alias see no local variables, and neither does a string that reaches `instance_eval` or `class_eval` in another way than by a call with that name
  or `send` with a literal one. Such a string also looks up constants only in the receiver
- `Proc#binding` knows only the variables that some block uses, and `$~` only if the method mentions it, unless the file with the block calls `binding` on something, too. A block given to `each`,
  `map` or the like never has the others, also if an `each` of the program returns it. A `return` evaluated in it is always a LocalJumpError
- `Binding#local_variable_set` refuses names that are keywords
- In a DLL without its Ruby source (`EmbedRubySource` false, `boule build`) no string given to these methods sees local variables, and a `return` in it ends only that code; the build warns about each (BOULE0004)
- Files using `eval` or `binding` cannot be saved to a DLL or cached. Those that give a string to `instance_eval`, `class_eval` or `module_eval` cannot be cached
- `DATA` only exists for a program that runs from source, not from a DLL. It is a File if the program was read from a file, otherwise a StringIO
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
- `method_added` is not called for the accessors that `Struct.new` and `Data.define` make, nor for methods defined in a `refine`. `Struct.new` does not call `singleton_method_added` either
- Methods that CRuby writes in Ruby, such as `Kernel#tap`, have no `source_location` here. An attribute knows where it was defined only if `attr_reader` and the like were called without a receiver other than `self`
- A constant after `deprecate_constant` warns once for each line that uses it, where CRuby warns once for each place in the line
- Implicit conversions, `==`, `hash` and the like of the program are now and then called once more or once less than in CRuby, for example by `grep`, `tally` and `divmod`

## Backtraces and error messages

- These builtin methods have no line of their own, because one piece of C# makes several of them: those of `Math`, `upcase` and its relatives, and what `attr_reader` and the like define
- Methods that CRuby hides or shows in another way: those that it writes in Ruby, such as `Kernel#tap`, have a line, and so do `"" << x` and `[1][nil]`. `Array.new` and `Class#new`
  with a block have no line, and `max`, `min`, `minmax`, `zip` and `sum` with a String none for `each`. A copy that `module_function` made is `M#foo`, not `M.foo`
- In a method called from a `rescue`, or from an `ensure` after an error, `caller(2)` begins one level further out than in CRuby, which counts the `rescue` as a level of its own ([why](../architecture.md#line-numbers-and-backtraces))
- An error in code for `eval` lacks the frame of `Kernel#eval` if it is a syntax error
- The report of an error that nobody rescues lacks the method that waited for a Fiber scheduler, unless the program asks for a backtrace somewhere
- `did_you_mean`, `error_highlight` and `syntax_suggest` are CRuby's, but are loaded when the first message is shown. Before that, `NameError.ancestors` and `Gem.loaded_specs` do not have them. A .NET program that embeds Ruby
  does not get them, and in DLLs made by older versions of Boule nothing is marked

## TracePoint

All events, targets and `binding` work. It costs nothing while it is off, except in files that mention `TracePoint`, where blocks at the top level are slower. Different from CRuby:

- `line`, `b_call` and `b_return` are missing in code that already runs when the TracePoint is enabled, unless its file mentions `TracePoint`; the next call of a method has them. They are also missing in DLLs made with
  `boule build`, where a target is a NotImplementedError, and in methods of a DLL that see refinements
- A block that a method gets and returns as a Proc cannot be a target, unless it is a lambda or made with `proc`
- `binding` is nil for `c_call`, `raise`, `rescue`, `class` and `end`, and `self` is not known for `raise`, `rescue` and `fiber_switch`
- `c_call` is for all methods that Boule comes with, also those that CRuby writes in Ruby. Calls that are compiled to something else give no event: operators of numbers, `[]` of an Array, `block_given?`, `binding`,
  `eval` and `send`. Neither does `__id__`, so that `power_assert` does not take TracePoint for complete ([gems](../gems.md#while-a-program-runs))
- `return` has the line of the `end`, also after an explicit `return`. In about 1 of 60 random programs a `line` or `return` event differs, mostly for unusual code such as `nil&.x`
- `caller` in the block lacks the method that is called. An error raised at `thread_end` is lost. After a SystemStackError some `return` events are missing
- For `c_call`, asking for `lineno` or `path` takes about 11 us, 30 times as long as in CRuby

## Debugging

- Debugging is tested with netcoredbg only, not with Visual Studio or the C# extension's debugger. Variables captured by a block appear under `captured` or `this.e` with a `v_` prefix, and netcoredbg
  shows a value's Ruby form in its `Inspect` member
- `--debug` is ignored for files that use `eval` or `binding`, or give a string to `instance_eval`, `class_eval` or `module_eval`

## The command

- It takes the options of `ruby` except `-i`, `-y`, `--dump` and `--copyright`. For `-i`, `ARGF.inplace_mode=` works
- `--debug` is Boule's own, for debuggers; `-d` sets `$DEBUG`, but does not show each exception
- Options for CRuby's JIT are ignored, also wrong ones
- A few errors that come before the program runs start with its name instead of `boule:`
- `RbConfig.ruby` is the program `boule`, which needs `run` before a file that has the name of a command
