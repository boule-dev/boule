# Language, classes and the command

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Language, eval and bindings

- Syntax errors and warnings follow CRuby, but without colours on a terminal. A Symbol literal whose interpolated parts are all literals is only checked when it runs. Some warnings are missing,
  such as those for a block that is not used (`[1].count(1) {}`)
- `block_given?` works only under its own name, not through `alias`, `send` or `Kernel.block_given?`
- `__method__` and `__callee__` work without a receiver and as `::Kernel.__method__`, but not as `Kernel.__method__`, `send(:__method__)` or `method(:__method__)`
- `method(:eval).call` and `eval` under an alias see no local variables, and neither does a string that reaches `instance_eval` or `class_eval` in another way than by a call with that name
  or `send` with a literal one
- `Proc#binding` knows only the variables that some block uses, and `$~` only if the method mentions it, unless the file with the block calls `binding` on something, too. A block given to `each`,
  `map` or the like never has the others, also if an `each` of the program returns it. A `return` evaluated in it is always a LocalJumpError
- `Binding#local_variable_set` refuses names that are keywords
- In a DLL without its Ruby source (`EmbedRubySource` false, `boule build`) no string given to these methods sees local variables, and a `return` in it ends only that code; the build warns about each (BOULE0004)
- Files using `eval` or `binding` cannot be saved to a DLL or cached. Those that give a string to `instance_eval`, `class_eval` or `module_eval` cannot be cached
- `DATA` is a StringIO, not a File, and only exists for a program that runs from source, not from a DLL
- Refinements:
  - `Module.used_refinements` lists each one once, where CRuby repeats those of the scopes around
  - A Proc from `:name.to_proc` sees the refinements of the place that made it, in CRuby those of the place that calls it
  - After `public :m` in a refinement, calls go to the method that `m` was then
  - `import_methods` cannot take a method from a DLL made by `boule build` (it needs the source), unless the method is in a file that calls `import_methods` or in code that refinements can
    reach. It cannot take any with `BOULE_EAGER`
  - `using` through a name that is only known at run time, as in `send(name, M)`, raises NotImplementedError

## Classes and methods

- `method(:private).call` does not act on the methods after it. A bare `private` in a class body acts on them even if the class has its own `self.private` that does not call `super`
- `&:name` can call a protected method where CRuby raises NoMethodError
- `Module#<=>` gives nil for a class and its superclass, and `Module.constants` an empty Array. `Module#name` is not frozen. `set_temporary_name` does not rename nested modules
- Prepending a module does not always update constants, and a module that a superclass includes is not prepended again
- `BasicObject` knows the constants of Object, and lacks `singleton_method_added` and its relatives
- Methods that CRuby writes in Ruby, such as `Kernel#tap`, have no `source_location` here. An attribute knows where it was defined only if `attr_reader` and the like were called without a receiver other than `self`
- `const_source_location` of a constant that `autoload` has not loaded yet is `[]`
- A constant after `deprecate_constant` warns once for each line that uses it, where CRuby warns once for each place in the line
- Interpolation and `inspect` of an Array ignore a `to_s` or `inspect` that the program defines in Integer or Float itself
- A subclass of a built-in class that undefines `inspect` is still shown inside an Array

## Backtraces and debugging

- Errors raised by a C# builtin lack its own frame (`Integer#/`), and `rescue in` and `ensure in` frames are not shown. An error in code for `eval` lacks the frame of `Kernel#eval` if it is a syntax error
- A method defined in a block or a string, or in the main program, shows without its class
- Fibers have no `backtrace` and no `backtrace_locations`
- Debugging is tested with netcoredbg only, not with Visual Studio or the C# extension's debugger. Variables captured by a block appear under `captured` or `this.e` with a `v_` prefix, and netcoredbg
  shows a value's Ruby form in its `Inspect` member
- `--debug` is ignored for files that use `eval` or `binding`, or give a string to `instance_eval`, `class_eval` or `module_eval`

## The command

- It takes the options of `ruby` except `-i`, `-y`, `--dump` and `--copyright`. For `-i`, `ARGF.inplace_mode=` works
- `--debug` is Boule's own, for debuggers; `-d` sets `$DEBUG`, but does not show each exception
- Options for CRuby's JIT are ignored, also wrong ones
- A few errors that come before the program runs start with its name instead of `boule:`
- `RbConfig.ruby` is the program `boule`, which needs `run` before a file that has the name of a command
