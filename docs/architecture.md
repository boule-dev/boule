# Architecture

`source -> Prism (native) -> AST -> Verneuil -> IL -> .NET JIT`

Dependencies go one way: `Cli -> Build -> Hosting -> Verneuil -> Runtime -> Loupe`. The runtime reaches the compiler (for `eval`, `require` and lazy
methods) only through `ICompilerHost`.

## Values

`Value` is a 16-byte struct: an object reference `O` and a 64-bit payload `N`.

- `O == null` means Integer. Integers use the full 64 bits and overflow into `RBig`.
- `O == FloatTag` means Float, with the bits in `N`. Neither kind allocates.
- Everything else derives from `RBasic`, so finding a value's class never needs a cast.
- `default(Value)` is therefore `0`, not `nil`. New `Value` storage must be filled with `Nil`.

Strings are mutable byte buffers with an encoding, not `System.String`. Matches share a string's buffer instead of copying it, so
code that changes bytes in place must check `RString.Shared`. Objects store instance variables by shape.

Every object has a class and one more reference, `RBasic.Content`: the shape of an `RObject`, the array of a string, Array or Hash. An
instance variable site can therefore compare it with the shape it knows without looking at the type first.

The next 8 bytes are one word (`RBasic.Word`), at the same place in all objects: 47 bits with the number for `object_id`, one for [`KnownShareable`](#ractors), `Frozen`, and a byte for what a
type has to know, such as the slots of an `RObject`. An object gets a number when somebody asks, from a counter of which each thread takes some at once. The
number is written with a compare-and-swap of the word, as another thread may freeze the object. `LayoutTests` checks the places and the sizes of the objects.

An object has room for as many instance variables as its class needs (`ObjectSlots.cs`), 0 to 64, and the rest go into `MoreSlots`. A class learns the
number from its first four objects: the very first gets room for 64 (1 KB), because the class with the most variables often has one object only, and the others for eight or what the ones before have used.
An object with more variables than the others of its class does not make all of them large: later objects get one step more for each object that had too little room. The fields of a Struct
are counted, up to eight. The .NET types for this have one field, the slots, which therefore is at the same offset in all of them. .NET types with fields of their own, such as `RMatch`, have no slots inside.

Hashes (`RHash`) keep their entries in insertion order in one array, with a bucket index once there are more than eight. Hash codes
are stored, so growing never calls a key's `hash` again. `Iterating` counts running iterations: it forbids new keys and keeps
entries at their index, which is what the loops in `prelude.rb` rely on. They must release it in an `ensure`.

### Variables shared by threads

A `Value` is two words, so another thread can read it half written. Instance variables, Struct fields and captured locals are therefore a `Slot`, whose
every write is one store: integers and floats are encoded in the 64-bit word while the reference is null, and once an object has been
assigned the reference stays set and numbers get a box. Global variables are a `SharedValue`. Array elements and Hash entries are
plain `Value`s, protected in another way: see below.

- What a call site remembers and reads together must be one immutable object (`IvSite.Reading`), because threads share the site even if
  they share no Ruby object.
- An object gets a new instance variable by changing its shape first and then the slot, which normally reads as nil in between. From
  the moment that `RT.Threads` says there can be a second thread, that change is atomic. Storage for variables never moves.
  A `Slot` knows an assigned nil from none (`IsNew`). Whatever asks which variables an object has (`instance_variables`, `defined?`, `dup`, `inspect`, Marshal)
  waits until all have a value, or it would find nil where there never was any: `RObject.Settled` for the names, `RObject.Variables` for names with values.
  Reading and assigning do not wait.
- A removed instance variable leaves its slot free, for a variable of the same name. Only when 16 are free does another name get one, the
  one free for longest, so that an object with ever new names does not grow forever. A thread that is still reading or assigning the old
  variable after 15 more removals could therefore hit the new one.

### Threads that wait and interrupt each other

- Whatever makes a thread wait for another one goes through `ThreadObj.Park`, in a loop that looks again at what it waits for. `Unpark` ends
  it, so `Thread#raise`, `kill` and `wakeup` reach every such thread. Do not use the locks of .NET to wait for Ruby code.
- `ThreadObj.Check` does what others want of a thread: raise, die, or tell its backtrace. It runs before and after waiting. In the middle of
  code, `RT.Poll` calls it with the check of the stack (`RT.Chk`), in each round of a loop, and before `retry` and `redo`; as long as
  nobody interrupts anybody, that is one read of a static field.
- `Thread#kill` is an `Unwind`, like `break`: no `rescue` sees it, but `ensure` does.
- `ThreadObj.awake` counts the threads that do not wait for another one. Whoever wakes a thread counts it before going to wait itself, so 0
  is a deadlock, and the main thread gets a `fatal`. This is off once .NET code has a block or another object of Ruby,
  C has a block, or a thread that Ruby did not start runs Ruby code, because those could wake one. Whatever hands Ruby code to others has
  to set `ThreadObj.Foreign`.
- If a thread calls `Thread#raise` and then unlocks a Mutex or adds to a Queue, whoever gets the Mutex or the item next must already have the error.
  `Timeout` relies on that: it raises with a Mutex locked, and a block that is done locks the same one before it goes on. So `MutexObj.Lock` and
  `QueueObj.Enter` look for errors once they have the lock, and give it back first.
- Mutex and Monitor belong to a Fiber, as in CRuby. `RT.Context` identifies it.
- The end of the program sends `Thread#kill` to all threads once more, also to those that were killed before. An error in an `ensure` can have
  replaced the first one, and then the thread goes on.

### Signals

`Signals` has what `Signal.trap` sets. .NET reports a signal on a thread of its pool (`PosixSignalRegistration`), which only puts the number
into the interrupts of the main thread. That runs the handler in `ThreadObj.Check`, between two steps of the program or in the middle of
waiting, and then goes on. So whatever calls `Check` or `Block` may run any Ruby code. A handler can throw. Other signals wait until it is over,
and it cannot lock a Mutex, because the code that it interrupts could have it. A lock of C# does not stop it, though: the same thread can take
that twice. `IoFile` waits for input with its lock, and the handler may read from the same file, so afterwards it looks at its buffers again
(`ThreadObj.Trapped`, `UnixStream.Overtaken`).

- The `boule` command registers SIGINT, SIGTERM and the others for which CRuby raises an error just before the program starts, which takes 1 to 2 ms.
  `RubyEngine` does not: signals belong to the .NET program, until Ruby code calls `trap`. Its handlers run on .NET's thread, because
  the main thread may never run Ruby code again.
- While a handler runs, what other threads raise in the main thread and their `Thread#kill` wait in `ThreadObj.held`: until the handler ends or waits
  for something, 100 ms at most. Waiting for IO does not count, so that a handler can write a line first. Else an error that comes together with a signal, such as that of a `Timeout`, would end the handler before its
  first line, and the signal would be lost. The threads of CRuby take turns, which has almost the same effect. The same goes for an `exception`
  method written in Ruby (`Timeout::ExitException` has one), as another error in there would replace the one to be raised.
- One gap is left, which CRuby has as well: an error that arrives while another one is on its way out can replace it, if the first one passes
  an `ensure` that runs code. `Timeout` has such an `ensure`. .NET needs longer to unwind (about 35 us, CRuby 7), so it happens more often here.
  It cannot be closed by holding errors back there, because `Timeout` relies on its error arriving before its block is left.
- When a signal has raised its error, others that would raise one wait until a `rescue` takes it or the main thread waits for something, 100 ms at most (`HoldSignals`), and again from the start of each `at_exit` block. When
  a terminal is closed, the shell sends a second signal some milliseconds after the first. Before the code of an `ensure` or `at_exit` is compiled, it would end that at its first line; CRuby is through by then.
- It takes .NET a moment to report a signal, and `exec` would replace the program meanwhile. So `exec` gives the signals back to the system, waits until .NET has
  reported those that came before (`Signals.Settle`), and looks at the interrupts once more. If there is one, it undoes what it has changed, lets the handler
  run and starts again. That is only for an `exec` in the main thread.
- `Process.kill` with the own process does not go through the system if Ruby handles the signal, so the handler has run when it returns.
- On macOS .NET stops its threads for the garbage collector with SIGUSR1. The sender in `siginfo_t` does not tell these from signals for the program: macOS keeps it once for the whole
  process, so it is 0 or wrong if several signals come at once. But .NET uses `pthread_kill`, and a kqueue (`EVFILT_SIGNAL`) only counts what is sent to the process. So a thread waits for that one, and the handler
  gives every SIGUSR1 to .NET (`eng/macos-signals.c`).
- "IGNORE" is the system's `SIG_IGN`, which child processes inherit. .NET does not know of changes made with `sigaction`, so `Signals`
  puts back .NET's handler before it registers one.

### Arrays, hashes and strings shared by threads

In CRuby a built-in method that runs no Ruby code cannot be interrupted by another thread, so programs push to one Array from several threads
without a Mutex. `RArray` and `RHash` keep that promise. Both are an `RShared`, which has a version number:

- A change makes the version odd (`Hold`) and afterwards even again, so only one thread changes the object at a time. A reader notes the version,
  reads, and starts again if the version has changed. Readers never write, so many threads can read one object at full speed.
- A thread that changes an object in a tight loop would keep the others waiting forever. Whoever has tried 100 times therefore puts the object into
  `RShared.wanted`, and threads that want to change it pause until that one is done, at most about 20 ms. A new loop that starts again calls
  `wait.Again(this)` or `Unchanged(now, ref wait)`, and `wait.Done(this)` at the end.
  A loop that reads one element after the other would have to ask for each of them. So a reader that asks for the same object again and again keeps it
  a little longer each time, up to 2 ms. A change that prelude.rb computes (`__change`) asks with `Primitive.keep` after three tries.
- All of this only happens when `RT.Threads` is set: once a second thread was started, or .NET got a block or a view of an Array or Hash, and always
  in an embedding program. Without it a program only pays for testing that field, less than 1 ns per element, and loops such as `each` 3 to 5 ns for
  each nil or false. With it, reading an element takes about 2 ns longer, writing one 6 ns, `<<` 10 ns and `a, b = array` 30 ns.
- The fields are private. A method in C# that does several steps belongs into `RArray` or `RHash`, inside `Hold`. In there it must not run Ruby code or
  read another Array or Hash: two threads could wait for each other forever. `IsPlain` tells which values are safe to compare and hash.
- A method that reads several elements must not mix two states. `Whole` runs a function, and again on a copy if the array has changed meanwhile;
  `Settled` always gives a copy, for small arrays and results that cannot be thrown away. `Now` is the same as a span. Destructuring and array
  patterns work on `Settled`. An error in the first run is dropped if the contents changed, but not one from `Thread#raise` (`RubyError.FromOutside`).
  A `Place` stands for a range or the last n elements until the size is known.
- Loops in C# use `TryGet(i, out v)`, because `Count` may be outdated when the element is read. Loops in `prelude.rb` use `__at` for that.
- Methods that run Ruby code, such as `sort!` with a block or a Hash with keys that have their own `eql?`, let others change the object meanwhile. They
  look again if that matters, and never leave the object damaged.
- A Hash cannot get new keys while any thread iterates over it (a RuntimeError, as in CRuby). A deleted entry stays readable until the
  iterations end, for one that has just arrived there.
- A Set keeps its elements as the keys of an `RHash`. Reading it from C# (`Elements`) does not count as an iteration for other threads, only
  loops with a block and `inspect` do, as in CRuby.

A String (`RString`) is an `RShared`, too, but most methods read it as a whole, often through spans, so its rules differ:

- A method in C# reads `S(value)` or `Settled`. For a program with one thread or a frozen String this is the String itself. Otherwise it is a frozen one with
  the contents of one moment, for reading only: the program must never get it. `ToStr` returns such a one as well, `ToStrItself` the object. `Together` settles two.
- Up to 64 bytes a settled String is a copy. A longer one uses the same buffer and sets `Shared`. Then a change of bytes in place (`setbyte`, `Overwrite`)
  makes a new buffer first. Appending does not have to, because a settled String knows its own length.
- A method that needs little of a long String reads it with `Glance`, which starts again if somebody has changed it meanwhile and does not set `Shared`.
  Otherwise a loop that reads some bytes and then changes one would copy the whole String each time.
- `facts` also says whether a String is a literal that nobody has changed (`IsUntouchedLiteral`), because `+@` copies such a one. Every change sets `facts` to 0
  anyway, so this costs nothing.
- A C extension keeps the address of the bytes (`BytesInPlace`). From then on nobody shares this buffer, so `Settled` copies.
  C asks for the length and the address one after the other, and nothing may change in between. So until C calls something or returns, it goes on with the buffer and
  length that it has seen (`SeenString`), whatever other threads do with the String. What C changes then goes into the String again.
  Whoever appends or changes bytes in place meanwhile (`HoldToChange`) waits for C, up to 0.1 s, and then goes on with a copy: a zero has to stay after what C sees.
  C may also write after the end, look at the address again, and only then set the length. So the zero is written only once (`Ended`), until something other than C
  changes where the bytes end.
- A method that changes a String makes a new one and calls `Update`, which starts again if another thread was faster. `Append`, `SetByte` and `Set` are
  one step anyway. In `prelude.rb`, `__change` does the same for methods with a block, and `Primitive.settled` gives a String that stays as it is.
- `UpdatePart` replaces a part (`s[i, n] =`, `insert`, `bytesplice`, `slice!`). The other bytes stay in the buffer unless it is `Shared`, so a small change of a long
  String takes no time for a copy. It reads the String without setting `Shared`, and starts again if another thread was faster. `FactsAfter` keeps what is still known.
- Who holds a String never waits for anything else. So `RArray` and `RHash` may read and change Strings while they are held themselves.
- What was found out about the contents (`facts`: whether they are ASCII and valid, and the number of characters) belongs to one version. A long String that
  was only read once does not get it, or a buffer that is appended to and searched in turns would be examined from the start each time.
- With more threads a call takes about 10 to 50 ns longer, `<<` 25 ns. With one it takes as long as without all this, give or take 2 ns.

### Ractors

A `RactorObj` is a thread (`Leader`) with a mailbox, and the threads that it starts. What it can reach is separate from others only because of what a message and a block can hold.
Constants, global variables and class variables are not checked, unlike in CRuby: threads can use them at the same time anyway, and a check would cost all programs something.

- **What can be shared** (`Sharing`): whatever is frozen, with all that it holds, except objects with a state that freezing does not stop, such as a Thread or an Enumerator. The answer yes never changes,
  so `RBasic.KnownShareable` keeps it, for each object that was looked at. (A thread that has just seen that an object is not frozen can change it after another one has frozen it and asked. Then the answer is out of date.) A type with fields of its own in C# overrides `RObject.SharesWhenFrozen` if a frozen one does not change, and `Refers` with the objects in those fields.
- **Outer variables**: the `Signature` of a block lists the variables around it that it uses, after its parameters, with `<` if it reads one that is assigned once, `~` one that is assigned again, and `>` if it
  assigns it. `yield` counts as one. So nothing happens at run time until someone asks. `Isolation` gives a copy of the block an `Env` of its own, with only what `shareable_proc` has copied there. Such an `Env` is `Cut`:
  what it lacks does not exist for `eval` and `local_variables`.
- **The class is made when a program first asks for the constant** (`Autoload.Define`), because its methods and errors would add about a millisecond to each start.
  C# that needs it uses `RT.CRactor`, `RT.RactorError("IsolationError")` and the like.
- **Copies** (`Messages.Copy`) are made with `clone`, and then all that they hold is replaced by copies. What Boule cannot copy with all of its state raises an error (`CanCopy`), where CRuby gives an object that does not work.
- **Messages** wait in the ports. `RactorObj.Wait` looks at several ports at once, and uses `ThreadObj.Park` like all code that waits, so `Thread#raise` and `Timeout` work. As in CRuby, it is never taken for a deadlock, because the block of a `trap` can send a message.
  A Ractor is also the lock of its ports, monitors and end. `value` hands on the object itself, which is safe because only one Ractor can get it.
- **Moving** makes a new object with the contents of the old one, in a time that does not depend on the length of a String, or of an Array whose elements can be shared. The old one becomes a `Ractor::MovedObject`, but C# still sees an `RArray`, for example. `RShared.MoveOut` leaves its
  version odd forever, as if a thread were changing it. So all that reads or changes it ends up in `Patience.Once`, which raises the error, and the fast ways do not have to know about it.
- **Objects of .NET** have their rule in `NetSharing`, see [interop.md](interop.md#ractors).

## Methods and blocks

Every method and block becomes a sealed class that overrides `Raw0..3/RawN` **and** `ACall0..3/ACallN`.

- Virtual methods, not delegates: dynamic PGO devirtualises and inlines them, and runtime-async calls through them do not
  allocate. The same calls through delegates allocate a `Task` each.
- A closure *is* the block object: its fields are the captured environment and `self`. Only captured locals live in an `Env`.
- `Site` is a per-call-site polymorphic inline cache. Redefining a method resets the affected sites, so the hot path carries no
  version check. It remembers eight classes. When more come, it becomes `Site.Many`: the first eight stay, and all others are looked up with
  `RClass.Find`, or `FindForPrelude` in prelude.rb. Neither takes a lock, which `RT.Miss` does.
  `include`, `extend` and `prepend` reset all that know a method (`filledSites`), not all there are: Rails has far over 10,000 of them and calls these thousands of times while it starts.
- RT has lists of all call sites, to reset them. Compiled code is never unloaded, so its sites may stay there. One that belongs to an object, such as that of a class for `initialize`, is made with
  `Site.OfObject`: the lists only have a weak reference to it. Otherwise they would keep the object, and the class that was called there last with its methods and their syntax trees. Nothing else that
  grows with what a program makes may keep a method or class either (`BuiltinFrames.Shorten`). `kept` in `test/cli/run.py` checks this.
- A call site of `send`, `public_send` or `respond_to?` has its own copy of that method (`Send.ForSite`, `RespondTo.ForSite`), with what it found for up to four pairs of class and
  Symbol (`FoundByName`), valid for one `RT.MethodEpoch`. It remembers nothing while a TracePoint traces calls or where refinements are active, nor that
  `respond_to?` is false where the class has its own `respond_to_missing?`.
- `RClass.Find` is for what looks a method up each time: `method_missing`, C# code, `send` with a name that its call site has not remembered. It remembers 16 to 1024 names for
  each class together with the `RT.MethodEpoch` they were found in, and reads them without a lock. Every change to methods or ancestors raises that number.
- Copy arguments and other small arrays with `RT.Copied` and `RT.Joined`, not with `a[1..]` or `[.. a, .. b]`. .NET copies references with a call
  that takes longer than a few elements, and in its last tier 100 ns and more on some processors.
- In `"#{a}#{b}"` the `to_s` of `a` is due before `b` is evaluated. So `RT.PartOrFail` follows each value, unless all later ones are literals, `self` or local variables that no block or
  eval can change. An instance variable is not enough, as that `to_s` can set it. `RT.StrCatOrFail` calls the ones that are left, and only then reads the contents, because a `to_s` can also change a String before it. With two to eight parts, `RT.StrCat2OrFail` and the like do that without an array for them.
- `case` with Integers, Symbols and Strings as literals finds the branch in a table (`CaseTable`), and then jumps there with the IL instruction `switch`. Such values in a
  row, perhaps of several branches, make one table (`LiteralRun`); what is between them is compared in its turn. The code that compares one after the other follows.
  It runs if `RT.FindCase` returns -1: a class of literals has another `===`, or the object is one whose `==` could be called. Code with refinements has no tables.
  A `===` anywhere else changes nothing, since many libraries define some, already `delegate`: `RT.LookForOwnCaseEq` looks at the built-in classes when one comes or goes, and
  `RT.CaseEq` finds Strings, Regexps and classes with a class of their own.
- `case` against a class compares without a call as long as the class finds the `===` that `Module` has had from the start.
- Every body checks at its start how deep the stack is (`RT.StackIsFull`, or `RT.Chk` where errors are thrown, and in bodies of classes, which .NET compiles faster without a branch) and raises `SystemStackError`; .NET would end the process. On the main
  thread this compares with ordinary static fields (`RT.SetMainStack`). Other threads read a `[ThreadStatic]`, which takes about a
  nanosecond. A body with only operators, variables and literals (`OnlyBasics`), such as `{ |x| s += x }`, checks only where an
  operator turns out to be a method.

- Keywords go to a method without a Hash. For `f(x, a: 1, b: 2)` the array of arguments has the values and then a `KwNames`, a constant of the call site with
  the names. Compiled methods with keywords override `Code.TakesNames` and read them with `RT.KwGet`. All others, such as blocks, methods in C# and what stands in
  front of a method (`method_missing`, `ruby2_keywords`, TracePoint), get a Hash from `RT.Named`, as with `**` in the call. A C# method that only passes its arguments on,
  as `new` and `send` do, can say `TakesNames` and use `RT.NamedFor` for the next one.
- A method with `...` keeps what it was given as two hidden locals: the array (`*fwd`) and the keywords (`**fwd`), see `ForwardedArguments`. `RT.Forward` makes the arguments for each call
  that passes them on. It copies the array and a Hash, because a method can change what it gets, and a body can use `...` more than once.
- A method with one to three parameters of which some have default values, and nothing else, gets them one by one like a method without defaults: it derives from
  `MOpt1` to `MOpt3`, and gets `RT.Absent` for what the call does not give. No Ruby code can see that value. Others get an array and use `RT.Bind`.
- What `super` has found is kept in the method that it is in (`SuperCache`), for up to 64 classes of `self` and one `RT.MethodEpoch`. Not where refinements are active.
- A module can be among the ancestors of a class more than once, as in CRuby: `RClass.Included` notes what each `include` added, because later changes of a
  superclass do not take that away. CRuby changes the ancestors of all classes that have a module at the moment when that module gets another one. Boule computes
  them again from the lists of each class and module, which gives another order or one place less if a module changes after it was included, and what it
  gets is among the ancestors already. Constants are looked for in the class itself first: `RClass.ForConstants`. `super` finds the method again in the next place of the module, as a copy with another `Code.Repeat`.
- `const_set` and `autoload` want to know where they are called: `RT.CallFrom` notes that just before the call, and `RT.TakeCall` reads it. Through `send` it walks the stack instead.
- What `parameters` and `source_location` answer is a `Signature`. In-memory code keeps it with its `FrameInfo`, saved code in a
  `RubySignatureAttribute`. A method that has not run yet need not be compiled for it: its `LazyUnit` knows. Methods that Boule comes with
  have none and tell only how many arguments they take, as C functions do in CRuby; `RT.builtInParameters` lists the few that say more.
- A `MethodObj` is a `Method`, or an `UnboundMethod` if it has no receiver. It holds the `Code`, which knows its owner and name. Two are equal
  if their `Code.Origin` is: copies made by `alias` or `private` share it, and so do built-in methods that share their function.
  Where CRuby has one function for several names but Boule has more methods, the list at the end of `prelude.rb` makes them equal.
- `Code.Arity` is for checks at run time. What a program sees comes from `RT.ArityOf`, because blocks and optional keywords count differently there.

## `$~` and `$_`

Every call of a method has its own `$~` and `$_`, which its blocks share, and `$1`, `$&` and so on come from `$~`. So a helper that matches a regexp
does not change the `$1` of its caller. Only code that can tell the difference pays for it: a method, class body or file that mentions one of these
variables, `Regexp.last_match` and the like (`Compiler.ReadsMatch`) or that an `eval` can reach. It gets a `MatchCell` in a hidden variable, `*match`.
All other code compiles as if this did not exist.

- Methods in C# work with registers, one set per thread: `RT.LastMatch` and `RT.LastLine`. After the lookup of a method that uses them
  (`Code.UsesMatch`), code with a cell copies it to the registers (`UseCell`) and back after the call (`KeepMatch`). Mark a new method that sets `$~`
  or `$_` for its caller with `RT.UseMatchOfCaller`, or `ReadMatchOfCaller` if it only reads them. One that calls another method for its caller, as
  `send` does, needs `TakeCellOfCaller` and `RT.PassCell`.
- The handler of a signal can run while such a method waits, as `gets` does. `RT.KeepingMatch` puts the registers back afterwards, unless the handler
  changed the very cell they came from.
- A method in `prelude.rb` or the standard library has a `$~` of its own if it mentions it, like any other. If it stands for a C function that sets
  the one of its caller, such as `gsub`, define it with `Primitive.for_caller self, def gsub(...)`. The call passes the cell in `RT.CallersCell`, and
  the method uses it as its own, blocks included.
- `str.to_enum(:scan, /x/).map { $~ }` calls `scan` from `prelude.rb`, which has no cell to pass. Then the block leads to the right one
  (`CellOfCaller`).
- A block that runs in another Thread or Fiber than the method has a separate cell there (`RT.CellHere`), except in the Fiber of an `Enumerator#next`.
- An eval takes the cell of the code around it into a variable of its own (`Compiler.SharedCell`), so many evals in one Binding do not each have to
  follow the chain of scopes at every call.

## Loops

A call such as `a.each { |x| s += x }` becomes a loop with the code of the block in it, so nothing is called per element. `LoopPlan` decides which
calls, `Loops.cs` emits them, and `RT.LoopMethods` lists the methods: `each`, `map`, `times` and others, for Array, Hash, Range of Integers and
Integer.

- The type of `a` is only known when the code runs. So the method contains both the loop and the ordinary call, and `RT.LoopStart` chooses once per
  loop: the receiver has to be exactly of one of these classes, and the method the one that Boule comes with. If the program replaces
  `Array#each` during a loop, the loop goes on, as in CRuby. Operators in the block check for redefinitions as everywhere.
- A loop over a Hash needs more code: it locks the Hash against new keys, and a `finally` unlocks it. So it is only there if the parameters look
  like it (`LoopPlan.TakesHash`): `|k, v|`, `|(k, v), i|`, or a method such as `each_value`. The same loop then goes over an Array of pairs. With other
  parameters, such as `h.each { |pair| }`, a Hash gets the ordinary call. A typed loop around cannot jump into the `finally` region, so to it
  such a loop is like a closure (see "Typed loops").
- Blocks can have parameters like `(a, b)`, optional ones and `*rest`, but no keywords, no parameters after the rest, and no `&block`.
- `&:name` becomes a loop, too, with a call of that method. It has no class for the ordinary call and no frame in backtraces.
- Each round begins with `RT.Poll`, so another thread can interrupt it with `Thread#raise` or `kill`, also if the block is empty.
- `break`, `next`, `redo` and `return` in the block are jumps. `Fiber.yield` works because the method has an async body anyway.
- Variables of the block are locals of the method. If a closure shares them, they move to an `Env` when the first closure is made
  (`NeedEnv`), and from then on they are read and written there. Without a closure, no `Env` is made.
- The class of the block is only needed for the ordinary call, which is rare. So it is a `LateBlock`: compiled from the AST when that call first
  happens. A DLL has no AST. It carries these classes as a second assembly, `boule/blocks`, compressed in a resource, and loads it at
  that point. It needs neither the source nor the compiler.
  The price: a program that gives many different blocks to something else, such as an object with an `each` of its own, starts
  more slowly, because the loop was compiled for nothing. It is about 0.7 ms per block from source and 0.3 ms from a DLL.
- The JIT stops inlining in a method that has too much in it, and all operators become calls. Therefore a block only becomes part of a method
  that stays small with it (`LoopPlan.Limit`). A larger block stays a class, and the blocks in it get their turn there.
- These loops repeat what `prelude.rb` does. When one of the methods there changes, change the loop too, and give it a new number in `LoopKind`:
  DLLs contain loops, and one with the old number then goes back to calling the method.
- In `prelude.rb`, only the methods for its own use become loops: `__each1`, `__each_element` and `__each`. Their blocks are compiled with the rest,
  because the prelude is always compiled ahead of time.
- `BOULE_LOOPS=0` compiles without loops, except for the prelude, which is compiled during the build. A program has to do the same with and
  without them, except that a backtrace can name the methods that
  `prelude.rb` uses inside (`Hash#map` for `Enumerable#map`). The snippets `loops*` in
  `test/differential` are for this.
- Not in code that uses refinements, in an `eval`, or under `boule run --debug`.

## Methods with a yield

A method of the program that yields, such as `def each = @items.each { |x| yield x }`, becomes part of the method that calls it, and the block of the
call with it. `KnownMethod` decides which methods suit, `LoopPlan.Find` picks one for a call, `Callees.cs` emits the code.

- Which method a call finds is only known when it runs. So the compiler guesses: it remembers the methods with a yield or a `&block` of every
  file it compiles (`KnownMethod.Note`), and takes one with the same name whose parameters fit, for a call on `self` one of the same class first.
- The code looks the method up as for an ordinary call and compares: `RT.Runs` with the def it was compiled from, in a DLL with the class of the
  method. If it is another one, because the object is of another class or the method was replaced, the ordinary call follows.
  So a wrong guess costs the time to compile, nothing else. A DLL only uses methods of its own file.
- A method suits if it gives the block something in exactly one place: one `yield`, or one call of a loop method with `&block`
  (`@items.each(&block)`). What only happens without a block, such as `return to_enum(:each) unless block_given?`, is left out first. It can have
  optional parameters, but no rest and no keywords, and nothing that depends on being a method of its own: `super`, `binding`, a `def`, a lambda.
  `rescue` and `ensure` are fine. The blocks in it have to be loops.
- Nor does one become part of another if it needs a `$~` of its own (see "`$~` and `$_`").
- If the method has RBS types, their checks come along. A `break` in the block jumps past the check of what the method returns (`Callee.Left`).
- Each call gets a copy of the method's AST (`KnownMethod.CopyFor`), so its variables are apart from others, also if a method is part of itself.
- While the code of the method is emitted, `Fn.callee` is set: `self`, the home for constants and class variables, and the file are then those of the
  method, and `return` jumps to its end. `Outside` switches back for the block. If a loop in the method has to call something with the
  block, for example because `@items` is no Array, `MakeBlock` makes an object of it.
- Backtraces show the method and the block as if they had been called (`InlineBlock`), with their own files.
- The methods in one that has become part of another stay calls, and all of it together has to stay small (`LoopPlan.MethodLimit`).
- `BOULE_YIELD=0` compiles without this. The snippets `yield_*` in `test/differential/cases.txt` are for it.

## Small methods

A small method without a block, such as `def area = @w * @h`, becomes part of the methods that call it in the same way: the compiler guesses which
one a call finds, the code compares, and the ordinary call follows if it is another one. `SmallMethods` decides, when the call is emitted.

- A method suits if it has at most 8 calls and instance variables, up to 3 required parameters and no others, and only plain code: no blocks, loops,
  `rescue` or `super`, nothing that asks about the method it is in, no `$~` of its own.
- The method or block with the call has to stay small as well, 40 counted the same way, or the JIT optimises less. With calls outside of loops it
  can only grow by about half (`GrowthFor`). Else a program of many small methods that call each other would become several times as large.
- Up to three are inside each other. One that calls itself stays a call.
- RBS checks come along, as do the entries in backtraces.
- Not done: operators such as an own `+` and `[]`, which have a path of their own for numbers and arrays; more than one guess for a call.
- `BOULE_SMALL=0` compiles without this.

## Objects that are not made

In `(a + b).dot(c)` the vector of `a + b` is gone after the call. Such an object stays in local variables of .NET: one for each instance variable, and the class.
.NET can do this itself only if no path, however rare, gives the object to a method that is not inlined, which compiled Ruby code nearly always has.

- `Temporaries` guesses from the AST which `X.new` this is worth for: the class has a small `initialize` that sets up to six variables for certain, and the object is only used by
  small methods of its class, its `attr_reader`s, or as an argument of such methods. It can be kept in a variable, also one that a loop sets again, and be what a small method returns.
  `KnownClass` knows the classes of the program. Methods can have 16 calls and instance variables here instead of 8, and all of it together 100 for each method or block with such calls.
- The methods become part of the caller as in "Small methods", so constants, RBS checks and backtraces work the same way.
- `TemporaryObject` (`TemporaryObjects.cs`) emits the code. Its state is 0 once the object exists, or else the value of `MethodEpoch` for which `RT.StaysLocal` found
  that `new` is Ruby's own and each method is the expected one, and public where it has to be. Before each method the code compares that number with the current one. So a method that changes
  meanwhile, also in another thread, is called with a real object.
- **The guess does not have to be right.** Whatever needs the object as a value, such as `self` as an argument, a `case` or an unknown method, calls `Load`, which makes it with the variables that it has
  so far (`RT.Made0` to `RT.Made6`). From then on the code uses it, and it is the same one everywhere.
- What rarely happens is one call that is not inlined (`RT.Call0` and so on). Else the JIT would run out of inlining, and all of the method would get slower.
- An operator on something unknown is taken for a method of such a class only if the argument is a temporary object, or if the result is used with a method that numbers do not have. Else code with numbers would get slower.
- The first `ObjectSpace.each_object` or `trace_object_allocations` ends all this for the program (`RT.MakeAllObjects`), and so does a TracePoint for calls while it is active.
  `each_object` does not find what is in local variables at the time of that first call.
- Not in the async bodies for Fibers: there each call that may wait takes much code, and the first run of a method took seconds.
- Not done: an `initialize` or a method with more than three arguments or with a block, and blocks that keep the object. A DLL, also one of the compile cache, knows only the classes in its own file.
- `BOULE_TEMPORARIES=0` compiles without this. The snippets are in `test/differential/cases/temporary_objects.txt`.

## Lifetime of variables

In CRuby an object lives at least as long as a variable of a running method or block has it. For the JIT, a variable in optimised code ends where it is read for the last time. After `r, w = IO.pipe`,
`r.read(1)` would then return nil now and then, because the garbage collector has closed `w`. The same goes for a Tempfile, a lock, a WeakRef, a finalizer and the structs of C extensions.
So compiled code gives each variable to `GC.KeepAlive` where its scope ends (`Lifetimes.cs`). Optimised code has no instruction for that, but the JIT keeps the variable in a register or on the stack.

- It is done at the end of a method or block and, for a block or method that is part of another one, where that part ends. `self`, the variables in an `Env` and those that pieces of a large method share count, too.
- The JIT only looks at code that it can reach. A `return`, `next` or `break` out of a block in place goes past its end, so the same comes before the jump. In a loop that has no end for the JIT, such as `while true`
  or the `loop` that became part of the method, it is done in each round, for all variables. The end of any other loop can be reached, so nothing is needed there. That would cost speed, since the JIT gives
  registers to what is used in loops. `redo` and `retry` make loops as well.
- Variables that only get numbers, symbols, `true`, `false` and nil are left out (`PlainOnly`): they need registers in loops, and nobody can tell when their values die. Strings can be in a WeakRef.
- [Objects that are not made](#objects-that-are-not-made) have their instance variables in local variables, which count like the object.
- An object lives longer than before, as in CRuby: a method that no longer needs a large Array has to set the variable to nil, or end.
- Still different: a block only has the variables that it uses. When the method around it has ended, the others can be collected, where CRuby keeps all of them as long as the block.
- The snippets `lifetime_*` test this. .NET optimises a method only after 30 calls and some time, so a test has to call it often and wait first, or it proves nothing.

## Attributes

`b.x` and `b.x = 1` read and assign the slot of the variable themselves if the method is one of `attr_accessor` and the like, without calling it (`Attributes.cs`).

- The site remembers one class and shape and the index of the slot there (`Site.At`). If the object has these, `RT.ReadsSlot` and `RT.WritesSlot` return the index. A class
  is not enough, since objects of one class can have their variables in different places, nor is a shape, which classes share.
- Otherwise `RT.CallReader` or `RT.CallWriter` makes the ordinary call, and the site learns where the variable is if it was an attribute. That also happens for a frozen object, or if the variable is new.
  A site can also learn that the objects do not have the variable: then these two methods return nil or add it, without looking for the method.
  It remembers up to `RT.MaxAttributes` classes and shapes. Compiled code looks only at the first, the two methods at the others. One that they often find becomes the first.
  After some such changes the order stays, and nothing is counted any more, because threads that share the site would slow each other down.
  `RT.Invalidate` makes the sites forget when a method changes.
- A class can have many shapes: optional variables, or the same ones set in another order. From the third shape of a class on (`RT.ManyShapes`), the site keeps one entry for all shapes of that
  class, with the variable (`AttributeAt.Number`), and asks the shape of each object. `Shape.Find` is a small hash table from the numbers of variables (`Shape.NumberOf`) to slots, and takes about
  1 ns. A variable that objects lack is found missing that way too, but only what a site remembers of one shape can say how to add it.
- `@x` works alike: an `IvSite` remembers the last shape, and after 64 changes it asks the shapes and remembers a new one only now and then (`IvSite.Remembers`).
  A shape finds the one that a new variable leads to without a lock (`Shape.Adding`), since each new error and each `instance_variable_set` asks for it.
- All of that call is one method that is not inlined. With an ordinary call next to it, the JIT would run out of inlining in a method with many attributes, and nothing would be gained.
  The price is 1 to 2 ns more for a call that finds an ordinary method. So only names that some `attr_reader` of the program has are read like this (`Attributes.Note`); a DLL, also one of the
  compile cache, knows only the names in its own file. Methods with a name like `x=` are nearly always attributes, so all of them are taken for one.
- If the name is also that of a small method of the program, that one becomes part of the caller as before ("Small methods").
- Not in the async bodies for Fibers, where refinements are active, in methods that use `$~`, or with `--debug`.
- `BOULE_ATTRIBUTES=0` compiles without this.

## Calls on array literals

`[a, b].max` is how Ruby programs take the larger of two values, and `[x, y].hash` is how they write `hash`. The Array would be thrown away at once, so
`max`, `min`, `include?`, `hash` and `<=>` on a literal of up to eight elements work on the elements (`ArrayLiterals.cs` in both projects). CRuby has
instructions for most of these, too.

- The elements and the argument are evaluated first, in Ruby's order. Then `OrderOf`, `EqualTo` or `HashOfElements` looks at them. These know only
  numbers, Symbols, Strings, `nil`, `true` and `false`, and never call a method of the program. For anything else, and for NaN, they give up, and an
  ordinary call follows, with an Array of the values that are there already. So errors, backtraces and own methods are as without this.
- `max` and `min` differ there: CRuby's instruction asks each new element about the best so far, and `Array#max` the other way round. So `__minmax` follows
  instead of `max`, unless the elements are constants (`AsksNewElements`) or Array has its own `max` (`MaxIsPlain`). That goes for longer literals, too.
- `HashOfElements` has to give the same number as `ContainerHash`, because the same key can come from either.
- `RT.NeedsNoArray` is false once Array finds another one of the five methods (`LookForOwnOnLiterals`), operators are redefined or a TracePoint waits for calls.
- `[:a, :b].include?(x)` with only literals does not even load them into variables, and takes the same frozen String each time.
- Not with a block, `&.`, a splat or keywords. A refinement of Array with one of these methods counts as another one everywhere, active or not, as in CRuby.

## Hash literals

- The table of a literal has room for exactly its pairs (`HashFor`), unless it has `**`. To add a key later needs a larger one.
- If all keys are Symbols and small Integers and no two are the same, the pairs go in without looking whether the key is there (`HashAdd`).
- With two or more pairs of constants, the literal keeps its entries after the first time (`HashSite`). From then on each Hash only refers to them
  (`RHash.SharesEntries`), and takes a copy before it changes one (`RHash.Own`). So whatever changes an entry in place has to call `Own` first, while it
  holds the Hash. A new key needs no `Own`, as the shared table is full.
- A String as a key counts as a constant, because the Hash has a frozen copy of it. As a value it does only under `# frozen_string_literal: true`.

## Typed loops

A `Value` in a local takes 16 bytes and every operation has to look at its type. In a loop with enough arithmetic, `while` or a call that became a
loop, variables that are always an Integer or always a Float become locals of type `long` and `double`. `TypePlan` decides which, `Typed.cs` emits
the code.

- The types are guesses, made from the literals assigned to a variable and from the arithmetic it is used in. No type is ever taken for
  granted: the code checks each value that comes from somewhere else, and that a result fits into 64 bits.
- So the loop is there twice, typed and ordinary. If a check fails, the typed one writes its variables back and jumps to the same place of the
  ordinary one, which finishes the loop. It never returns to the typed one before the loop starts again.
- They can only meet between statements and before conditions (`TypePlan.IsPlace`), where nothing is on the stack. A statement that has to
  start over must not have had any effect: only pure code is computed directly (`TypePlan.IsPure`). For any other value, the way out is after
  the statement and takes the value along.
- What the code has to remember from one place to the next, such as the index of the loop, needs a local that both versions use: `Shared(node, …)`
  instead of `T()`. If you forget it, the ordinary version goes on with garbage.
- Ruby compares an Integer and a Float exactly. The typed version compares doubles, so it leaves if the Integer is beyond 2**53 and might be
  rounded (`CheckPrecise`). The ordinary one looks again only when the two are equal as doubles (`RT.CompareEqual`).
- After code that could redefine `Integer#+` and the like, the typed version asks `RT.OperatorsChanged`.
- If a loop runs no code that could change an Array or the variable with it, the typed version looks at the Array once, before the first round (`TypedArrays.cs`), and
  keeps its elements as a span (`RT.SeenOnce`). `a[i]` then only compares the index. `TypePlan.Round` knows for each loop what it assigns and whether it calls anything, so in
  nested loops the outer one can change what the inner one reads. It works for local variables and for instance variables that the loop does not set.
  Only the handler of a signal can still run in between, in `Poll`, so after that the loop looks again (`PollRan`). The span is empty if it is no Array.
  If there are other threads (`RT.Threads`), it is empty, too, and `SeenShared` has the elements with the version of the Array: `SeenElsewhere` reads one and then asks whether the version is
  still the same. It also gets what the variable has now, because another thread can change that, too. If either is different, `a[i]` is read as in any other place.
- Attributes, instance variables and `Math.sqrt` can be part of pure code (`Compiler.ReadsOf`, `ChangeOf`). `RT.FindsSlot` and the like look for the slot without
  running any code of the program, `FloatInSlot` takes the double out of it, and `b.x += dx * m` writes it back, all without a `Value`. If there is no slot (another kind of method, a
  frozen object, a new variable), the ordinary version goes on. A name that is also that of a small method of the program is not read like this.
- A variable that gets, say, the difference of two attributes is taken for a Float only if it is used together with one (`TypePlan.GuessFloats`).
- A variable that a closure uses stays a `Value`. A loop inside `begin`/`rescue`/`ensure` is not typed, because an error would leave
  it without writing the variables back.
- It pays if a loop has at least two operations on plain numbers per round and at least as many as calls. Otherwise the method only gets larger
  and the JIT optimises less. Two versions take about 0.25 ms more per loop to compile from source.
- `BOULE_TYPES=0` compiles without typed loops, `BOULE_TYPES=all` makes them wherever it is possible. A program has to do the same with all
  three. Run `test/differential/run.py` with `all`, too, when you change anything here.

## Refinements

Only code that refinements can reach pays for them. `Loader` looks for calls of `refine`, `using` or `import_methods`, and in a file that
has one, `RefinedCode` finds the parts that count: the code after a `using` in the same body, all blocks of that body, and the blocks
of `refine`. There every call goes through `RT.LookIn` instead of `RT.Look`. All other code compiles to the same IL as without this feature.

- `Code.Refs` holds the refinements active in a running method, class body or file. A `def` copies them from the code around it; `using`
  replaces the object, so methods defined earlier keep theirs. A method made by `define_method` reads those of the code around its
  block, so a later `using` counts for it, as in CRuby. A call site caches per class and `Refinements` object.
- `Refinements.First` is the only place that decides which method wins, for calls and for `super`: the refinements of a class go
  before the modules prepended to it, at the class's place among the ancestors.
- A block that runs as a class body (`Module.new {}`, `class_eval {}`, `refine {}`) runs as a copy with a `Home` of its own (`RT.AsBody`).
- A call with a receiver looks its method up with `RT.LookFrom`, which also gets `self`: whether a protected method may be called
  depends on it. Such methods are never in the site's cache, but in `Site.Protected`, together with the class of the caller.
- A method that is missing or hidden resolves to `NoSuchMethod`, which raises when it is called, so that the error has the arguments.
- `for` compiles to a call of `each` with a block that has no variables of its own, because `each` may be a refined one.
- Built-in methods that depend on their caller, such as `send` or `respond_to?`, are `ICallerAware`: the call site asks for a copy that
  knows the refinements.
- A call site need not ask which refinements are active if no refinement anywhere has a method of that name (`Entry.Cls`, otherwise
  `Entry.RefinedCls`). Operators on numbers and arrays stay inline unless a refinement that is active there defines one.
- `import_methods` compiles the method again so that its calls see refinements.
- `RClass.ForUsing` says what `using` activates. Another kind of class can override it and fill a `Refinement` with `RT.Def`.

## TracePoint

`traced` holds the events that some TracePoint waits for, None nearly always. Without a TracePoint it is only read where that costs nothing: at a `raise`,
in a `rescue`, for the body of a class, at the start and end of a thread, when a Fiber is resumed, after `eval` or `require` has compiled something, and when a call site has to look up its method.

- For `call`, `return`, `c_call` and `c_return`, a lookup gives the call site a `TracedCode`, which reports the call and then makes it. `enable` and `disable`
  reset all call sites, as a redefined method does for some, so both kinds of method go away again. Compiled code does not change, which is why this works for DLLs and the standard library,
  and code in a loop or a small method inside another one makes the ordinary call, because it finds a method that it does not know.
- `c_call` is for the methods that Boule comes with, in C# or `prelude.rb`, if the program calls them. What they call among themselves is not reported.
  Nor are calls that are compiled to something else: operators of numbers, `[]` of an Array, `block_given?`, `binding`, `eval`, `send`.
- The place of a `call` or `return` comes from the signature of the method; `return` has the line of its `end`, also if a `return` further up ended it. For all other events the stack tells it, only when the
  block asks, which takes about 13 us.
- A block runs with a state for its thread (`TraceState`), and as long as that is in use its own calls cause no events. `$!`, `$~` and `$_` are put back afterwards.
- At the end of a full stack no block runs (`HasRoom`), so after a SystemStackError some events of `return` are missing.
- `self` is not known for `raise`, `rescue` and `fiber_switch`, and `binding` only for the events below and those of methods with probes. It is nil otherwise.
- `caller` in a block begins with the block and then has the place of the call, because the event of a `call` comes before the method begins. In CRuby the method that is called is between them.
- An error that a block raises at `thread_end` is lost. In CRuby it becomes the error of `Thread#value`. `Fiber.yield` in a block is a FiberError.
- C# that looks up a method itself, without a call site, has to use `Traced()` for the call, or a method of the program has no events there.
- `__id__` never causes a `c_call` or `c_return`, except once [power_assert](#power_assert) is loaded. That gem calls it to find out whether TracePoint is complete, which it is not, without events for operators.
- `set_trace_func` is a TracePoint whose block (`TraceFunction`) calls the Proc with the six arguments. It always needs the line, so each `c-call` has the cost of asking the stack.
- To look for mistakes, run the snippets of `test/differential` with `-r` and a file that switches on a TracePoint for everything. They have to print the same, except for the names of loops in backtraces (as with `BOULE_LOOPS=0`).

### Lines and blocks

`line`, `b_call`, `b_return`, `binding` and a TracePoint with a target need probes in the compiled code (`Probes.cs`): `if (RT.Tracing()) RT.TraceLine(...)` before the first statement of each line,
and the same at the start and in a `finally` at the end of methods and blocks. In all code they would cost 5% and up to 30% in loops, so only this code has them:

- Files that mention the constant `TracePoint` or `set_trace_func`: the top level, the bodies of classes and the blocks in them, which may run already when it is enabled. Of the methods in such a file only
  those that mention one of them, call `enable` or `disable`, or make a Proc (`Fn.NeedsProbesAtOnce`). The others are as fast as elsewhere, and get probes when they are looked up.
- What is compiled while a TracePoint without a target waits for these events. The cache for compiled files is not used then.
- Methods that are called after `enable`. The lookup compiles them again from the source (`LazyUnit.ForTracePoint`), those in the compile cache, the standard library and DLLs that have their
  source embedded, too: `SavedUnit` knows the place in the source. `boule build` embeds none, so its DLLs have no events of lines and blocks, and a target in them is a NotImplementedError.

Not seen are the lines of other methods, and of blocks and class bodies of other files, that run already when a TracePoint is enabled, and of methods without a source or which import refinements (`SavedUnit.SeesRefinements`).

- Code with probes has no loops in place of blocks and no small methods inside it. All variables of methods that were compiled again are in an `Env`, for `binding`.
- A method with probes tells of its own `call` and `return`, so it needs no `TracedCode`. A block that `define_method` made a method of has both kinds of events (`TraceMethodStart`).
- `Signature.Events` has the lines with events, for `target_line` and for the error when a target has none, and is null for code without probes.
- Which statements have an event, and with which line, depends on the instructions that CRuby compiles, exactly as for `coverage`. So both ask `CoveragePlan`, see "Coverage".
- A `target` is found again by the place in the source (`TraceTarget`), because the code with probes consists of other classes.
- What compiled code remembers starts again in a method that was compiled again: `/#{x}/o` is evaluated once more.
- What is on is in `TraceWait` records that never change, because other threads can be in the middle of an event during `disable`.
- If all TracePoints for lines wait for the same `target_line`, `onlyLine` ends the event early, so a breakpoint costs little.

## Fibers

The `ACall*` bodies are .NET runtime-async methods. Code inside a Fiber runs those, so `Fiber.yield` can suspend at any depth. A
Fiber cannot suspend across an ordinary C# frame. That is why iterators live in `prelude.rb`: compiled by Verneuil, they get
both versions for free. Do not write a block-calling builtin in C# unless a yield across it is acceptable to lose,
or calling the block is the last thing it does: then `ACall*` only has to await that call, as in `HashFetch`.

Many C# methods call a method of an object, such as `to_s`, `inspect`, `hash` or `<=>`. `Core/InFibers.cs` gives the most frequent ones a second version for
Fibers, `Code.Waiting`, in one of two ways:
- An async version of the whole method, as for `Array#sort`, `puts` and `Class.new`.
- One that asks the objects for what the method needs, awaits that, and runs the method, which finds the answers with `AskNow`. `Array#inspect`, `join` and
  `Hash#key?` work so. The calls are the same ones in the same order, but all come before the method does anything. That is why it must not ask for more than
  the method does, and why `puts` and `print`, which write between two calls, are not made so. Each answer is used once: other code that runs meanwhile asks again.

These versions are delegates, so each call has a `Task`, and an error comes out of that by a throw that copies all .NET has noted about its way so far. In a recursion through thousands of
them that would take minutes. So `Begun` begins a new trace after a few times, as `Rethrow` does (see "Errors as results"). It does not help if the Fiber was suspended in the innermost one and
the error comes after that.

Both cost time when no object can suspend, so they first look for that (`Code.Needed`, `WaitingMethod`) and call the usual method then,
as they do for a wrong number of arguments. Compiled code does the same for a value
in a string, a key of a Hash literal and `case`. The versions are made with the first Fiber (`PrepareForFibers`), so a program without one does not pay.
Not covered, so a yield there is a FiberError: `==`, `eql?` and `coerce` that C# calls, implicit conversions such as `to_str`, `to_ary` and `to_proc`,
`respond_to_missing?`, `initialize_copy`, `const_missing`, hooks such as `inherited`, the body of a `class` or `module`, and `instance_eval` or `class_eval` of a string. Also `Hash[]`, the `hash` of a Struct, a Set or a Hash with
such objects in it, `Set#inspect`, `inspect` of an exception with its own `to_s` or of a class with its own `inspect` in an Array, `String` of an Array, `IO#<<`, and the message
of `Hash#fetch` for a missing key with its own `inspect`.

Only the frames of a Fiber can leave the stack, so somebody below has to run the next one: the loop in `FiberObj.Host`. It belongs to the root Fiber of the
thread, or to a Fiber that resumes another one, and calls `Step` for one Fiber after the other until its own is next. A Fiber that gives control to
another suspends and leaves its name in `ThreadObj.Next`. One that calls `resume` stays on the stack, since the other nearly always yields back to it; if
something else happens, as `Fiber#transfer` can go from any Fiber to any other, it suspends then. It cannot do that in an ordinary C# frame (`pinned`), so
going to a Fiber further down than such a frame is a FiberError. CRuby can do that.

### Fiber scheduler

`Fiber.set_scheduler` gives a thread an object of the program that waits instead of the thread (`Core/Schedulers.cs`). `SchedulerNow` is that object if the current
Fiber is not a blocking one, otherwise nil. Methods that wait have a version for it, as others have for objects that yield: `Scheduled` defines `Code.Waiting`, which runs the usual
method if there is no scheduler, so a program without one pays only for that look, and only in a Fiber.

- **Locks and queues.** `Mutex`, `Queue`, `ConditionVariable` and `Thread#join` have lines of `IWaits`: a thread, or a `FiberWaits`, which waits in `block` of the scheduler. Whoever
  wakes it calls `unblock`. That runs Ruby code, so `Unpark` only notes it, and `Tell` does it once no lock of C# is held. A Fiber that stands in a line but does not wait yet
  gets no `unblock`, because that would end its next wait. One whose thread has ended stays in the line, as nobody runs it any more; `IWaits.First` takes it out.
- **Files.** The methods of IO stay ordinary C#. `WithFile` runs one with a `WouldWait.Attempt` set. Where it would wait for the file, it throws `WouldWait` instead and leaves what it
  has read in the buffer. Then `WithFile` calls `io_wait` and runs the method again from the start. So a method that is run in this way must not lose anything before it waits: what it cannot put
  back it keeps in the `Attempt` (`readlines`), as well as what would take too long to copy each time (`Partial`). If the scheduler has `io_read` or `io_write`, those get an `IO::Buffer`.
- **Writes.** A write does not run again. What there is no room for goes into `Unwritten`, and `WriteRest` writes it. Until then the Fiber has the `Turns` of the file, so what others write
  comes after it. `Turns` goes to those that wait in the order in which they came, because what one has taken from the buffer can have older lines of the others. If an error ends the write, the rest is lost, as in CRuby, except for what came from the buffer. Otherwise `close` and the end of the program would wait for it.
  Standard output and error are no `IoFile` but a `StandardStream`, which does the same (`IWrites`). Its usual write is a single call that waits; only in a Fiber with a scheduler does it look for room first.
  What a waiting Fiber has not written yet (`WouldWait.Rest`) stays with the stream. If another Fiber of the thread does something there that cannot wait, such as `warn`, `system` or `close`, it first writes that rest
  (`AwaitTurn`), so nothing gets into the middle of a line.
- **Files and `eval`.** `require`, `load` and `eval` have versions for a Fiber, so a wait in the code that they run asks the scheduler. A Fiber that requires a file which another thread runs waits with `block`, too.
  So does one that wants the file of another Fiber of its own thread; without a scheduler that is a ThreadError, as nobody could go on. Who waits for whom (`WouldDeadlock`) counts per Fiber with a scheduler and per thread without.
  What a thread was loading when it ended is forgotten (`AbandonFiles`), so that others can load it. For the file of an `autoload`, code in a Fiber asks `ConstWaits` before it reads a constant, and awaits `LoadConst`.
- **Processes.** `Process.wait`, `system`, backquotes and `popen` call `process_wait`.
- **Closing.** `IO#close` interrupts the Fibers that wait for the file with `fiber_interrupt`, and closes it when they have left it.
- **The end.** `CloseScheduler` runs `scheduler_close`, or `close`, at the end of the thread, before `at_exit` in the main one.

Other than in CRuby: `io_wait` gets the `timeout` of the IO, not nil. `read_nonblock` does not call `io_read`. `io_pread` and `io_pwrite` are called only by
`IO::Buffer`, `io_close` and `blocking_operation_wait` only by C extensions. Names of hosts are looked up without letting others go on, unless the scheduler has `address_resolve`.

### Large methods

The JIT does not optimise a method of more than 60,000 bytes of IL, and one with more than 65,535 locals is an `InvalidProgramException`. Before that comes the memory: 20,000 statements
in one method took 2.8 GB. And long before that, from about 50 lines of arithmetic on, it stops inlining, so all operators and instance variables become calls and the method is 2 to 8 times slower.
So a body of more than 20,000 bytes (`LargeMethod`) is divided into several methods, `Pieces`.
Each call then makes an array for the variables of all pieces. For a method of which a call runs only a small part, such as a `case` with many branches, that costs far more than it gains.
So up to 60,000 bytes it is only divided if a call runs many operators and instance variables. `Work` estimates that from the syntax: branches count as their average, a loop as ten rounds. The method of a piece is named like the body, with `(part 3)` at the end, or `(fiber 3)` for the async body.

In a Fiber there is one more reason. The JIT follows at most 1,024 locals, and in an async method with more it keeps everything at each await. The size of the code, the time and the memory
for it then grow with the third power: a `case` with 90 branches took 55 seconds and 1.1 GB. So the async body is divided if the ordinary one has more than `LargeMethod` bytes of IL.

- The body is emitted twice, first only to measure how much IL each node takes (a `BodyWriter` without an `ILGenerator`). From that, `Pieces.Divide` decides which nodes get
  a method of their own. Of long lists of statements, of the branches of a `case` and of arguments, elements of an Array or a Hash and parts of a String (`ListNode`) it takes groups.
  The ordinary body is measured only if it has more than `FewToMeasure` nodes, so others take no longer to compile.
- All pieces share the variables: those that closures use are in the Env anyway, which is never made late here, and the others are in an array, not in locals of the method.
  Temporary values stay locals. A piece must not use one of the method around it (`Pieces.Holds`).
- A piece that calls no other one reads the variables that it has at least four times into locals first, and puts those that it may have changed back at its end (`TakeVariables`, `GiveVariables`). The JIT has locals in registers:
  arithmetic is up to 2.5 times faster. Not in the async body, not in a piece with a loop, where it was 10 to 15% slower on arm64, not in one with more than a call for three uses of variables, where it was 3 to 7% slower there, and not in a method with `rescue` or `ensure`,
  which would not see what a piece has changed before an error was thrown.
- A `return`, `break`, `next`, `redo` or `retry` that leaves a piece writes its number to the first place of that array and returns. The method that called the
  piece then does the jump, or leaves in the same way if it is a piece, too (`Fn.LeavePiece`, `CallPiece`).
- An error that a call returns ([Errors as results](#errors-as-results)) leaves a piece as its result. The piece has noted the place, so the method that called it only passes it on (`CheckFailedPiece`).
- A `case` with literals finds the piece with the right branch in a table, too, and does not call all pieces before it (`LiteralRun`).
- Lists of literals are there only once: the async body calls the pieces of the ordinary one, since nothing in them can wait (`Pieces.Shares`).
- Calls with a block do not become loops in there, and small methods do not become part of it. This is still faster than what the JIT makes of a method that it does not optimise.
- [Typed loops](#typed-loops) stay typed in the ordinary body, and are not divided then (`Pieces.Keeps`): they read the variables from the array before the first round and write them back at the end. One that is so large that
  the JIT does not optimise it is only kept if most of it computes in each round, and divided if most is in branches or calls. If it is even too large for a piece (`MaxPieceSize`), the whole body stays as it is, up to `MostWithLoop`.
- The pieces of a list put their elements in one array, which the method that has the list made (`Fill`). With a splat nobody knows the place of an element before, so each piece makes an Array of its own.
- In backtraces, the frames from a piece to the body are one line (`Backtrace.Raw`).
- With `--debug` and for TracePoint the ordinary body stays whole, so that the variables and lines are in one method.
- What cannot be divided is, for example, a single `when` with hundreds of values that are calls. The ordinary body stays whole then. The async one only calls it, and `Fiber.yield` in it raises a FiberError.
- `BOULE_PIECES=1` divides every body into the smallest possible pieces. `test/differential/pieces.py` runs the snippets that way, as they are and in a Fiber. Run it when you change something in
  `Pieces`, or when you emit code that keeps something in a local over several nodes or jumps in a new way.

Two more limits have nothing to do with the JIT. A class can have 65,535 fields, and each literal and call site is one, so there is another class for them after 50,000 (`Compiler.HolderOf`). And code that is nested
more than 22,000 levels deep, such as a chain of that many calls, is a SystemStackError when it is loaded (`PrismLoader.MostLevels`), as in CRuby, which gives up between 15,000 and 22,000. The stack is large enough for more, but each garbage
collection looks through all of it, so that takes minutes. In a thread with a small stack the end of that comes first (`Compiler.NeedStack`).

## Core classes

- An `RArray` can begin inside its .NET array: `shift` only moves the start, and `unshift` leaves room in front for more, so queues take the same time
  however long they are. There is no field for it, which would make every array larger and slower to read. Such an array says `size` 0 and has start and
  count in the free place `items[0]`. Reading it takes a slower path. Inside `RArray`, `start` and `count` are right for all kinds.
- `a[i..]`, `drop`, `first(n)`, `dup`, `replace` and the like do not copy 64 elements or more (`TryShare`): both arrays then have the same .NET array, and whichever changes first takes a
  copy (`Own`; `pop` and `shift` only make a part smaller). An array that starts at the first element is as fast to read as any other. Another one is a part (`IsPart`): `items` has start and count,
  and the `Whole`. Finding an element there takes 3 ns longer, so the part gets a copy once a program has read an eighth as many elements as it has.
  - A part has to have at least half of the elements, or it is copied: otherwise a program that changes an array and takes a small part of it in turns would copy all of it each time. It also
    has to be at least a quarter of the .NET array, also when `pop` or `shift` make it smaller, so it keeps at most four times its size in memory.
  - Code in `RArray` that changes elements calls `Own` first, within `Hold`, and looks at `items`, `start` and `count` only after that. Code that only reads uses `Where` or `Live`.
  - With several threads, taking a part sets `IsShared` without `Hold`, then looks at the version. A thread that changes the array takes hold first and looks at `IsShared` then, so one of the two notices the other.
- Methods without a block are C# (`src/Boule.Runtime/Core`), methods with one are Ruby (`prelude.rb`). Helpers that only the
  prelude uses start with two underscores, and `Primitive` holds its conversions and checks.
- Calls in `prelude.rb` find the methods that Boule comes with, because in CRuby such methods are C and call each other directly.
  `Array#map` must not notice that a subclass has another `size`. The compiler gives those calls a `Site` with `Core` set, and
  `RT.Start` marks what exists once the prelude is loaded. `MemberTable` keeps a copy when the program changes such a class.
  Exceptions, which are looked up as usual: the names in `Fn.AskedOf`, such as `each` and `<=>`; operators of objects; numbers that
  the program defines; and calls written with `__send__`. Iterate over an array of your own with `__each_element`, not `each`.
- `Enumerable` gets several yielded values as one array through `PackedBlock` (`__each1`), which allocates nothing for a single value.
- A chain of `Enumerator::Lazy` methods is one object: the source and a list of steps. Each iteration makes new lambdas from the steps, so
  counters and the like belong to that iteration, and several threads can use the same chain.
- An `Enumerator` calls a method of an object, whatever made it: `Enumerator.new` has a `Generator` for that, `produce` a `Producer`. `__run` does
  what `each` does, for methods such as `with_index` that ignore an `each` of a subclass. `next` runs `each` in a Fiber.
  Three things differ from CRuby on purpose: `with_index`, `with_object` and the like with a block work on a `Chain` and a `Product`, where CRuby raises
  TypeError; the `size` of a method without a block, such as `chain.map.size`, is known there, where CRuby has nil or raises TypeError; and
  `Enumerator.produce({a: 1})` starts with that Hash, which CRuby takes for keywords.
- C# methods show up in backtraces: those made with `D0`, `DN` and the like through their lambda (`BuiltinFrames`), so it must be written in the call.
  One that is a class of its own needs `[BuiltinFrame("Hash#fetch")]`, and its `Raw*` must not be inlined.
- Which kind of object `new` makes depends on the superclasses: one of them can have an `Allocator`. `RT.Alloc` remembers that a class makes plain objects (`RClass.MakesPlain`) until any class
  gets an allocator, because looking takes longer than making the object.
- The fields of a Struct are the first slots of its object, in front of the instance variables, so reading one costs no lookup.
  `StructFields` describes them for all objects of a class.
- Arguments go through `Convert.cs` (`ToLong`, `ToStr`, `ToAry`...), which implements `to_int`, `to_str` and `to_ary` with Ruby's
  error messages. Use `DA` to define a method with a checked argument count.
- `Normalizer.cs` does Unicode normalization itself, because .NET needs ICU for it and Boule runs without. Its tables are
  generated from CRuby's by `tools/generate-normalization.rb`; run that again when the target Ruby moves to a new Unicode version.
- `Transcoder.cs` converts text with the tables that CRuby has compiled, so that every byte and every error is the same. `TranscoderState.cs` has
  the encodings that need more than a table, such as ISO-2022-JP, and `Converter.cs` puts several steps in a row, as `rb_econv_t` does. The tables are in
  `Transcoders.bin`, which `tools/generate-transcoders.rb` makes from the source archive of CRuby; run it again when the target Ruby changes. Each file
  of tables is only unpacked when a conversion needs it. .NET's own encodings are not used, because their tables and errors differ.
- An `REnc` knows how long the characters of its encoding are from a small state machine. To add an encoding, add it to the list in `Encodings.cs` in CRuby's
  order, which `Encoding.list` shows, and to the end of the one in `NameText.cs`: DLLs have the numbers of that one in them, so they never change.
- Names of methods, variables and symbols are .NET strings. `NameText` says how one in another encoding than UTF-8 looks: it is another string than the
  same name in UTF-8, as in CRuby. Make a name from a String with `Str` or `NameText.Name`, not with `ToString()`, and get a symbol's bytes with
  `SymStr`. A String with a name in it, such as an error message, comes from `V` or `NameText.Text`, but text from .NET goes through `new RString(text)`: it can
  look like such a name when a surrogate pair was cut. Character codes are `long`, as some encodings have characters of four bytes.
- `Marshal` follows `marshal.c`: the order in which objects get their numbers has to be the same, or links in the data point to the wrong
  ones. Its data is not trusted. `Marshal.load` makes only what the C# code of a class can deal with: a plain `RObject` for `o`, unless the
  class is in `opaque`, because CRuby keeps its state in C. Add a builtin class there whose objects are a plain `RObject` with
  `@__` variables. Exceptions keep what CRuby hides in such variables, and `exceptionVariables` has their names in the data. To test a change,
  damage dumps and load them: only Ruby exceptions may come out.
- `Array.allocate` and friends create the right storage for subclasses; literals and results are always plain classes.

### GC, ObjectSpace and objspace

.NET owns the memory, so these tell what .NET knows. What it does not know raises NotImplementedError with the reason (`RT.Impossible`), and `respond_to?` says
false, as in CRuby for functions that a system lacks. No method returns a number that only looks right.

- `GC.stat`, `GC.config` and `GC::Profiler` only have what `GC.GetGCMemoryInfo` and the counters of .NET give. The profiler gets its records from an
  object whose finalizer runs after each collection, so when several follow each other at once, it can miss some.
- `ObjectSpace.each_object` finds classes, singleton classes and modules in weak lists that the runtime has. For all other objects `HeapWalk.cs` asks .NET, which tells only a profiler
  (`ICorProfilerInfo15::EnumerateGCHeapObjects`). So the first call sends .NET the request that diagnostic tools send, over its socket or pipe, but to its own process: load librbs as
  a profiler. `eng/heap-walk.c` there asks for no events, so programs do not get slower, also afterwards. .NET stops all threads and calls it for each object; it makes
  a weak handle for those that derive from `RBasic`, because objects move once the threads go on. If diagnostics are off (`DOTNET_EnableDiagnostics=0`) or a profiler is there already, it is a NotImplementedError.
  A full collection comes first. Left out are objects without a class or shape (internal ones, or another thread is just making them), numbers that are no objects, and Symbols.
- `ObjectSpace.memsize_of` (`ObjectSpaces.cs`) measures: it makes an uninitialized object of the .NET type and looks how many bytes the thread has allocated. To that
  it adds what only this object uses, which it finds through the fields (reflection): arrays, collections and small objects of the runtime. It stops at other objects
  of Ruby, which are what `reachable_objects_from` returns. An RBasic without a class, such as the `Trace` of an error, and the hash in a Set are not among them, but what
  they refer to is. For blocks, a Binding and methods from `define_method`, these are the values of the variables around them (`Env`); CRuby has an object of its own in between.
  Not found: what a waiting Fiber has in local variables that no block uses, which only .NET knows. Memory outside of .NET is in `RObject.SizeOutside`: for a struct of C its dsize function tells.
  Slots inside of an object are inline arrays, of which reflection sees only the first element, so instance variables and members of Structs are read by name.
- The numbers are not those of CRuby, whose objects look different. `ObjectSpace.dump` leaves out what only CRuby has, such as `slot_size`.
- `ObjectSpace.dump_all` dumps the objects that `each_object` finds. It has no records for roots and shapes, and `full: true` changes nothing.
- `ObjectSpace.trace_object_allocations` (`Allocations.cs`): the constructors of `RBasic` look at one static field, which costs nothing that can be measured. While it is set, they note where the
  program is, in a table that does not keep the objects alive. An object that a method of Boule makes counts for the method that the program called, which is CRuby's answer in most cases.
  The place comes from the .NET stack. .NET always walks all of it, so each object takes longer the deeper the calls are: about 35 µs with 10 calls and 800 µs with 3000. Endless recursion
  that makes objects while they are traced takes minutes to raise SystemStackError.

## require and autoload

- `Features.cs` has `require`, `load`, `$LOAD_PATH` and `$LOADED_FEATURES`. A file that is being loaded has a `Loading`. Other threads that
  require it wait; if that would be a deadlock, or it is the same thread, `require` returns false, as in CRuby. If the file raises, the next
  thread in line loads it.
- As in CRuby, `require` follows the symbolic links of `$LOAD_PATH` only when that has changed (`SearchPath`), and freezes the strings in it. Until then it does not
  notice that a link points elsewhere. Unlike in CRuby, a change does not count if the same objects are in the same places at the next `require`, as after `$:.push(x); $:.pop` or `$:[0] = $:[0]`.
- Whether an autoload still waits for its file depends on `$LOADED_FEATURES` and on what is being loaded, not on the disk (`IsProvided`).
- What a program does to `$LOADED_FEATURES` counts: the sets for quick lookups are made again when the array has changed.
- Files inside a DLL (`RT.Packed`) come before those on disk.
- `src/Boule.StandardLibrary` is the part of the standard library that Boule has, Ruby files and C#. What is there without a `require` belongs in
  `Boule.Runtime`. The Ruby files are copied to the directory `rubylib` next to the runtime, which is the last entry of `$LOAD_PATH`.
  [The build compiles them](#start-up). They come from three places. `lib` is Boule's own. `cruby` has files of CRuby that are in no gem, copied by
  `eng/update-stdlib.sh`. Those are unchanged; one that needs changes goes to `lib` and says so in a comment. All others are [unpacked from gems](#gems-of-the-standard-library)
  by the build. Files of others are listed in `THIRD-PARTY-NOTICES.md`.
- A Ruby file that needs C# starts with `Primitive.load_library "StringIO"`. That calls `Define()` of the class
  `Boule.StandardLibrary.StringIO`. The assembly is loaded by the first such call, so other programs do not pay for it. If the objects of a
  class have C# fields, `Define` sets `RClass.Allocator`. It gets the class from `LibraryClass`, because the program may have begun it already. The assembly sees the internals of the runtime, so both are always released together.
- `require "x.so"` also finds a Ruby file `x.so.rb`. `$LOADED_FEATURES` and `resolve_feature_path` call it `x.so.dll`, the end that `RbConfig` names, so libraries that are only C in CRuby, such as `etc`, have such a name. So the unchanged Ruby files of a library that is partly in C, such as psych and bigdecimal, get
  Boule's file in place of the C part.
- `Compression` in `src/Boule.StandardLibrary` is zlib in C#. .NET's own compresses to other bytes, and cannot continue after damaged data (`Inflate#sync`) or
  copy a stream. `ZlibStream` gives the output as much room each time as CRuby does, because the size of stored blocks depends on it.
- `prism` is Prism's own Ruby library, the version that comes with CRuby. Its `prism/ffi.rb`, which needs the ffi gem and C headers, is replaced by one
  that calls the C library through `Prism.cs`. That is the same library, in the same version, as Boule's compiler uses. A newer gem brings its own `prism/ffi.rb` and compiles its own C library
  (`C_LIBRARY_GEM` in `own_gems.rb`), so both versions are then in the process.
- `ripper` is not CRuby's, which is a C extension around CRuby's own parser, and does not load the library `prism`, so that a program can use any version of that.
  Ruby 4.1 does the same with a copy of Prism of its own. `Ripper.cs` calls the C library that Boule's compiler uses. `lib/boule/syntax.rb` reads what that
  returns into the module `Boule::Syntax`, whose nodes, in `boule/syntax/nodes.rb`, `tools/generate-syntax-nodes.py` makes from the same `config.yml` as `Ast.g.cs`. `walker.rb` walks the
  tree and lists the parser's events in the order of CRuby's, each with the token after which it is due and whether the parser has to see the next token to know that.
  `events.rb` then calls the handlers, tokens and events in turn. `tokens.rb` makes `Ripper.lex` of the tokens. It and the walk began as `Prism::Translation::Ripper` of
  Prism 2.3.0. A `Ripper` itself has only the variable `@__events`, so a subclass can have any names. To compare it with CRuby's, log all events of many files with both.
- `did_you_mean`, `error_highlight` and `syntax_suggest`, which add to the messages of errors, are CRuby's. CRuby loads them at every start. Here they wait until there is a message to
  show, or the program names one of them (`MessageHelpers.cs`), because loading them takes longer than starting does. All are loaded together, so that their methods come in
  the same order as in CRuby. Only `NameError.ancestors` and the like can tell that they are not there yet. A program that .NET hosts gets none of them.
  The patches of the last two change one line each, for `lib/boule/error_highlight.rb` and `syntax_suggest.rb`. Those have, for these libraries alone, what Boule lacks: of `RubyVM` the syntax
  tree for a place in a backtrace. [Its number](#line-numbers-and-backtraces) comes from `Primitive.node_id`, and
  `Boule::Syntax` finds the node. The library `prism` could do that, too, but takes much longer to load.
  `syntax_suggest` tries many versions of a file with the parser and stops after a second, so it only asks the C library whether there is an error, without making a tree.
- `Digest` leaves the hash functions to .NET, except RIPEMD-160, which .NET does not have. The class directly below `Digest::Base` decides by its name which one it is.
  A C extension can bring one of its own (`digest-blake3`): `c/include/ruby/digest.h` gives its metadata methods that call the functions in C, and `CHashing` calls those.
- `boule gem` and `boule bundle` run CRuby's RubyGems and Bundler, whose files the build takes unchanged from the gem `rubygems-update` and puts next to `rubylib` in the output. Only their programs and the `.gemspec` files of Boule's libraries are in `src/Boule.StandardLibrary/rubygems`.
  Only `boule/original_rubygems.rb` puts them into `$LOAD_PATH`, and takes the small `Gem` away. `rubygems/defaults/boule.rb` has what is different on Boule: where gems go,
  C extensions, and that Boule's own libraries win over gems of the same name with a C part. The build compiles these files into `boule.rubygems.dll`, together with the
  `.gemspec` files of Boule's libraries, since compiling them each time took half a second. The DLL has no native code, which would be 200 MB. Programs that `bundle exec` starts get the small `bundler/setup`.
- For all other programs, `Gem` and `Bundler` are Boule's own, small versions in `lib`; only what computes with versions is RubyGems' own code, from `rubygems-update`. `Gem` is an autoload, so
  programs without gems do not pay for it. If a program requires a file that only the original ones have, `boule/original_in_program.rb` puts those in their place, with the same gems in use.
  The module `Gem` and the classes for versions and errors stay the same objects. A `require` that finds nothing asks `Gem.try_activate`. That reads the first lines of the
  `.gemspec` files, which have the name, version and directories in a comment, and the rest only if somebody asks. Gems are looked for where `GEM_HOME` and `GEM_PATH` say, next to the `ruby` in `PATH`,
  and in the user's directories for Boule and for CRuby; if one is still missing, Boule asks that `ruby` once. `Boule::OWN_GEMS` lists the gems that Boule's standard
  library contains, and which of them win over an installed gem, because their C part is C# in Boule. That C# also serves newer versions of the gems with `:older`: the gem's
  `require "psych.so"` finds Boule's `psych.so.rb`, since these gems are never compiled. Before a gem gets `:older`, run the tests of its newest version.
  A gem with `:compiled` is compiled when it is installed, and is used only if its `lib` has an `x.so.dll`. Boule's own files that replace such an extension must be called
  `x.so.rb`, because `require "x"` takes any `x.rb` in `$LOAD_PATH` before an extension, as in CRuby, but `x.so.rb` after one.
  Where a newer version calculates something else, the C# asks for the version (`BigDecimal.Newer`). `io-console` has nothing but C,
  so `lib/boule/newer_console.rb` adds what is new in version 0.9.
- The small `Gem` lists CRuby's Bundler as a gem, too (`Gem::Specification.__bundler`), but without files for `require`. So `Gem.bin_path("bundler", "bundle")` gives its program, which `rails new` runs in a process of its own.
  Another version that is installed is not listed.
- `Boule::EXTENSION_NOT_NEEDED` has the gems whose C extension is not compiled because Boule has a file in its place: `debug`, and `bootsnap`, where it is empty, as the gem requires the extension everywhere but only uses it in CRuby and TruffleRuby.
- `mini_racer` loads its extension with a second one, by `dlopen`. `lib/boule/mini_racer.rb`, which runs after the gem's `version.rb`, takes the place of that. Like `sassc`, the gem finds the file by `RbConfig::CONFIG["DLEXT"]`, which is therefore `so.dll`.
- `autoload` puts an `Autoload` object in the constant table, in place of the value. Only the functions in `Autoload.cs` may see one. While its file is
  loading, the constant exists for the thread that loads it, and the others wait; until then `RClass.K` keeps the new value apart, and call sites
  do not cache constants.

## concurrent-ruby

The gem `concurrent-ruby`, which most of Rails needs, asks for `RUBY_ENGINE` when it is loaded, and for an unknown engine takes a `Concurrent::Map` that a block cannot use while it computes a value for it.
`RT.RequireFile` therefore runs `boule/concurrent_ruby.rb` right after the gem's `concurrent/utility/engine.rb`. It makes `Concurrent.on_cruby?` true:

- The classes for CRuby lock everything that takes several steps themselves. For the rest they rely on single methods of Array and Hash being one step, which Boule
  [promises as well](#arrays-hashes-and-strings-shared-by-threads). `MriMapBackend` reads its Hash without a lock and writes with one.
- Two parts rely on CRuby's lock and are replaced: `full_memory_barrier`, which does nothing there, and `attr_volatile`, which makes ordinary instance variables there. Here they have the barriers of the processor.
- The extension `concurrent-ruby-ext` is not loaded, as its C code assumes the lock.
- The classes for TruffleRuby would fit threads without a lock, too, but then Boule would have to define the module `TruffleRuby` with whatever the next version of the gem expects of it, and
  every method of `Concurrent::Array` and `Concurrent::Hash` would lock.
- With a version of the gem that has `Concurrent.on_boule?`, the file does nothing. For any other new version, look at each place that asks `on_cruby?`.

## Rails' page for errors

When a template raises, `ActionDispatch::ExceptionWrapper` and `ActionView::Template` ask `RubyVM` for the place in the line without looking whether there is one. Boule has none, not even a part, because gems
would take it for CRuby. So the page failed itself, and only the text for users was left.

- `RT.RequireFile` runs `boule/rails/template.rb` and `boule/rails/exception_wrapper.rb` after the files of the same name (`additions` in `Features.cs`). Each replaces one method `spot`, if there is one.
  Rails 7.1 to 8.1 have the same two.
- `Boule.error_place(location, source)`, in `boule/error_place.rb`, finds the place. Both files use nothing else of Boule, so that they can become a gem that is updated on its own. That is why this method has to stay as it is.
- It searches with `Boule::Syntax`, as the numbers of nodes only fit the version of Prism that compiled the code. Rails uses the gem `prism`, which may be another one.
- If anything fails in there, because Rails has changed, the page shows the line without a mark.

`rails new` also adds the gem `web-console`, which shows a console on that page. It needs the bindings of all frames of an exception from the gem `bindex`, which has C code for CRuby and Java code for JRuby, and for
other engines not even the method `Exception#bindings`. So the page failed with it, for a wrong URL, too. `boule/bindex.rb` adds the two methods after the gem's `skiptrace.rb`.

- Compiled code does not keep the variables and the `self` of a frame without `binding`. Each frame therefore gets the same binding, that of the main object. The console can use the classes of the app (`Post.count`) and its
  own variables, but not those of the action that failed, whichever frame is chosen.
- `binding.console` in the code of the app opens the console there, with everything, as `binding` is compiled for that.

## power_assert

The gem `power_assert`, which `test-unit` needs, shows the value of every call in `assert { a.size == b }`. It asks for `RubyVM::InstructionSequence`, and takes the values from a TracePoint that it switches on for
each assertion. That does not fit Boule: it has no `RubyVM`, operators have no events, and switching a TracePoint resets all call sites, which takes about 5 ms.

- `RT.LoadPowerAssert` runs the gem's `power_assert.rb` with `load(file, module)`. That module has a `RubyVM` with the few methods that the gem calls, so only the files of the gem see one, and none is changed.
- The compiler puts a check after each call in the block of a call named `assert` or `is_asserted_by` that has no receiver (`FindReported` in `Compiler.cs`): `if (isRecorded) RT.Record(value, name, line)`. This does not
  depend on the gem, since a test file is often compiled before it requires `test/unit`. Blocks further in and loops have no checks, as the gem shows nothing of them.
  Code that [runs step by step](#code-that-runs-step-by-step) does the same (`Stepper.Recorded`).
- `isRecorded` is set once, at the start of the block, by `RT.IsRecorded(block, line)`: only the block that the gem calls gets true, not that of an `assert { }` without the gem in the code under test. `line` is where the block
  calls a method first. The message shows that line if there is no value, such as after an error in the first call.
- `boule/power_assert.rb` puts a module in front of the gem's `Context`. While the block runs, the current Fiber has a `Recorder`, which keeps the values. The line is only parsed when somebody asks for the message.
  `invoke_yield` is compiled as a part of the gem's own file, so that test frameworks leave it out of backtraces.
- A version whose `Context` is built in another way (before 3.0) is a LoadError, and `test-unit` then has its simpler `assert { }`. For a new version, compare the messages with those of CRuby.

## The gem debug

The gem's Ruby files are used as they are. What its C extension does comes from Boule (`lib/debug/debug.so.rb`, `lib/boule/debug_gem.rb`, `Core/Debugger.cs`), and its files get a private `RubyVM` and `ObjectSpace`:
they are loaded with `load(file, module)`, so the rest of the program sees none.

- `CodeSequence` stands in for `RubyVM::InstructionSequence`. Boule has no instructions; the gem only needs to know which methods, blocks and classes a file has, their lines with events and the names of variables.
  `SourceParts` reads that from the syntax tree when the gem asks, so nothing is kept for it otherwise.
- The gem needs `self`, the binding and the callee of every frame, and .NET's stack has none of them. Once the gem is loaded (`RT.HasDebugger`), files that do not come with Boule are compiled with [probes](#lines-and-blocks),
  which also keep a list of the frames of each Fiber (`EnterFrame`, `LeaveFrame`, `DebugFrame`). The other frames come from the backtrace, without variables.
- `traced` then always has a flag for these frames, so call sites look methods up again, and methods that were compiled before get probes when they are called next. Without the gem nothing of this is in the code.
- The gem comes with Boule as one that [counts as installed](#gems-of-the-standard-library), so its files and those of `irb` are in a DLL without probes. The methods in which the gem stops itself (`debugger`, `setup_initial_suspend`) are compiled again
  from their source when they are called. So are those of the library with a breakpoint (`NeedsProbes`, `TraceTarget.IsIn`), which `debug` in irb needs, as it stops in `IRB::Irb#debug_break`. `debug/prelude.rb` has its probes from the build, since its `debugger` runs before the gem is loaded.
- A method that contains `debugger` or `binding.break` has probes from the beginning (`MayStop`), because it is often running already when the gem is loaded. The code outside of methods has them, too, if it is anywhere in the file, so that `next` finds its way there. Other methods are as fast as before.
- The gem compares `frame_depth` between events to know when `next` and `finish` are done. Only differences count, so it is the number of noted frames, plus those the gem's own code adds (`more_frames`).
- A Fiber that `Enumerator#next` makes counts the frames that CRuby has in C at its beginning (`FramesOfEnumerator`), otherwise `next` would stop in there.
- For a breakpoint at a line, the gem looks through all code there is (`ObjectSpace.each_iseq`). `ObjectSpace.in_file` limits that to the file of the breakpoint, so no other file is parsed.
- A `call` event has the line of the first statement of the body in the gem and in backtraces, not that of the `def`.
- The body of a class that has probes tells of its own `end` (`LeaveFrame`), so the frame is still there when a breakpoint stops at that line.
- A method in C has no place in CRuby 4.0, and an editor then leaves its frame out. Boule gives the place of the caller, as older versions of CRuby did, except to an editor (`boule_debug_editor`).
- `Binding#irb` is left out of the frames, because irb looks for it at `<internal:prelude>`.
- `rdbg --stop-at-load` stops while `-r` loads the gem. No Ruby code runs then, so there is one frame that stands for the `require`.
- `test/debug_gem/run.py` compares sessions with CRuby word for word. For a new version of the gem, run its own tests (`test/console`), too.

## Gems of the standard library

`eng/gems/gems.json` lists the gems that Boule comes with, in the versions of CRuby 4.0.10. Their files are not in the repository. The tool in `eng/gems`, which the build
of `Boule.StandardLibrary` runs, downloads them from rubygems.org, compares the SHA-256 and unpacks them to `artifacts/gems/files`: the Ruby files, and the licences, which go to
`licenses` in the output and in the NuGet package (the gem `forwardable` has none, see `THIRD-PARTY-NOTICES.md`). Only a build needs this. Whoever runs Boule or uses the packages does not download anything.

- The gems stay in `artifacts/gems/cache`. To build without a network, put them there first, or keep that directory in a CI system.
- The tool does nothing if neither the list, the patches nor the tool itself have changed.
- `kind` is what the gem is in CRuby 4.0.10: `default` or `bundled`, and for most of the bundled ones `installed`, see below. The others were there first, and programs without gems find them. Under Bundler, `require` finds a bundled gem only if the Gemfile
  or one of its gems names it, as in CRuby (`Boule.__only_bundle`, also for CRuby's own Bundler). CRuby's `bundled_gems.rb`, unchanged, then says what to add. Programs without Bundler, and DLLs that were built from a
  Ruby project, find all of them. `extra` is what CRuby does not have as a gem, and `tool` is only for `rubygems-update`.
- An entry without `sha256` is not downloaded: the library is all C in CRuby and C# here, or CRuby has changed it and it is in `cruby` (`cgi`, `pathname`). Its version is what RubyGems and Bundler are told.
- `without` is a regular expression for files in the gem's `lib` that are left out.
- `patches/<name>.patch` changes a gem, as `diff -u` writes it, with paths from the gem's `lib`. It has to fit exactly, otherwise the build fails. The one of `timeout` is a change that CRuby 4.0.10 has and
  the gem does not. The one of `rbs` lets `rbs prototype runtime` do without `RubyVM`, which would not help it in CRuby 4.0 either. For `ffi` and `fiddle` see [below](#ffi). In a few other files CRuby has different comments than the gem.
- The build makes `boule/gem_versions.rb` from the list, for `lib/boule/own_gems.rb`, which says which libraries win over an installed gem.

**Gems that count as installed.** CRuby installs its bundled gems like any others, and so does Boule with those of the kind `installed`, such as `csv` and `irb`. They are in the directory `bundled`, which has the form of each directory
in `Gem.path`: `gems/csv-3.3.5/lib`, and `specifications` from the repository. Both the small RubyGems and CRuby's have it in `Gem.path`.

- So a newer version that is installed wins, `gem "csv", "3.3.4"` works, Bundler does not install what is there, a `GEM_PATH` without a colon at its end hides them, and gems find their data files, all as in CRuby.
- The gems that a CRuby on the machine has go after them, also newer ones. A newer `rdoc` needs the C extension of `rbs`, and without it `irb` ends when Tab is pressed.
- A .NET program that embeds Ruby finds only these with `require` (`Gem.__try_activate_bundled`), also for what they need, so that it does not depend on the machine.
- The Ruby files are compiled to `boule.bundled.dll`. Their RBS types (`sig`) are left out, so nothing checks them. `programs` in the list names those in the gem's directory `bin`, where many gems have scripts for their developers. All of `exe` is taken.
  `directories` names others that the gem reads, such as `core` of `rbs`.
- `extension` marks a gem with C files. The build has `boule gem install` compile them to IL (`eng/bundled-extensions.rb`, into `artifacts/extensions`), and the same `.so.dll` works on every system. That needs what
  [such gems need](gems.md#c-extensions). Without it the build gives a warning, and `require "rbs"` is a LoadError; `eng/pack.sh all` then stops. Boule for another system cannot run here, so for it the file has to be there from a build for this one.
- `binding.irb` works under Bundler without `irb` in the Gemfile, as in CRuby: `Gem.__force_activate` adds it and what it needs to the bundle. A program that was built with a Gemfile does not have it, and says so.
- `rubygems/bin` has their programs, for `boule irb`, `boule -S` and `bundle exec`.
- A published program has them in its directory, unless it has a `Gemfile`: its gems are copied from here to `vendor/boule/gems` like any others, and the rest would only be in the way (`ProgramBuilder`, `FindBundledGems` in
  `src/Boule.Sdk/Sdk/Boule.targets`). A library and a C# program keep them. So that the next build of a project does not take them for its own files, `bundled/gems` is left out of `RubyCompile`,
  and the target `LeaveOutPrograms` (`FilesOfPrograms` in `ProjectFile.cs`) leaves out the other Ruby files of such a program, which it knows by its `boule.rubylib.dll`.

To update a gem, change its version and `sha256`, build, and run `eng/default-gems.rb`. The C# for a gem can depend on the version: `BigDecimal.cs` and `lib/bigdecimal.so.rb` name the one in the list, and
the version of `prism` is also in `eng/build-prism.sh`.

## FFI

`require "ffi"` loads the Ruby files of the ffi gem. Those that differ are in `eng/gems/patches/ffi.patch`. The C# in `Foreign` replaces the gem's C
extension. A program with the gem installed gets the same files: for engines it does not know, the gem's `ffi.rb` steps aside and requires
`ffi.rb` again. `fiddle` has a backend that uses ffi, for Rubies other than CRuby, so it needs no C# of its own.

- Changed in the gem's files: `types.rb` and `dynamic_library.rb` do not need `File.open` and `File.binread`; `platform.rb` asks `RUBY_PLATFORM`, not
  `RbConfig`; `library.rb` and `variadic.rb` define methods with blocks, because strings of code are compiled in each run; `ffi.rb` has
  nothing about `fork`. Not included: `ffi/tools`, and `types.conf` of platforms on which Boule does not run.
- Changed in Fiddle, in `fiddle.patch`: `fiddle.rb` does not need `File.open`, nor ask `RUBY_ENGINE`, which is "ruby" in an `extconf.rb`; `import.rb` defines methods with blocks, and in Windows `ffi_backend.rb` finds `FillConsoleOutputCharacterA` without its `A`, too, as `handle.c` does.
- `FfiCompiler` emits a method for each signature that converts the arguments and calls the function with `calli`. The same signature in
  another place shares it. A struct by value is a .NET struct with the same fields at the same offsets, from which the JIT works out the
  registers.
- A String is pinned, not copied, with a zero byte after its end. For `:pointer`, C may write into it.
- A callback is a delegate. Exceptions cannot pass C code, so what a block raises (or `break`, `throw`) waits in `FfiThread.Raised`
  until the call to C returns. Until then further callbacks return zero without running. If C calls from a thread of its own, the error is printed.
- `FFI.errno` is saved after each call and put back before the next, because .NET calls C in between.
- .NET cannot call functions with `...` on Unix. On x64 they need the number of vector registers in `al`, which a few bytes of machine code set
  (`FfiVariadic`). This does not work where the system forbids new executable memory. On Linux arm64 such a call is like any other. macOS on arm64
  wants everything that `...` stands for on the stack: zeros fill the registers that are left, and the rest is passed as 64-bit integers. On Windows
  numbers with a point go where integers would go. A struct for `...` raises NotImplementedError on both. Windows on arm64
  uses the registers for integers also for what comes before the `...`; that follows Microsoft's documentation and has never run.
- There is no lock like CRuby's, so other threads run during every call and `blocking: true` changes nothing.

## Objects in C

`Boule.CApi` is the start of support for the C extensions of gems, through CRuby's C API. The next section has the functions. Here is what they stand on: how
long an object lives that C refers to, and at which address.

C sees an object as a `VALUE`, an address. .NET moves objects and does not look into C's variables and structs. CRuby scans the C stack and asks
the mark functions of the extensions. Boule can do the second, but not the first.

- **Slots.** A `VALUE` is the address of a slot, 64 bytes of native memory that begin like `struct RBasic` and, for a `T_DATA`, like
  `struct RTypedData` or `struct RData`, because macros of `ruby.h` read those fields. The slot has a weak `GCHandle` to the object. A hash table by identity
  finds the slot of an object; a field in `RBasic` would make every String and Array larger, also in programs without extensions.
- **An object keeps its slot until .NET has collected it**, also when only Ruby refers to it. C keeps `VALUE`s that it knows to be alive for another
  reason, such as those of a constant or an instance variable.
- **During a call, everything that C has seen stays alive** (`Context.Held`): it can be in a variable. So one long call that makes many objects frees
  them only when it returns.
- **Afterwards, what the mark functions mention stays alive.** `Collect` calls them all and puts what they mention into `DataObject.Marked`, an
  ordinary reference, so that .NET finds cycles between Ruby objects and structs. Between two collections everything that C has seen is kept
  (`recent`), because C can store a `VALUE` without telling anyone. `Collect` costs as much as there are objects with structs, so it runs after about as many
  new ones.
- **`Collect` can run while other calls are suspended**: C called Ruby code, and that calls C again, or another thread does. Such a call may have
  taken an object from a struct that does not mention it any more. What the structs drop is therefore kept by every suspended call that could have
  seen it (`Frame.Extra`), which is each one that was not yet suspended when C first saw the object (`Born`, `Left`, both by `clock`).
  When the call returns, it may have stored the object somewhere, so that goes to `passed`. The next `Collect` gives it to the calls that are suspended then. With
  several threads there are always some, so an object is passed on only twice (`MostPassed`) if C has not used it since and no struct mentions it: C would have to pass it
  from call to call through structs all the time and never call a function with it.
- **`Collect` replaces the old references only when it has asked all mark functions.** .NET can collect at any time, and C may have moved the last
  `VALUE` from a struct that comes late to one that came early.
- **Free functions** run on a thread of the program, not on that of the finalizers, which only put the object into a queue. Objects that die together can
  refer to each other, and a mark function reads the structs of others. So `Dying` waits until all that died together are in the queue.
  `FindUsed` takes out those that C can still have, with all that they mention: it has seen one again, through a pointer that keeps nothing alive, or a suspended call may have read it from a struct.
  What a dead struct mentions goes to the suspended calls, too (`PassOn`), before `Bury` frees it, but only to those that can have it: they began before C could use
  that struct for the last time (`FindSeen`), and shared a struct with another call. With several threads there is always some call, and without this, memory grows. The wait happens under `ExtensionLock`: a finalizer
  in C# must not wait for something that needs C.
- **When `Collect` runs**: after enough new objects or bytes, soon after .NET has collected (`IsTime`), since a struct can own a connection or a file, and for `GC.start`, which returns when
  all that is dead has been freed. `Sweep` never runs while mark functions do: one that raises makes objects, and so may need slots.
- **When there are more than 65,536 slots**, .NET collects the young objects at once, because most of what an extension makes dies young. If more than half of the slots are still in use, it is asked for a collection of all
  generations in the background (`CollectMeanwhile`), and one of the calls after that takes back the slots. Waiting for it stopped a Rails application with sqlite3 for half a second about every 100 requests.
  The next one comes at twice the slots that were in use when it was asked for. Only with twice as many again, or for memory that .NET does not see, does the program wait. The cost is memory: a program that keeps 60,000 objects
  of msgpack and makes a million took 900 MB instead of 660 at most.
  A collection in the background moves nothing, so gaps are left between the objects, and with 125 MB of objects in use the memory of .NET grew to 380 MB. So `CloseGaps` makes the program wait for one that moves them when there
  are more gaps than objects: in the Rails application once in about 3,000 requests, for 0.3 s.
- **Bytes of a String** are pinned from the first `RSTRING_PTR` until the string dies or gets other bytes, with a zero after them.
  A dead string is unpinned by `Sweep`, which therefore also runs when much is pinned.
- **`ExtensionLock`** is CRuby's GVL, for C code only: extensions rely on being alone. It is free while C calls Ruby code: each function of the API that can run any
  (also `inspect` for an error, or `hash` of a key) does so inside an `Outside`, and converts every `VALUE` before or after it. `Frame.Left` says when a call went outside. Free functions do not change
  it, since the call around them is outside already. A program with one thread never takes the lock.
- **`NativeMemoryUse`** counts what `xmalloc` hands out. .NET sees only a small object that owns a large struct and would collect far too late.
- **`ExtensionCode`** goes with every function pointer. Extensions that are compiled to IL each have their own numbers for functions.

`BOULE_CAPI_STRESS=1` collects after every call, which finds objects that are not kept, and ends the process if a `VALUE` is converted without the lock of C, or if the API calls Ruby code that uses C while it has the lock. `test/capi` runs random programs that use objects as C does, with one
and several threads.

## C extensions

An extension is normally compiled to IL, by clang and [Rilica](https://github.com/mayuki/Rilica), against CRuby's own headers. So C and C# call each other as .NET methods do,
and an exception of Ruby is a .NET exception that passes the functions of C.

- **`boule gem install`** runs the `extconf.rb` of a gem as CRuby does. `lib/mkmf.rb` only sets what CRuby's own `mkmf`, copied unchanged, reads in `RbConfig`: `CC` is clang, which writes bitcode,
  and the linker is `lib/boule/link_extension.rb`. This calls Rilica inside the process of Boule, so the command `dotnet` is not needed. mkmf believes that it compiles for another machine,
  and then finds out sizes and constants without running a program.
- **`CCompiler`** (`lib/boule/c_compiler.rb`) has the settings, and downloads an archive with Rilica, libLLVM, musl and CRuby's headers. `eng/build-c-compiler.sh` makes it. Its version and
  the checksum of each archive are in that file, so a copy of Boule always uses the same compiler. `BOULE_C_COMPILER` names a directory to use instead, `BOULE_C_COMPILER_URL` another place
  to download from, with the same checksum, and `BOULE_CLANG` another clang. Rilica cannot read the bitcode of a clang that is newer than its libLLVM.
  The archive has the other libraries that libLLVM needs, but not `libstdc++` and `libgcc_s`, so that nothing in it is under the GPL. .NET needs these two as well, so they are there; `problem` looks whether `libstdc++` is new enough.
  The archive for macOS is that for Linux with another libLLVM (Homebrew's, since the one of NuGet needs macOS 26) and with a second `config.h`, that of macOS, in `ruby/native` for machine code: `eng/port-c-compiler.sh`. That for Alpine Linux is made in the same way, with the libLLVM of its own packages. clang adds `-lssp_nonshared` there, which `link_extension.rb` leaves out.
  `tools/ar` in it is LLVM's, because Apple's `ranlib` throws bitcode out of archives.
  That for Windows also has clang, as hardly anybody has one there. The rest comes from MSYS2, which `CCompiler.use_msys2` finds.
  C runs on Linux there, too, so for `extconf.rb` both `RUBY_PLATFORM` and `host_os` are those of Linux, on macOS as well.
  Gems then start `configure` as on Linux, which Windows cannot do itself: `mkmf.rb` puts `sh` in front.
- **C libraries that a gem brings along**, such as libxml2, have a `configure` that asks clang for programs, only to see whether they can be linked. `CC` therefore names a linker (`CCompiler.linker`),
  which calls `link_extension.rb --program`. `ProgramCheck` reads the names in the bitcode with libLLVM and says which functions there are not. That is much faster than compiling to IL, and `configure` runs none
  of these programs because it is told that it compiles for another machine. pkg-config finds nothing of the system, whose libraries are machine code.
  `mkmf.rb` also removes `CC`, `CFLAGS` and the like from the environment, since `configure` would prefer them.
- **Variants of a gem for one platform** contain extensions for CRuby. `Gem.boule_for_cruby?` (`rubygems/defaults/boule.rb`) recognizes them, and `Bundler::GeneralVariant` (`boule/original_bundler.rb`) takes the general one of the same version instead.
- **An `extconf.rb` that asks for CRuby** (`RUBY_ENGINE == "ruby"`, as those of stringio and strscan do) otherwise writes a Makefile that makes nothing, and nobody is told that the extension is missing.
  What it asks is whether there is CRuby's C API, so `mkmf.rb` sets `RUBY_ENGINE` to `"ruby"`, in the process of `extconf.rb` only. RubyGems and Bundler keep the real name in `Gem::ENGINE`
  for their directories. `host_cpu` in `RbConfig` is that of the C code, aarch64, on every machine, so gems do not choose files with instructions of x86.
- **When the C files do not compile**, the gem is installed without them. Nothing says beforehand which functions a gem needs, and many gems have Ruby code to use instead.
- **Installed extensions stay** when Boule changes. So a function of `Api` keeps its name and types (`InterfaceTests` compares them with `test/compat/extensions.txt`; `UPDATE_INTERFACE` adds new ones), and what `c/boule.c` exports and calls keeps its form. A new export is missing in the old ones.
  `test/capi/signatures.py` compares the types with CRuby's headers, since Rilica only looks at names.
- **Files.** `x.so.dll` stands for CRuby's `x.so`. `require` looks for it before `x.so`, and `Boule.CApi` is loaded with the first one. The two
  assemblies that it needs, `Rilica.Runtime.dll` and `Rilica.LinuxSyscalls.dll`, are next to Boule, once for all; what an extension uses of the C library, musl, is in the extension. C sees 64-bit Linux on every system.
  This C library has a current directory of its own, so `Dir.chdir` tells each extension (`RT.AfterChdir`).
- **Rilica's two assemblies** come out of the C compiler when Boule is built (`eng/bundled-extensions.rb`). A process has them only once, so extensions that an older Boule compiled run with those of this one.
  Rilica does not promise that this works, so `eng/rilica-interface.txt` lists all that extensions may use, with the values of constants, which are part of the compiled code. The build fails if a new Rilica lacks something of it,
  and also if it has something new, until `eng/rilica-interface.rb` has added that to the list. Before a change of `RILICA` in
  `eng/build-c-compiler.sh`, also run `test/capi/extension/run.py` with the old compiler and a Boule that has the new assemblies. If it cannot be compatible, extensions have to be compiled again.
  The other way round never works: a newer extension misses functions in older assemblies. Extensions of the first previews, and those of a Boule that was built without clang, have both at the end of
  their file, and `Extension` only uses these if Boule has none.
- **`Api`** has the functions, under their names in C. Rilica binds them by name, and their machine types have to fit: a `VALUE`, an `ID`, a size and any pointer is a `long`.
  Numbers have CRuby's `VALUE`s, because macros of `ruby.h` compute with them: Integers, most Floats (`Layout.TryFlonum`), `nil`, `true` and `false`. An `ID` is a
  number of Boule's own (`Id`), except for operators with one character.
- **`c/boule.c`** is compiled into every extension. It has what C# cannot offer: functions with a variable number of arguments, variables such as `rb_cObject`, and the calls of
  function pointers. Extensions number their functions separately, so C# calls them through `boule_call_method` and the like of the same extension.
  `c/methods.c` is part of it, with the functions that only call a method of Ruby, such as `rb_big_plus`. They stay out of `Api`, whose functions Boule has to keep for good.
- **`test/capi/specs.py`** runs ruby/spec's examples of the C API. `specs.txt` lists those that fail and why: mostly what C would have to know of the frame that calls it, flags of objects, and in IL, whose C library has
  an environment and file numbers of its own, `ENV` and `rb_io_wait_readable`. In machine code `ENV` and `getenv` agree (`NativeEnvironment`), and `rb_stdout` follows `$stdout`.
- **TracePoints of C** (`c/trace.c`) are those of Ruby with a block of C, and event hooks are TracePoints, too. `rb_tracearg_*` does not call Ruby methods, so no other thread can use C while a profiler handles an
  event: ruby-prof relies on that. Events of the garbage collector and of new objects (`RUBY_INTERNAL_EVENT_*`) never come, so gems that count allocations count 0. As in Ruby, there are no events for operators
  of Integer and the like that Boule computes itself. `rb_tracearg_self` and hooks get nil for `raise`, `rescue` and `fiber_switch` if a debugger does not run.
- **Profilers** (`c/profile.c`, `ApiProfiles.cs`) use a timer that sends a signal. Its handler can run between any two instructions, so nothing of .NET may be called there. What handlers call is plain C:
  `rb_postponed_job_trigger` writes to a pipe, a thread of C reads that and tells .NET, and the thread that got the signal runs the job when it looks for interrupts, as at each turn of a loop or call.
  `rb_during_gc` and `ruby_native_thread_p` read memory in which `SharedMemory` notes the numbers of the threads, also of those that run Fibers (`FiberStack`). Jobs do not run inside of each other (`ThreadObj.Job`). So a sample shows where the program is a moment later, and signals that come before the job runs count
  as one. `rb_profile_frames` cannot run in a handler, so `lib/boule/stackprof.rb` tells the gem stackprof to use jobs. `ProfiledCode` is what profilers count: a method with all its blocks. Functions of
  extensions are not in a stack, as in backtraces. No signals reach IL, so `link_extension.rb` refuses to link timers to it.
- **Fiber schedulers** (`c/scheduler.c`, `ApiFibers.cs`): `rb_fiber_scheduler_*` call the methods of the scheduler, as CRuby does. `rb_nogvl` with `RB_NOGVL_OFFLOAD_SAFE` gives its function to `blocking_operation_wait`, whose
  thread may be one that Ruby does not know; IL cannot run there, so an extension that is IL runs the function itself after the scheduler was asked. `rb_io_buffer_*` give C the memory of an `IO::Buffer`: a String or
  array of .NET stays pinned as long as the buffer has it.
- **Regular expressions** (`c/regexp.c`, `ApiRegexps.cs`): `onig_*` are the functions of Onigmo, but the pattern that C gets has no program in it, only its encoding, the numbers and names of its groups and
  the Regexp that Boule matches with. `RREGEXP_PTR` makes it when somebody asks. Text of C is copied for each match, unless it is a part of the String that `rb_reg_onig_match` or `rb_reg_prepare_re` was last
  called with. The String remembers what range it had when C got its address (`RangeForC`), as CRuby's strings do, so scanning a long one does not read all of it for each match,
  until C says that it changes the bytes (`rb_str_modify`, `ENC_CODERANGE_CLEAR`). That is not so for encodings such as EUC-JP, where each match compares or converts all of the text. Only Ruby's syntax is there, and
  options such as `ONIG_OPTION_NOTBOL` give `ONIG_NO_SUPPORT_CONFIG`.
- **Memory views** (`c/memory_view.c`) are only C. A class keeps the address of its functions as a variable that Ruby code does not see, so extensions of machine code can read each other's memory.
  An extension that is IL sees only its own, since no other can call its functions by address; for others `rb_memory_view_available_p` is false.
- **A Fiber from `rb_fiber_new`** begins in C, so it always runs on a stack of its own (`FiberStack`), and `rb_fiber_yield` can leave it from inside of C. A Fiber of Ruby code can do that only with a scheduler.
  Such a stack is a thread of the system. One that never ends keeps it, even if nobody has the Fiber any more, so a program can have as many as the system allows threads (often about 30,000). Then there is a FiberError.
- **`c/include`** comes before CRuby's headers and includes them. It replaces the macros that read `struct RString` and `struct RArray`. `RSTRING_PTR` is the place of
  the bytes in .NET, so C can write there. `RARRAY_CONST_PTR` is a copy that lives until the call returns, and is brought up to date each time that C asks for it in the
  same call: what C writes there is lost. In IL, an `rb_io_t` is the IO itself, only good for passing on: C code that reads its fields does not compile, instead of reading what is not there.
  Such a gem becomes machine code, where `boule_file` fills in a struct with CRuby's fields each time that C asks for it (`GetOpenFile`, `RFILE`). What C writes there does not change the IO.
  `rb_io_stdio_file` opens a `FILE` with a file number of its own, and the IO closes that with itself or before a reopen (`IoFile.OfC`). A `popen` for both directions is two IOs for C (`rb_io_get_write_io`).
- **A function that can run Ruby code** does so in an `Outside`, which releases the lock and tells `Handles`. It converts VALUEs before and after, not in there, since
  another thread can be in C meanwhile.
- **C without the lock** (`rb_nogvl`, `rb_thread_call_without_gvl`, `ApiThreads.cs`). The function runs in C between `boule_wait_begin` and `boule_wait_end`, so no frame of C# is around it. `Waiting` holds the
  function that ends it, and `ThreadObj.EndOfWait` calls that when another thread wants something from this one. This happens under a lock, since the data of C is gone when the wait has ended.
  `rb_thread_fd_select` and `rb_wait_for_single_fd` need none of this: they wait in C#, with the `Bell` of the thread among the files.
  `RUBY_UBF_IO` sends a signal every 10 ms until the call returns, as CRuby does. `rb_thread_check_ints` also lets others have the lock of the extensions: C code can loop with it for a long time.
- **Extensions that are machine code** (`NativeExtension`) are for gems that need libraries of the system or C++: Rilica can use neither.
  They are also for gems that ask for the number of a file (`rb_io_descriptor`, the fields of an `rb_io_t`) or give one to the API (`rb_wait_for_single_fd`, `rb_thread_fd_select`): the C library of IL counts its files
  itself, so `poll` there would watch another file or none.
  `link_extension.rb` refuses to link these to IL.
  And they are for gems that look for a library which the system has, even if they can do without: `mkmf.rb` stops then, or `puma` would be without SSL and nobody would notice.
  If machine code does not work for these, they become IL without the library. On macOS, the same goes for frameworks.
  .NET's OpenSSL is loaded before the first of them, because only one libssl of a name can be in a process, and .NET ends the process if it gets one that does not suit it.
  The file has the same name, `x.so.dll`, and `Extension.Load` looks at how it begins. It uses the same `Api` and the same `Handles`. Added to it are:
  - `c/native_api.c` and `NativeApi.g.cs`, made by `tools/generate-native-api.py`: for each function of `Api` one in C that calls one in C# through a pointer. `Open` fills in the pointers by name, so
    an extension stays usable as long as the functions that it knows are there. **Run the script after adding a function to `Api`, `boule.c`, `memory_view.c`, `methods.c`, `profile.c`, `regexp.c`, `scheduler.c`, `transcode.c` or `trace.c`.**
    It also makes `c/weak.h`: an extension may have functions with the names of the API itself, for versions of Ruby without them, and its own are used then. All these are hidden as well: macOS
    would otherwise take each weak function from the first extension that has it, for all extensions.
  - `c/native.c`: neither an exception of .NET nor `longjmp` may pass functions of the other side. So `NativeApi` catches the exception and says that it waits, the function in C jumps to where C was entered,
    and C# throws it again there. `rb_raise` skips the destructors of C++, as it does in CRuby. An exception of C++ that nobody catches ends the program, there as well.
  - `boule gem install` tries IL first. If a gem fails, `Ext::Builder` (`rubygems/defaults/boule.rb`) removes all files that this has made and starts again with `extconf.rb`, since what that finds out is different:
    now the libraries of the system count. Gems from one git repository share its directory, so they are compiled one after the other, and what was there before stays.
    `BOULE_C_EXTENSIONS` tells the programs that it starts which of the two it is, and `CCompiler.native_config` has the settings. mkmf puts options after CRuby's
    headers, and Boule's have to come first, so they are in `CC`. `mkmf.rb` compiles Boule's part (`boule_api.object`) once for each `extconf.rb`; it is linked into the extension and into what `have_func` tries.
  - **Functions that are not there** are no error when an extension is linked, as in CRuby. `c/missing.c` has those that CRuby's library exports and Boule lacks: each raises a NotImplementedError. They are
    an archive with an object file for each (`boule_missing.a`), last in `LINK_SO`, so a library that the gem brings along comes first. What `have_func` tries does not get it. `Ext::Builder` finds their messages
    in the extension, for its warning. After adding one of them to Boule, the script above takes it out.
  - **Functions of other extensions**, as `sequel_pg` calls those of `pg`. CRuby loads all extensions with `RTLD_GLOBAL`, so each sees the functions of all others, and those of their libraries. Boule loads each for itself, so that the
    zlib or OpenSSL in one gets in nobody's way. Only when one cannot be loaded because a function is missing, `LoadWithOthers` gives the others `RTLD_GLOBAL` afterwards, and does so with all that come later.
    An extension prefers its own functions (`-Bsymbolic`), as in CRuby on macOS; in CRuby on Linux, the first extension that was loaded wins.
    Each extension has its own copy of `c/native.c`, and C# has entered only the first. So then `Wait` tells all of them that an error waits, and where to jump to. Extensions of an older Boule cannot do that, and have to be compiled again.
  - Some gems, such as grpc, have a script for the linker that hides all but `Init_x`. `CCompiler.with_exports` adds what `NativeExtension` looks for, when mkmf writes the makefile.
  - `rake compile` in the repository of a gem: rake-compiler expects x.so or x.bundle. `RT.RequireFile` runs `boule/rake_compiler.rb` after the gem's `rake/baseextensiontask.rb`, so that it asks for x.so.dll.
  - Extensions in Rust: the gem `rb_sys` writes a makefile that starts `cargo`. `RT.RequireFile` runs `boule/rb_sys.rb` after the gem's `rb_sys/mkmf.rb`. It gives cargo a script as the linker, which
    adds `boule_api.object` and `boule_missing.a` to the extension and its functions to the list of those that `rustc` exports: that has only `Init_x`, and Boule would not find the rest.
    The crate `rb-sys` knows the structs of CRuby by heart. With `RB_SYS_STABLE_API_COMPILED_FORCE` it compiles a C file with the macros of the headers instead, and `bindgen` reads the
    functions and types from the headers as well, so both are Boule's.
  - `NativeEnvironment` passes changes of `ENV` on with `setenv`, since .NET keeps a copy of its own and libraries such as libpq read the environment. It starts with the first extension of this kind.
  - On Windows, `c/windows.c` has what differs there. `test/capi/extension/run.py` compares all of it with CRuby for Windows (`windows-spec` under Actions).
    - `long` has 32 bits, so `Api` says `c_long` where C has a `long`, and `long` for a `VALUE` or an address. IL is always Linux with 64 bits, so `c_long` is a `long` of C#.
    - The linker knows no weak functions. It takes the first of several (`--allow-multiple-definition`), so the extension's own files come before Boule's. A `.def` file hides all but `Init_x`, as in CRuby, and
      what `NativeExtension` looks for is exported by the files themselves.
    - `ruby/win32.h` turns `read`, `close`, `connect` and many more into functions of CRuby (`rb_w32_read`), which also exports them under their names of POSIX. A descriptor there may be a socket, so
      `boule_socket_of` asks C# for its handle. `rb_w32_*` and the names of POSIX are both in `windows.c`.
    - `longjmp` of Microsoft's C library ends a process with the checks that .NET turns on, so jumps are gcc's `__builtin_longjmp`.
    - `errno`, `environ` and descriptors belong to `ucrtbase`, which .NET, Boule and gcc of MSYS2 (ucrt64) share. Extensions for the older `msvcrt` are not possible, nor are they in CRuby 4.0.
    - `mkmf` compiles with gcc of MSYS2 (ucrt64). `c/windows/ruby/config.h` is that of RubyInstaller: the archive has only those of the other systems. As RubyInstaller does, `NativeExtension` adds the directory of MSYS2 to
      those where the system looks for DLLs. `RubyInstaller::Runtime` (`lib/ruby_installer/runtime.rb`) has the few methods that gems call. mysql2 looks whether there is a `RubyInstaller` to find out where its library is.

  Each call of the API takes about 20 ns more than in IL, where the JIT can often inline it.
- **Flags and class in a slot** are what macros such as `RB_BUILTIN_TYPE`, `ENCODING_GET` and `CLASS_OF` read. They are right when C gets the object, and written again for the receiver
  and the arguments of a method or block that C calls, and for the receiver of the method in C itself. If Ruby code freezes or changes *another* object that C holds in the same call, these macros give the old answer;
  the functions, such as `rb_str_cat`, ask the object itself, and so does `OBJ_FROZEN`. The flags of the user (`FL_USER0` and so on) of a `T_DATA` belong to C and stay as they are.
- **`$~` and `$_`** belong to the Ruby method that calls C, as they do in CRuby (`CallFrame.Cell`). Blocks that C makes share them.
- **A block of C** has the block of the method that it is written in (`CallFrame.Block`), and knows its own `rb_block_call`, which is what `rb_iter_break` ends.
- **`rb_rescue2`, `rb_ensure` and `rb_protect`** are try blocks in C#, so nothing jumps over C#'s frames. `rb_protect` returns a number and keeps the exception for `rb_jump_tag`, also that of a
  `break` or `throw`. `rb_errinfo` is `nil` when C is called in a `rescue` of Ruby, as in CRuby (`CallFrame.ErrorBefore`): extensions look there whether their own call failed.
- **A Symbol** has a VALUE made of its `Id`, as CRuby's static symbols, so C can compare it with `ID2SYM(rb_intern("x"))`. Symbols have no encoding of their own in Boule.
- **A file that cannot be loaded**, or needs a function that this Boule does not have, is a LoadError, because gems then use their Ruby code.
- **`T_DATA`** is a `DataObject`. Its class creates it through `RClass.Allocator`, as `dup` and `allocate` do as well. Other objects with a class of C#, such as a Proc, are
  also `T_DATA` for C, but have no struct.
  One without a type (`Data_Wrap_Struct`) has `dmark` and `dfree` only in its slot, so C can read and change them as in CRuby.
- **Ractors.** Whether they can share a `T_DATA` is up to its type. With `RUBY_TYPED_FROZEN_SHAREABLE`, `Ractor.make_shareable` freezes it and what its mark function mentions, which is asked at that moment
  (`Handles.ReferencesOf`). With `RUBY_TYPED_FROZEN_SHAREABLE_NO_REC`, which CRuby has only for itself, all of that must be shareable already. Copies come from the extension's `initialize_copy`, so one is allowed only if all that the copy mentions can be shared and it has no instance variables,
  as in CRuby. An extension without `initialize_copy` makes copies with an empty struct, and an error is better than those.
  `rb_ext_ractor_safe` does nothing: only one thread at a time runs code of extensions, so methods of all extensions can be called in all Ractors. CRuby raises a `Ractor::UnsafeError` for those that did not say that they are safe.
- **C in a Fiber.** C has no async variant, so what it calls cannot leave its stack to let other Fibers run. If the thread has a Fiber scheduler, a Fiber that is not a blocking one therefore
  goes to the stack of another .NET thread before it calls C (`FiberStack` in `Core/FiberStacks.cs`), and the thread that runs the Fibers waits meanwhile. So only one of the two ever runs, and for Ruby they are the same
  Thread. What Ruby code below C does with `Fiber.yield`, `sleep` or a pipe then works as elsewhere: the function of C waits on that stack, and the others go on.
  - The Fiber stays there until it next lets another one run, so many short calls in a row change the thread once, for about 2 µs, and 20 µs if all processors are busy. A stack goes back to a pool when nothing of C is
    on it any more, preferably to the same Fiber later, since C libraries keep some things for each thread. After 5 seconds without work its .NET thread ends.
  - `RT.OfThread` carries over what is `[ThreadStatic]` and belongs to the Ruby Thread. **A new field of that kind has to be added there**, unless it belongs to a method that runs.
    What asks who owns something compares `ThreadObj.Current`, and maybe the Fiber, never `Thread.CurrentThread`.
  - `CMethod.ACallN` and `CBlock.ACallN` are where a Fiber changes over, and `Api.RunHere` is where C calls Ruby.
  - .NET cannot throw a stack away. At the end of a Ruby Thread, Fibers that still wait in C therefore end as with `Fiber#kill`, and their `ensure` blocks run, other than in CRuby. Before that, a Fiber that waits in C is
    never collected, even if the program has lost it, and keeps its .NET thread.
  - Without a scheduler all this is off, and costs a look at `FiberStack.Wanted`. `Fiber.yield` across a function of C is a FiberError then.
- **Missing:** C that itself waits, such as in `read`, stops all Fibers of its thread, as in CRuby. Methods in C do not show in backtraces.
  `GC.start` does not call free functions; the next calls of C do.

## Files and system errors

- `Errno.cs` has the error numbers of Linux, macOS and Windows, and `SystemCalls.cs` what else differs between their C libraries. .NET reports a failed file operation as an exception, and `RT.Files` turns it into the
  Errno exception that CRuby raises, with the same message. Use it around every call that touches a file.
- `FileStatus` is what the system knows about a file. On Linux it comes from `statx`, because .NET cannot tell a device from a file, nor say
  why there is nothing, and has no inode numbers or owners, on macOS from `stat`. On Windows it is filled from .NET and the handle of the file. `File::Stat`, `File.file?`
  and the rest share one table of questions in `StatMethods.cs`; `File.readable?` and the like ask the system instead, which knows more than the mode.
- Names of files are bytes on Unix, and .NET replaces what is not UTF-8, so that it would use another file. `RawText` keeps such bytes in a C# string, as characters from U+DC80 to
  U+DCFF. Get a path with `ToPath`, give it to C functions with `[MarshalUsing(typeof(RawText))]`, and show it to the program with `new RString(path)` or `RawText.ToRuby`, which make the bytes again.
  A method of .NET that takes a path is right only for names that Boule chose itself. `UnixFiles` has those that Boule needs instead, such as for the entries of a directory.
- `EnvironmentVariables` is `ENV`. .NET keeps the variables, so that C# code sees them, and this class what .NET loses: their order, and names and values that are not UTF-8.
- `RealPath` works on names that may not exist and is for Boule's own use. `FollowLinks` is `File.realpath`: it goes step by step and reports errors.
- `Glob.cs` is a port of what CRuby's `dir.c` does, including the order of the results, because .NET's own search has other rules.
- `Dir.mkdir` calls the C library: .NET's version does not fail if the directory exists, and programs use that as a lock.

`IoFile` is an open file, and standard input. `IoObj.Stream` holds one, or a `StandardStream` for `$stdout` and `$stderr`.

- It does the buffering and the encodings, and puts them on a .NET Stream without a buffer. That is `UnixStream`, which calls `read`
  and `write` itself: a FileStream keeps a position of its own, does not append safely when several processes write, and hides the error number.
- An `IoFile` has a lock for reading and one for writing. An operation on a file takes both, because they share the position; one on a pipe or
  terminal takes only the one it needs, so that a thread can write while another waits for input. No Ruby code may run under them, so
  convert arguments (`to_s`, `to_str`, `to_int`) before. Methods that take a block are in `prelude.rb` and call one that reads a single line,
  so a Fiber can wait in the block and other threads can read.
- `close` wakes the threads that wait in a pipe or terminal: `UnixStream` waits with `poll` for the descriptor and for a pipe of its own, which
  `Wake` closes. Such a stream writes 4096 bytes at a time, because more could wait in `write`, where nothing can wake it.
- A thread that waits for something outside the program calls `ThreadObj.Block` before and `Unblock` after. `poll` also waits for a pipe of
  the thread, its `Bell`, which `Thread#raise` and `kill` ring; `Block` then throws. Calls that `poll` does not know, `flock` and opening a
  named pipe, run in a thread of their own (`SlowCall`), and a signal ends them. Trying `flock` again and again instead would never get
  a lock that others release only for a moment. For the locks of an `IoFile`, whose holder may wait for input, there is `ThreadObj.WaitUntil`.
  `Block` may call an `exception` method that the program wrote, under the locks of an `IoFile`: the only Ruby code there.
- `IoWait` is behind `IO.select` and `IO#wait`: one `poll` for all descriptors and the `Bell`. `IoFile.Close` tells it, because it holds the
  descriptors, which would stay open. All waiting goes through `UnixStream.Await`, so there is one place that knows about interrupts and time limits.
- An `IoFile` can have a second stream to write to, for the two pipes of a child process. Each lock belongs to one of them.
- `reopen` makes the descriptor stand for another open file (`dup3`) and keeps its number, so C libraries and child processes see the change
  too. The `IoFile` stays and changes under its locks (`Become`), so threads that write meanwhile, as in log rotation, notice nothing. For `$stdout`
  and `$stderr` the `StandardStream` stays, because the runtime writes to it as well, and only what the program may do with it changes (`Allow`). It has a buffer
  of its own, which it empties before it reads or moves the position.
- On Unix, `$stdout` and `$stderr` write to descriptors 1 and 2 themselves. .NET's console streams use a copy of the descriptor and ignore a closed
  pipe. What .NET code prints with `Console` therefore still goes to the old place after a `reopen`.
- When the encoding of the file differs from the one the program wants, the buffer holds converted text. CRuby then refuses to read bytes. Here
  `Unconvert` finds the bytes that belong to the text not read yet, so that `pos`, `seek` and `read(n)` are right.
- What `puts` writes, line end included, is one call of `write` if the file has `sync` or is full, so that lines of several writers stay whole.
- If there are no descriptors left, `FreeDescriptors` runs the garbage collector, which closes files that nobody uses any more, as in CRuby.
- Nothing closes a file that the program forgets. Its unwritten data is written by a finalizer or, at exit, by `IoFile.FlushAll`.

`Launch` (`Spawning.cs`) starts programs for `spawn`, `system`, `exec`, `IO.popen` and backticks; `Commands.cs` has the methods, `$?` and waiting.

- It uses `posix_spawn`, not `fork`: a forked .NET process has only the thread that called `fork`, without the ones of the garbage collector and
  the JIT, so nothing can run in it but C code. .NET's own `Process` cannot redirect other descriptors than the standard ones, and copies
  their contents through threads.
- Everything that Ruby code can fail in (`to_str`, `to_path`) and the files of redirections come before, in this process. Descriptors are copied out of
  the way first where one redirection would overwrite the source of another.
- The child gets SIGPIPE back, which .NET ignores, and descriptors 0 to 2 without `O_NONBLOCK`. What Ruby opens is not inherited (`O_CLOEXEC`).
- `PTY.spawn` (`lib/pty.rb`, `Pty.cs`) sets `Launch.Terminal`. `posix_spawn` then begins a new session and opens the terminal in it, which makes it the one that controls the program.
  Only then come the redirections that the caller asked for, as in CRuby. On macOS it does not control the program when `posix_spawn` opens it, so a shell opens it again and becomes the program.
  `PTY.spawn` returns only after that, when a pipe that the shell closes is at its end: a Ctrl+C before that would be lost.
- `posix_spawn` cannot set `umask` and limits. For those options a shell comes first: it waits for a line in a pipe while this process sets its
  limits with `prlimit`, sets the mask, and becomes the program. A limit for descriptors that is too small for the shell itself is set last, by the shell. A shell loses environment variables whose names are no identifiers, such as `a.b`.
- `exec` makes the changes in this process, with a list of how to undo them, and calls `execve`.
- `WaitFor` waits with `waitid` and `WNOWAIT` in a `SlowCall`, and takes the status afterwards with `waitpid`, which does not wait. So `Thread#raise` can
  interrupt it without losing a status. All children are reaped there. Between the two, the main thread waits for the signals that .NET has not reported yet
  (`Signals.Settle`): Ctrl-C ends the other program at the same moment, and without this the code after `system` would run before the Interrupt.
- A popen `IoFile` knows its process (`Child`), and closing it waits. `popened` remembers the processes of IOs that nobody closes, and the
  next popen reaps them. Closing keeps the `IoFile` alive until it has
  the status, or a popen in another thread would take that. After `IO#pid` the program can wait itself, so the process is not remembered any more.
- What the program writes to a terminal goes there at once, also without a line end (`IoFile.IsScreen`, `StandardStream.Terminal`).
- A terminal can be set up so that `read` returns without input, after some time or at once (`VMIN` 0, as in `getch(min: 0)`). `poll` does not know that and
  would wait on. So `UnixStream` asks `Terminal.Patience` before it waits. If the IO has a `timeout`, too, the shorter one ends the wait. CRuby only
  looks at `timeout` then.
- `Terminal.cs` has the numbers and structs of terminals, `Console.cs` and `lib/io/console.so.rb` of the standard library have `io/console`. `test/console` runs it in a
  pseudoterminal and compares with CRuby what the terminal shows and the modes in which it is left.
- Methods that only raise NotImplementedError are marked `Code.Unimplemented`, and `respond_to?` does not see them.

Sockets are in `Sockets.cs`, `SocketNames.cs` (names and addresses) and `socket.so.rb` of the standard library. CRuby's own `socket.rb` is on top.

- The C# part, `Boule::Sock`, has only the calls for sockets and gives errors as negative numbers. Classes, conversions and error messages are in Ruby.
- A socket is an `IoFile` with two streams for one descriptor, so a thread can read while another writes. Descriptors are always non-blocking, and what waits
  goes through `WaitForIo`, so `Thread#raise`, `Timeout` and `close` end it.
- `getaddrinfo` cannot be interrupted. It has a thread of its own, and whoever waits for it can leave.
- What .NET can do is done by its `Socket`: making sockets, `bind`, `listen`, `accept`, the connection of `TCPSocket.new`, options, reading and writing
  (`NetStream`). The C library gets the same descriptor for the rest: `poll`; messages with descriptors; `socketpair`; UDP, for which .NET needs two calls
  instead of one; `Socket#connect`, which .NET does not allow twice; `getsockname` and `shutdown`, for which .NET hides errors; names, and new IPv6 sockets.
  .NET has one error for several of the system. So where it can, a call that fails goes to the C library as well, for the right `Errno`.
- .NET shuts a connection down if a socket is closed while a call is running, and its finalizer cuts it off. `NetStream` closes the socket only when no thread
  uses its `Handle`, and has a finalizer that runs after the one of `IoFile`, which writes what is left.
- The numbers and structs of the systems differ. Those that programs see are in `socket_linux.rb`, `socket_macos.rb` and `socket_windows.rb`, the others where they are used.
- `poll` never says that a listening socket can be read or written, but `read` and `write` are errors at once. `IoFile.Listens` is for that.

On Windows the same code runs, and `SystemCalls` sends its calls to `WindowsCalls`.

- A descriptor there is one of Microsoft's C library (`ucrtbase`), as in CRuby, so that numbers mean the same to Fiddle and to programs that ask for one.
  `Descriptor` holds it. .NET's `SafeFileHandle` cannot, because there it stands for a handle of the system.
- A socket is no file for that library. `WindowsCalls` opens `NUL` to get a number for it, and has the .NET `Socket` in a table. `Socket#dup` and `reopen` copy
  the socket itself.
- There is no `poll` for all kinds. `WindowsCalls.Poll` asks sockets with `WSAPoll` (and `select` about urgent data), pipes with `PeekNamedPipe`, and takes files as ready, again and again with
  pauses that get longer.
- Errors of the system become numbers of the C library as in CRuby (`FromWindows` in `Errno.cs`), and those of sockets, too (`FromSocketError`): 107, not 10061, is `Errno::ECONNREFUSED`.
- `WindowsLaunch.cs` starts programs with .NET's `Process`, which takes handles for the three standard streams. As in CRuby, `cmd` gets a line with one of its own
  commands or characters in it, and other lines are run directly.
- Line ends: `IoFile.Ends` says what happens to them, from the mode and the options of the file (`OpenMode.Ends`). CRuby leaves some of it to the C library and does the rest
  as an encoding conversion, with different results: only the former ends at Ctrl+Z and leaves a single `\r` alone (`Returns`), and only the latter takes any `\r` as a line end
  (`Universal`). `Descriptor` never translates. `IoFile` does both, and knows from `HasBinaryDescriptor` where the C library would not, as for pipes and sockets.
- Paths: `\` separates names as well as `/`, and what Ruby gives out has `/`. `Expand` does not use .NET's `GetFullPath`, which renames devices and takes away dots.
- The number that ends a killed program is all that is left, so `Process::Status#signaled?` is false.

Boule's own `openssl` is CRuby's own Ruby files on `openssl.so.rb`, the files in `lib/boule/openssl`, `OpenSsl.cs` (certificates), `Keys.cs`, `Ciphers.cs` and `Tls.cs`.

- Certificates and keys are DER in Ruby, read with the ASN.1 of `asn1.rb`. .NET gets the DER for each operation, so there is nothing to close.
- A certificate, request or CRL keeps the DER it was read from until a field changes. Then `certificates.rb` puts it together from its fields again, in the same
  bytes as OpenSSL. The snippets `openssl_making_certificates` and `openssl_extensions` compare them.
- .NET encrypts a whole message at a time, while `Cipher#update` gives out what it can. So `CipherState` has the modes itself, on single blocks of .NET's AES and
  triple DES, except CBC and ECB. GHASH takes the same time for all data, and tags are compared with `FixedTimeEquals`. ChaCha20-Poly1305 gives out text
  before the tag is checked, too, so that `update` and `final` behave as in OpenSSL.
- RSA with paddings that .NET does not have (PSS with any length of salt, none) uses the numbers of the key, with blinding. So does decryption with PKCS #1 padding:
  a text whose padding is wrong gives other bytes instead of an error, the same as in OpenSSL from version 3.2 on (.NET raises an error). Otherwise a server that shows the
  difference would let others decrypt what was sent to it.
- `Tls` runs `SslStream` between two buffers in memory. An operation goes on until it needs bytes from the other end, and then says `:input`. `SSLSocket` in
  `ssl.rb` moves the encrypted bytes with `read_nonblock` and `write_nonblock` of the socket. So waiting, `Timeout`, `close` and the `_nonblock` methods work as
  for any IO. Reading or writing the socket and taking note of it must not be interrupted, or the stream is broken.
- `TrustStore` checks certificates, never the system's list on its own: only what the program put into the `Store`. Each problem that .NET finds becomes a number
  of OpenSSL, and one without a number of its own is still an error. With a `verify_callback` or `verify_hostname`, Ruby decides after the handshake and
  before any data of the program is sent or read.

`IO::Buffer` is in `BufferMemory.cs` and `BufferMethods.cs`.

- A program may free or resize a buffer while another thread uses it. In CRuby its lock prevents that. Here `BufferPart`, which says what bytes a buffer has, is
  immutable, and `BufferBytes`, through which everything goes, keeps the memory until it is disposed. So a thread gets an error, but never reads
  memory that belongs to somebody else. Take a buffer's `Part` once and use that one: the next look can give another size.
- Small buffers are arrays. From 1 MB on they are native memory, which `free` gives back at once. A mapped file is an `mmap` of its own.
- A slice knows its buffer and an offset, no address, and looks every time whether the buffer still has these bytes.
- While `IO::Buffer.for` lets a block change a String, the String has `Locked` and also `Frozen`, so that the check in every method that changes strings
  needs no second flag. `RT.IsFrozen` knows the difference: `frozen?`, instance variables and singleton methods ask it.
- `read` and `write` go past the buffers of the `IoFile`, but take its locks, wait like other reads, and give errors as negative numbers.

### Memory for C functions

A method has either `stackalloc` or `fixed`, never both. .NET 11.0.1 does not clear the place of a `fixed` variable on the stack before it clears the memory of the `stackalloc`. If a
garbage collection happens in between, it takes what was there before for an object, and the process crashes. This is rare, and it can hit any thread that calls such a method.

- Give a C function the address of a local variable (`&status`), or pin arrays for all that it needs (`fixed (byte* a = given, b = new byte[room])`).
- The code that .NET generates for `[LibraryImport]` has both if one parameter is a name of a file (`RawText` has a `stackalloc`) and another one is `ref`, `out` or an array. Make that one a pointer.
- If a method with `stackalloc` calls one with `fixed`, directly or through others, one on the way is `NoInlining`, or the JIT can make one method of them.
- `PinnedTests` in test/hosting looks for this in the IL of Boule's own assemblies.

## Time

`TimeObj` is a moment (`Instant`) and a way to show it: UTC, local, a fixed offset or a time zone object. .NET's own types were not enough:

- `DateTime` counts tenths of a microsecond, from year 1 to 9999. Ruby keeps any fraction. `Instant` is seconds and nanoseconds, plus an exact fraction
  below that, which is nearly always absent.
- `TimeZoneInfo` has no abbreviations, rounds old offsets to minutes and does not know rules such as `TZ=JST-9`. `TimeZones.cs` reads the
  system's zone files itself and uses `TimeZoneInfo` only where there are none.
- `ENV["TZ"]` may change at any time, so every local time looks at it. A time reads its zone when it is first asked for a part of it, as in CRuby.

## .NET interop

[interop.md](interop.md) describes what users see. The code is in `src/Boule.Runtime/Interop`.

- `HostCall.Run` is the only way in from .NET. It turns whatever comes out into `RubyException`, except an `Unwind` that a
  Ruby frame further up the same thread is waiting for, and exceptions of .NET code that Ruby called.
- `NetMethod.Guard` is the way out to .NET. It unpacks a `RubyException` again, so a Ruby error crosses .NET frames unchanged. Other
  exceptions are only registered in an exception filter and pass through the Ruby frames, which keeps their stack trace whole.
  `RT.ExcVal` finds their Ruby object when Ruby rescues them, `RT.ErrorOf` anywhere else.
- After 200 calls of a .NET method, `NetCall` compiles the next ones to direct calls, one for each kind of arguments that it gets. The kind is all that the choice of the overload can depend on: for an Integer the
  types that can hold it, for a .NET object its type. A new rule in `RT.TryToNet` or `NetMethod.Best` that depends on more has to be a kind, too, or `NetCall.Kind` gives 0. What `NetCall` does not know still goes
  through reflection: blocks, more than three arguments, `params`, arrays and hashes, extension methods. `NetCallTests` compares both ways.
- The runtime's own frames between Ruby methods are `[StackTraceHidden]`.
- `NetClass` is an `RClass` that is filled by reflection when a type is first needed and published complete, so it never
  resets call sites. `NetNamespace` finds its constants on demand.
- A `NetClass` for an interface is a module without the interface's own methods. Those of the classes are complete, and a method
  of an interface could hide a base class's overloads or, for a collection, Ruby's method of the same name.
- .NET lists and dictionaries have `Array` and `Hash` among their ancestors, like an included module, because their superclass is the
  .NET base class. They are still `NetObject`s, not `RArray` or `RHash`, so the fast paths for those are unchanged. `NetContainers.cs`
  has the common methods; the Array methods in `prelude.rb` work on a list through these. All others are a `Relay`: it runs the
  method on a Ruby copy (`Borrowed`), compares with the original .NET values, and changes only what differs in the .NET object. An iteration over a dictionary is a
  `Walk`, which reads one entry at a time and notes the remaining keys only when Ruby is about to change the dictionary. In the other direction
  `RubyList<T>` and `RubyDictionary<K, V>` are views without storage. Code that needs an `RArray` or `RHash` from any
  value uses `TryAry`, `ToHash` or `Plain`.
- Threads of the embedding program have an unknown stack size. `RT.EnterFromHost` makes the depth check ask .NET every 32 KB.
- Awaiting a `Task` from a Fiber is not there yet. Nothing in the public API waits for a Task, so it can be added in
  `NetMethod.ACallN`. It needs a `FiberObj` that can be suspended by something other than `Fiber.yield`, and somebody to resume it.

## Non-local exits

`break`, and `return` from a block, travel back as a sentinel return value (`UnwObj`) that `yield` sites check. They become
exceptions (`Unwind`) only when they have to cross C# code. C# code that calls a block must pass the result through `RT.Un`.
A call without a block does not check. So a method may return the jump of a block only if that is the block it was called with, or a `PackedBlock` that
stands for it, as in `Enumerable#first`. If it had the block from elsewhere, as in `each(&@block)`, `RT.JumpFrom` throws.
Only at run time is it known whether a block is a lambda, so `return` looks for the nearest call marked `Env.Lambda` around it.

A jump exists only while its target is running on the same stack: `RT.Break` and `RT.Return` raise `LocalJumpError` otherwise.
Each fiber and thread has a number for this, `RT.Context`.

`rescue` and `ensure` bodies are emitted outside the IL handler, because await is not allowed inside one. The emitter keeps one
invariant: `E(node)` starts with an empty evaluation stack, so a try block or an await is legal anywhere.

## Errors as results

A throw takes .NET about a microsecond, and more for each method that the exception leaves. So between Ruby methods an error is a result, like the one of `break`:
`Raw0` to `RawN`, the virtual methods of `Code` and `Proc`, may return a value for which `RT.Failed` is true, and `RT.failing` has the `RubyError`. All of this is in `ErrorResults.cs`.

- Compiled code calls `Raw*` and tests each result (`Fn.CheckFailed`). Little IL per call matters there: a method with hundreds of calls reaches limits of the JIT. An error goes to the nearest `ensure` or `rescue` in the method, or the method returns it, too.
- C# calls `Call0` to `CallN`, which are not virtual and throw the error. So C# never sees such a value, and `catch` and `finally` work as always. A C# method overrides `Raw*`. It may throw,
  or return `RT.Fail(error)` as its very last step, like `Kernel#raise` and `Integer("x")`. One that only hands on what a `Raw*` returned, such as `Method#call`, uses `RT.Through`.
- What C# throws comes to the handler in IL of the first `ensure` or `rescue`. If that does not end it, it goes on as a result.
- `Kernel#throw` travels like an error, as an `Unwind` for the `CatchFrame` of a running `Kernel#catch` (`Catching.cs`). A `rescue` lets it pass: `RT.IsThrow`.
- Nothing else travels like this. Any other `Unwind` and exceptions of .NET are thrown. The async bodies that Fibers run throw everything. So does code with probes for TracePoint, whose events are in a `finally`,
  and code compiled with `--debug`, since a debugger stops at the throw and has to find the method there.
- .NET does not see the methods that an error leaves as a result. So the `RubyError` notes them: `Leave` and `Arrive` get the body and the offset in its IL, which is what a stack frame would tell.
  `Caught` puts the trace that .NET has made so far between them, and a new throw begins a new one. `RubyError.Entries` joins it all when somebody asks.

- The main thread has a stack of 256 MB, since a long method needs up to 20 KB of it until .NET optimises it, and has to get as deep as in CRuby. Small methods could get a million deep. But the garbage collector looks
  at the whole stack each time it runs, so a recursion without end that makes objects would take many seconds. So more than 100,000 methods, those in C# included, are a SystemStackError, too. Nothing counts them in
  ordinary calls: `RT.StackIsFull` compares with the end of the part of the stack that may be used for now. Where that ends, `MainMayGoOn` counts them and allows more.
  It goes from frame to frame by the frame pointers (`CountFrames`), as .NET's `StackTrace` takes a microsecond for each. Only where that way ends, as on Windows, it asks .NET. The part gets small again at the next
  `rescue` or garbage collection (`NoteFreeStack`, `LowerMain`), so that small methods do not get a million deep where long ones were before.
  While a SystemStackError is `$!`, it does not count again until a good part of the stack has become free (`NoteFreeStack`).
  Other threads have 16 MB and need no such limit.
- A recursion without end has a hundred thousand methods on the stack. Two things would make its error take long: .NET needs 2 microseconds for
  each method that a thrown exception leaves, and the garbage collector looks at the whole stack each time it runs. So `RT.StackIsFull` begins the error as a result, and `RubyError.Leaves` keeps steps that
  repeat only once (`Repeat`), as an array of all of them would be large enough to start the collector. C# in between that uses `Call*` still makes it a throw, from there on, and so do Fibers.
  .NET also keeps the stack of all methods that an error has left until the `catch` that has it ends, so C# through which a recursion can go (`NetMethod`, `HostCall`, `rb_ensure`) throws again after its `catch`, not
  inside it. Otherwise the stack gets fuller on the way out, until the process ends.
  A method that is all in a `rescue` or `ensure` uses `RT.Chk`: its throw only gets to the next such method, and its frame stays smaller, so that the recursion can get deeper.

## The end of a program

`exit` and `abort` raise `SystemExit`, so `ensure` runs and everything unwinds first. Then `RT.End` runs the blocks of
`at_exit` and `END`, the newest first, prints the error that ended the program, and works out the exit status: that of the
last error or `exit`, also one inside a block. After a `SignalException` that nobody rescues, the process ends itself with that signal, so
that a shell sees it. In a `Thread`, an `exit` that nobody rescues does the same from that thread. `RubyEngine` hooks
`AppDomain.ProcessExit` instead and leaves the exit code alone.

After all that come the finalizers of the objects that are left (`Finalizers.RunAtEnd`), on the thread that ends the program. This is how the file of a `Tempfile`
goes away. `open` has their blocks, but not the objects, so it keeps none of them alive. While they run, Ctrl-C ends the process at once, as in CRuby. Before the end, the finalizers of dead objects run on a thread of their own.

`END { }` is compiled like a block, but has no variables of its own: `Scope.Shares` makes lookups by depth skip it.

### Process.daemon

A daemon is a process whose parent has ended. CRuby forks and ends the parent, but a fork of a .NET process has only one of the threads that .NET needs. So a program that may become a daemon has the parent
from the start: `OuterProcess.Start` runs the same program with the same arguments again and stays in C code (`eng/outer-process.c`, part of librbs) until the end. This comes before Boule starts, so it only costs
the start of .NET. The outer process is no program of its own because there is none to ship then: a single file, `dotnet x.dll` and all platforms work the same way.

- A pair of sockets connects the two, which the inner process finds by the environment variable `BOULE_OUTER_PROCESS` and removes from it. For `Process.daemon` it calls `setsid`, goes to `/`,
  opens `/dev/null` for the standard streams, and writes a byte. The outer process ends with 0, and the inner one waits for that. The connection also closes if the outer process is killed. Then the inner
  one kills itself, as if they were one.
- Both are in the same process group, because the terminal and shells know only that one. So `kill %1`, `timeout` and Ctrl-C reach both, but `kill` with one number only the outer process, which cannot tell the
  difference (on Linux `si_code` marks those of the terminal, on macOS nothing does). It passes on each signal at once, but first writes its number to the connection. So the inner process knows how many of those
  that came were passed on, and `OuterProcess.CameTwice` leaves out as many of the others, if they come within 300 ms. No signal waits for this. After `exec` nobody counts, and one for the group comes twice.
- Only SIGTSTP, SIGTTIN and SIGTTOU wait 100 ms in the outer process. If the inner one stops meanwhile, it got them itself, and must not stop again when it goes on.
- The outer process never stops by itself, but with the signal that the inner one was stopped by, and sends SIGCONT when it goes on. It ends with the same status or signal.
- The outer process closes all files that it was started with, so that whoever reads from a pipe does not wait for it. .NET also copies the standard streams when it starts. These copies are found before any Ruby code
  runs, by comparing inodes, and are replaced as well.
- A signal that the outer process had to ignore from the start, because of `nohup`, is ignored by the inner one: the handlers are only installed after that has started.

## Line numbers and backtraces

- Each emitted body keeps an IL offset to line table. A nop marks every line change, so that each line has an offset of its own.
  Nothing is maintained while the program runs. In-memory code registers its table with `Backtrace`, saved assemblies
  carry it in `RubyFrameAttribute`.
- The time for a `StackTrace` grows with the depth of the stack, and most who ask want the first few lines: `caller_locations(1, 1)`,
  `Thread.each_caller_location` with `break`, the place of a warning or of an `eval`. So `Backtrace.Current()` and `Here()` work out each line only when it is asked for.
  Of the addresses that `StackWalk` finds, .NET is asked for each only once. Such code is never freed, so the answer is kept, about 500 bytes for each place that was in a backtrace.
  So `caller_locations(1, 1)` takes 3.6 instead of 40 µs in a deep stack.
- A second table has the syntax node of each call, by the number that Prism gives every node when it parses a file. Parsing the same file again gives the same numbers, so
  that is all `error_highlight` needs to mark the call in the line. A line can have many calls, and an operator, an index or a constant is one, too. In the parts of
  `A::B::C` it is the whole path, as in CRuby. DLLs of older versions do not have this table, and nothing is marked in their code.
- When the JIT optimises, it notes the IL offset only where the stack is empty and after a call that returns nothing (nops do not
  count), and it moves a call into the next statement if only that one uses its value. `BodyWriter` therefore puts a call of
  `GC.KeepAlive(null)` before a call that has no place of its own. The result of one that returns a `Value` it stores in a local and loads again, always the same local
  in a method. `KeepAlive` after the call would do for the place, but then the JIT keeps each value that is on the stack in a local of its own, and a long method needs up to twice the stack.
  Async bodies do use `KeepAlive` there, so that no value stays in the `Task`. In optimised code either costs one instruction at most.
- Bodies are `NoInlining`: an inlined body has no stack frame, so hot code would report wrong lines. Devirtualisation is what
  matters for speed. Of ten benchmarks only a loop around a nearly empty block got slower (11.9 to 16.3 ms).
- The `Raw*` and `ACall*` methods of builtin methods are `NoInlining` too: if the JIT inlines one that raises or calls something else, the
  Ruby method that calls it loses its place. `test/hosting/InliningTests.cs` checks this.
- The lambda of a builtin method has a frame, whose C# method tells which Ruby method it is. `BuiltinFrames` looks that up when a program asks for a
  backtrace. .NET would inline a frequent lambda, or end it with a jump to the last method it calls, but does neither with `NoInlining`. So
  `eng/KeepFrames` sets that flag in the compiled assemblies, for all lambdas and local functions with the parameters of a Ruby method. If one lambda makes several methods, as in
  a loop with a variable for the name, the stack does not tell which, and there is no line for it.
- Where the source does not tell the class of a method, as with a `def` in a block or in code for `module_eval`, the `def` notes it when it runs
  (`MethodPlaces`). If it runs for several classes, the backtrace has only the name of the method.
- A block or a method that is part of another method (see "Loops" and "Small methods") has no frame of its own. The table also tells from which offset on the code belongs to which block, so
  Ruby backtraces show `block in foo` and `Array#each` all the same. .NET stack traces do not.
  The methods of the prelude have this table for their loops only, as in `Array#each` below `Enumerable#partition`. Hash and Array have some methods that
  CRuby has only in Enumerable. `Backtrace.InCRuby` gives them CRuby's names.
- `caller(2)` leaves out the same lines that `caller(0)` begins with. In CRuby the code of a `rescue`, or of an `ensure` after an error, still counts as a level of its own there,
  though it has had no line since Ruby 3.4. So a method called in a `rescue` gets the method with that `rescue` from both `caller(1)` and `caller(2)` in CRuby. This is not copied.
- Most errors are rescued without a look at their backtrace, also in programs that use `raise` to return from several methods at once. So `raise` notes only the addresses in
  the methods on the stack (`StackWalk`), which takes 1 µs instead of 20 to 40, and .NET is asked for the methods when somebody reads the backtrace. The addresses come from the
  frame pointers. On x64, .NET gives small optimised methods none; the first instructions of such a method tell how large its frame is. None of this is promised by .NET. So
  when an address is used for the first time, the whole stack is compared with a `StackTrace`, and where they differ, in code in C and in code that .NET can free, the
  `StackTrace` is taken, now and later. `BOULE_STACK=0` always takes it, and `check` compares each time and tells the differences.
  This is on only where it is tested: on Linux for x64 with glibc and .NET 11. `BOULE_STACK=1` turns it on elsewhere, but not on Windows.
- `raise` does not walk the stack unless some loaded source mentions `backtrace`, `backtrace_locations`, `full_message` or `$@`.
  Otherwise the exception's own .NET trace is used, which is complete for an error nobody rescues.
- A resumed Fiber's callers are not on the physical stack: .NET keeps them in a list and runs each when the one before has returned.
  For an exception that nobody rescues at once, it adds them to the trace as the exception passes. `caller` and `backtrace` take them from
  that list (`WaitingCallers`). It is internal to .NET, so they are missing if a later version changes it; the snippets
  `fiber_callers` notice that. Nothing is noted when a Fiber yields, so only who asks pays.
- A C# method that waits in a Fiber is called through a delegate, and .NET starts a task and a list of its own for each. So `WaitingCallers` goes on from a
  task to the one that awaits it. The snippets `fiber_backtrace_in_builtins` and `scheduler_backtraces` notice if that stops working.
- Many methods share the C# code that lets a scheduler wait (`RunScheduled`). The Fiber keeps a list of those it is in, and backtraces take the names from there.
  An error that nobody asks the backtrace of has only the .NET trace, so its report leaves out these methods.
- `Fiber#backtrace` finds the methods of a suspended Fiber in the same way, starting from what it waits for. Those of a Fiber that resumes another one are further down
  on the stack, below a frame of `Step` for each Fiber in between.
- Frames from `prelude.rb` take the position of the Ruby code that called them, like CRuby's C methods.
- `boule build` embeds a portable PDB. `boule run --debug` compiles the file to an unoptimised assembly with symbols, so .NET
  debuggers can bind to the Ruby source. `RubyEngine.LineNumbersInStackTraces` does the same, but optimised.
  Published builds leave out Boule's own symbols, which keeps stepping inside Ruby code.
- Emitted methods are named after the Ruby method (`Cart#add`) and override their `Raw*` slot explicitly.

## eval

A scope that contains `eval`, `binding` or `local_variables` puts all its locals in an `Env`; so does one that gives an argument to
`instance_eval`, `class_eval` or `module_eval`, which may be a string. `Compiler.Evaluates` and `EvaluatesString` tell which calls these are;
at run time `RT.EvalHere` and `EvalOn` check that the method is really Ruby's own. The evaluated code is compiled as
a block whose parent is that scope, and links straight to the live `Env`. So a `return` in it is one in a block: `EvalHere` gives the
sentinel to the calling method, which passes it on. With a binding made elsewhere it becomes an exception, because the callers in
between do not expect a sentinel.

A call such as `send(name, code)` may turn out to be one of these only when it runs, and most never do, so its locals stay where they are. If the
name is `eval` or the like (`RT.SentEval`, a look at a field of the Symbol), the code gets the place of the call without the variables (`RT.PlaceForEval`):
constants, `@@a`, `def`, `yield` and the label in backtraces work, and a `return` is a LocalJumpError. Calls of a name that the same file gives to `eval` with `alias` or `alias_method` count as calls of `eval`
(`Loader.NoteAliases`); from another file they know nothing of the place.

A DLL has the scopes of the compiler as text (`ScopeText`): the names of the variables, and what the compiler asks about the methods, classes and blocks around a string. `RT.MkBind` reads it when the
program first gets there. The classes of the `Env`s are not in the text, because the objects are there by then.

Many libraries give `class_eval` thousands of small strings with a `def`. The .NET classes for the code around the `def` cost ten times as long as reading it, so a string with nothing but `def`, `alias` and a
bare `private` or the like is not compiled: `Compiler.Define` does what it says, and the methods are compiled when they are called, as always. Such a string has no frame, so `RT.DefinesQuietly` looks first
whether anything would show it: a frozen class, a hook such as `method_added`, a warning, a TracePoint. Then it is compiled.

A Binding outlives the string: if that has variables of its own, its `Env` and scope become those of the Binding (`RT.Extend`), with the
old ones as parent. Compiling holds the lock of the Binding until then, so that threads can add variables to the same one; the code
itself runs without it. A main program that mentions `TOPLEVEL_BINDING` begins with a hidden call that gives its variables to it.
`Proc#binding` reads the classes of the block and of its `Env` when it is called (`RT.BindingOf`), so blocks carry nothing for it. The variables of code that
runs step by step are in a `StepEnv`, which knows their names, also for a block in it that goes on compiled. If such a block is asked, `StepPlan.Ask`
notes it, and the methods and blocks around it keep all variables when they are compiled later (`DefNode.IsAsked`); the scope goes with their `Env` classes
(`RT.Knows`), so that `return` in an `eval` works, too. The compile cache notes such a file, so that the next runs go step by step, too. Else only captured variables are there, and others raise a NameError. One that hides a
captured variable further out is always there (`Compiler.KeepHiding`), or the Binding would show the wrong one; in a file that calls `binding` on some receiver, the compiler puts all variables around blocks in an `Env`, and
the `MatchCell`, too (`Compiler.KeepsAll`), because the block may well be from the same file. Blocks that become loops do not count, because nobody can ask
them. In the other methods of such a file this costs speed: a `while` loop over two integers next to a block takes 8.9 ms instead of 0.9
for a million rounds.
Code that is only a literal, or an Array of them, is not compiled: `CompileEval` gives the value itself. Not while a TracePoint waits for lines. Data that was written as Ruby code has thousands of these.
`it` and `_1` are in the scope's names too, but `Scope.IsImplicit` keeps them apart from variables.

### Strings that come again

To compile a small string takes 2 ms, one with a template 20 ms, and .NET never frees machine code. Programs such as `ERB.new(text).result(binding)`, or Rails with its page for errors, compile the same string again and
again. So `EvalCache` keeps what was made from a string that comes for the second time, for the last 1,000 of these or 2 MB of source, and an `eval` that finds its string there takes about 1 µs. `BOULE_EVAL_CACHE=0` turns it off, to compare.

- The same string means the same bytes, encoding, file and line in the same `Scope` object, which each call of `eval` has of its own. `EvalCache.Key` has the rest, such as `$VERBOSE`, since compiling prints warnings.
- For compiled code a new object of its .NET class is made, with other variables, `self` and `Home`. The binding that gets the variables is no constant of the code: `RT.CompileEval` leaves it to the thread, which runs the code next.
  For a string that only defines methods the tree and the compiled methods are kept, and `Compiler.Define` adds them to the class again.
- One string can run for several classes, in which a constant means different things. `CodeUse` notices the first time that this happens, and from then on the `ConstSite`s ask for the `Cref`, as in `class << object`
  (3 ns instead of 0.5).
- Rails puts a number into the name of the method of each template. So the name of the `def` with which a string begins does not count, unless its code can tell it (`__method__`, `super`, `binding`...; text in a template with these words does not matter).
  A frame only knows its .NET class, so a backtrace shows the name that the code was given last (`MethodPlaces.Rename`). It is the wrong one if methods with the same source but different names are in use at the same time.
  Rails looks for this name to show the line of a template that failed.
- For classes with a name each has code of its own, because backtraces name it. Those without a name share it, and backtraces show just the method,
  also if one of them gets a name later.
- What is kept for a string can need far more memory than its source: 1,000 strings that define a method of 2 KB, about 100 MB.
- Not kept: what is evaluated once for its place (`/#{a}/o`, `END`, flip-flops), literals alone, as each `eval("4r")` is another object, code with refinements, types in comments, or that asks blocks for their binding, and anything
  while a TracePoint, a debugger or `coverage` is at work.

### Code that runs step by step

Most code runs once: the body of a file or class, the block of a `describe`, a string given to `eval` that differs each time. A method that it defines is often called once or never. To compile a small string takes 1 ms, half of it in the JIT.
So `Stepper` runs the syntax tree of such a string in 10 to 100 µs. The same goes for files, also the main program, and for classes in them; if the file is in the [compile cache](#compile-cache), the compiled methods come from there. A method runs that way for its first two calls
(`LazyUnit.MostSteps`), with the third `LazyCode` compiles it. A block runs that way 100 times (`StepPlan.MostCalls`).

- `StepCheck` says beforehand whether `Stepper` knows all in the code. If not, it is compiled: `while`, `for`, patterns, keyword parameters, refinements, types in comments.
  Each method and block is asked for itself, so a file with a `while` in a method still runs step by step. A node that `StepCheck` does not name is not known, so new syntax is compiled until somebody adds it to both.
- `Stepper` does what the code from `Fn` does, with the same methods of `RT`, in the same order. **Whoever changes what a kind of node does in `Fn` has to look there, too.** `test/differential/cases/eval_steps.txt` calls each method
  three times, so that it compares both. `BOULE_STEPS=0` compiles all, and the snippets have to pass with it, too. With `BOULE_STEPS=2` a block
  is compiled after two calls, so that most change while they are in use.
- A `StepPlan` has what is known about a body before it runs. The variables are in a `StepEnv`, with a field for each, and a `Scope` tells which, as for compiled code. So a block that has run often can be compiled alone (`Compiler.CompileBlock`)
  and goes on with the same variables, and a Binding needs nothing special. The `StepBlock` stays what others have of such a block, and passes each call on (`StepBlock.Ready`), which costs 5 to 7 ns.
- A call such as `100_000.times { ... }` is compiled at once, with its block (`StepPlan.LoopIn`): when it begins, the number of rounds is known, and then it becomes a loop as in a method that is compiled.
- What is the same object each time, such as a Regexp, is so for both kinds of code (`Compiler.Literal`).
- Blocks and errors leave it as they leave compiled code: a `break` comes back from a call as a value (`RT.IsUnw`), an error is an exception.
- In a Fiber, with a TracePoint or with a debugger, all is compiled (`RT.MayStep`): the first needs methods that can wait, the others the places that only compiled code has.
- For backtraces each `StepFrame` knows the number of the node at which it is. They are in a list for each thread, and `Backtrace` takes the next one for each `StepFrame.Run` that it finds on the stack of .NET. With an error that has left them,
  `StepFrame.LeftBy` keeps these places. In a `FrameInfo` for such code the offset is the number of the node, and `LineOf` finds its line.
- A string that comes for the second time is compiled and kept, see above.

An Array of 16 or more Integers of at most 32 bits is a string in the DLL, from which `IntArrLit` makes a new Array each time. As code, the tables of the parsers in the gem mail, 400,000 numbers, took the JIT
half of the time that Rails needs to start from a DLL. Arrays of other literals stay code: in the gems of Rails they have 9,000 elements in all.

## Coverage

`coverage` is in C# (`CoveredFile`), without a cost for programs that do not use it: a file that is loaded while `Coverage` is set up is compiled with calls that count, and not with
the cache of compiled code. `Counting.cs` emits these, `CoveragePlan` says where.

- The numbers for lines and branches depend on the instructions that CRuby compiles. A line counts if the first statement in it has an instruction of its own, a branch if CRuby
  does not know at compile time where it goes. So `CoveragePlan` walks through the tree in the order of CRuby's `prism_compile.c` and imitates the labels, jumps and optimizations that matter. To check it,
  compare many files with CRuby: for the 7,728 files of its sources, tests and libraries all branches and all but 2 of 483,621 lines were the same.
- The code of `ensure` is there twice in CRuby, for the way out with and without an exception. What only the copy for exceptions has is in the result, but nothing counts it (`Never`).
- The counters are arrays that the compiled code holds. After `Coverage.result` a file no longer counts, but its code stays.
- Methods count with the class that CRuby would name: that of an alias, but not that of a copy that `private` has made in a subclass. `RT.Def` notes the methods that are defined while it is set up.
- Blocks that count do not become loops, so that each round is seen.
- What the block of a TracePoint does is not counted, as in CRuby.
- Not measured: the Ruby files that come with Boule and code from DLLs, because they are compiled already.
- One thing is different on purpose: `when true` in a `case` without a value counts the first line of its statements once. CRuby counts it twice.

## Start-up

- `prelude.rb` is compiled to `boule.prelude.dll` during the build.
- The Ruby files of the standard library are compiled to `boule.rubylib.dll` right after it, all into one assembly, where the class of a file has
  the name of the file. `require` looks there first for a path in `rubylib`. Its code knows only paths inside the library; `RT.InLibrary` makes
  them complete. The source is still there: for `import_methods`, for `--debug`, and for a DLL with another stamp. The
  build lists files that cannot be saved, now none. Changing a file in `rubylib` has no effect
  otherwise, so change it in `src` and build.
- The files of `prism` are in a DLL of their own, `boule.syntax.dll`, and those of RubyGems and Bundler in `boule.rubygems.dll`. The gems that count as installed are in `boule.bundled.dll`.
  Native code for all of these three would be many times as large, so publishing makes none, except for what `irb` uses, see below.
- **Native code for irb.** Publishing starts the Boule that was just built with `irb` in a terminal, types a few lines and presses Tab (`eng/irb-profile.rb`). `StartupHook` in `eng/StartProfile` notes which methods
  .NET compiles meanwhile, and its program makes a profile of the list, with which crossgen2 compiles only these (`--partial --mibc`): 5,300 methods and 14 MB instead of 220. `irb` shows its prompt after 0.6 s instead of 1.6.
  The DLLs are IL, so the profile is right for every platform. What irb does beyond that is compiled when it runs, as before: add a line to the script if something common is slow the first time. If the terminal session fails, the
  build gives a warning and irb only starts slower.
- More than half of the time for `puts 1` is .NET loading types. Generic types over tuples are the worst, because .NET has no precompiled code for
  them, so code that runs at every start should avoid them.
- Precompiled code needs more calls than JIT-compiled code before it reaches its best tier.
- The class of a block that has become a loop is only compiled if the loop cannot be used (see "Loops").
- A `def` is only registered when executed. Its IL is generated (or its type loaded) when a call first resolves to it.
- Publishing compiles everything with crossgen2 in one version bubble that includes the framework. Without
  `--compilebubblegenerics`, framework generics over `Value` still have to be JIT-compiled. This relies on an option .NET calls
  unsupported and needs the exact framework version, so it is only done for self-contained publishes. `System.Runtime.Numerics.dll`
  is compiled again in that bubble, too: in Microsoft's own native code `BigInteger` cannot inline methods of the core library, and
  1000! took 2.4 times as long until .NET had compiled it again.
- crossgen2 runs on the machine that builds and makes code for the `RuntimeIdentifier`, Linux or macOS on x64 or arm64. The build also runs the
  new `boule.dll`, to compile the prelude, so that one stays AnyCPU, uses the C libraries of the building machine and starts with
  `prelude.deps.json`. The C libraries of the other platform are put in at the end of the publish.
- The prelude and the library carry a stamp made of the Verneuil, Runtime and Loupe module ids, and are not used if it does not match. In
  published builds the .NET runtime itself refuses a mismatched prelude. For all other saved code see the next section.

### Alpine Linux

Its C library is musl, for which NuGet and .NET have platforms of their own: `linux-musl-x64` and `linux-musl-arm64`. crossgen2 makes the same code as for `linux`.

- The names of libraries stay as they are: musl's loader takes `libc.so`, `libm.so.6` and the like for itself. The structs that Boule reads and writes are the same on 64-bit processors.
- `ThisSystem.Musl` is for the few places where CRuby behaves differently because of the C library: `crypt`, `BUFSIZ`, `NGROUPS_MAX`, `TZ` with a rule, constants of `Etc` and `Fcntl`. Messages of errors come from the C library anyway.
- The libstdc++ there has no versions of its functions, and musl looks at none. So the checks of `CCompiler` for old systems are for glibc only, and an extension for a newer OpenSSL than .NET's is loaded.
- The tests of Boule also run there, against `ruby:4.0.10-alpine`. The `ps` of BusyBox has no `-p`, so `pty_spawn` and `pty_without_shell` fail with it; `sort` in C orders equal elements differently.

### The launcher

On Linux and macOS with arm64 the command `boule` is a small C program, `eng/launcher.c`, and not the launcher that the .NET SDK makes. `eng/build-rbs.sh` builds it, and publishing puts it in.

- It starts .NET in the same way (`hostfxr_main_startupinfo`), in the same process, but first sets `DOTNET_GCgen0size` to 16 MB: how much a program allocates until the next collection of
  the youngest generation. While .NET collects the oldest generation in the background, which is the default, it takes 6 MB at most, or about half of the largest cache if the system tells
  that size. Apple's processors do not get more than the 6 MB, on macOS and in Linux containers. Programs with more objects than that in use then collect all the time.
- .NET reads this setting from the environment only, not from `runtimeconfig.json`, and only when it starts. `RT.RunProgram` removes the variable, so that neither `ENV` nor other programs have it.
  A value that the user has set stays. On Linux nothing is set if the largest cache has 32 MB or more, because .NET takes at least as much then.
- Measured on an M1 Max: trees of 131,071 Arrays take 0.64 times as long, objects with instance variables 0.9, a program that reads a log 1.03, with about the same memory. The cost is that
  single pauses are longer if many old objects are in use and change: 28 ms instead of 18 with 300,000 of them, 80 to 87 instead of 43 with 3 million.
- Not taken: 64 MB, which needs more memory and makes the log program 10% slower; and turning off the collection in the background (`System.GC.Concurrent`), after which .NET allows 128 MB, but
  pauses with 3 million old objects are 0.6 s and programs that copy large Arrays run at a third of the speed or less.
- On x64 .NET's launcher stays: .NET knows the size of the cache there, and `boule.runtimeconfig.json` has a limit for very large ones, see the next section.
- `boule build` makes the launchers of its programs from this one, so it has the same place for the path of the DLL as .NET's. Programs that the .NET SDK makes have .NET's own launcher.

### The size of the youngest generation

How much a program allocates until .NET collects the youngest generation depends on the largest cache of the processor. A server can have a cache of 504 MB; .NET then takes 252 MB, and any program that allocates much needs
more than 300 MB of memory, even if it keeps nothing. `boule.runtimeconfig.json` therefore sets `System.GC.Gen0MaxBudget` to 16 MB, which is what .NET takes with a cache of 32 MB, and what the launcher above sets. Programs of
`boule build` and Boule.Sdk get it in the same way as the setting of the next section.

- It is more than a limit: .NET starts with its own size, or 16 MB if that is less, and if many objects stay in use, it may go up to this value, also where it would have stayed below. So a larger value costs memory on computers
  with small caches. With 64 MB and a cache of 32 MB, programs needed up to 43% more and most were not faster. On arm64, 64 MB took the place of the launcher's 16 MB as soon as objects stayed in use.
- Measured on x64 with the cache of 504 MB, together with the setting for large objects below: ten larger programs need 0.45 times as much memory in about the same time on average. Rails needs 690 to 740 MB instead of 845, and the
  slowest of 100 requests 68 ms instead of 110. The cost: 15 to 20% fewer requests in a second, and the median is 23 ms instead of 11.
- Programs with many objects that live for a while are slower there, because .NET copies them more often: splay takes 1.8 times as long, and one that replaces 400,000 small Arrays at random 3 times.
- With a cache of 32 MB or less nearly nothing changes (measured on x64, with .NET told of a smaller cache).
- `DOTNET_GCGen0MaxBudget` (in hexadecimal, with a capital G) goes before it, and `0` gives .NET's own choice back. It also holds for `DOTNET_GCgen0size`: to have more than 16 MB, set both.

### Large objects

For .NET an object of more than 85,000 bytes is large: it belongs to the oldest generation at once, and after some megabytes of such objects .NET collects that generation, which means all of them. In Ruby a page of HTML or
an Array of 11,000 elements is that large, so some programs had a full collection for nearly each one of the youngest generation. `boule.runtimeconfig.json` therefore sets `System.GC.LOHThreshold` to 4 MB, the most that .NET
accepts. `boule build` takes that file for its programs, and Boule.Sdk sets the same for a program that `dotnet build` makes, unless the project has a value of its own.

- Measured on x64 with ruby-bench: templates (etanni, erubi) take 0.65 times as long, chunky-png and hexapdf 0.7. A program that made strings of 200 KB to 3 MB used half of the memory.
- The cost: objects of this size that stay in use are copied once or twice before they are old. A program that does little but make them and keep the last 60 to 1,000 took 1.2 to 1.4 times as long on x64. On arm64, where the
  youngest generation is small, it was 1.2 to 2.5 times: 2.5 with 400 Strings of 1 to 2 MB, 1.8 with 200 of 0.2 to 1 MB, 1.4 with 1,000 of 100 to 200 KB.
- A smaller value was tried on x64: with 1 MB, objects from 1 MB on cost no more than before and templates gain the same, but those of 200 KB to 1 MB still took twice as long with a small youngest generation, and hexapdf gained nothing.
- When the objects in use fill more than about 85% of the memory that .NET may take, the program fails earlier: with a limit of 700 MB and 600 MB of Strings that were replaced at random, it ended with an OutOfMemoryException,
  and with .NET's own value it took 11 s. From 800 MB on both worked. `DOTNET_GCLOHThreshold=14C08` goes back to .NET's value.
- `DOTNET_GCLOHThreshold` (in hexadecimal) goes before the setting. It does not apply in a .NET program that uses Boule as a library, which has settings of its own.

### Compile cache

`CompileCache` keeps each file as a DLL. Its name covers the path, the source, the options and the build of Boule, and next to it is the source, which `CachedFile.Read` compares. A file that cannot be saved has an
empty DLL.

To load a DLL and make machine code for what a program uses of it once takes longer than to run the file [step by step](#code-that-runs-step-by-step): 170 ms instead of 97 for a script with 40 small classes. So a file from the cache
runs that way, too, and a method that is called for the third time comes from the DLL (`CachedFile.Find`). After the source, the second file has a byte and a list for this.

- The byte says whether a program was busy in the file, which means that a block or a loop of it ran often enough to be compiled. Then all of it comes from the DLL at once in the next run, because blocks that are compiled alone cannot come from there. The first run that is busy sets
  it, also in a file that is there already (`CachedFile.IsBusy`). So it does for code that cannot run step by step. A file whose blocks were asked for a `Binding` always runs step by step (`CachedFile.IsAsked`).
- The list has the class of each method, by Prism's number of the `def`, the class with its literals and the fields with its Regexps. A literal stays the same object when a method goes on with the DLL (`CachedFile.Share`); methods with a large Integer, a Rational or a Complex are compiled again for that, and so are those with a `def` in them that has literals.
  A sum at its start shows if it is damaged.
- The literals of a DLL are there once, also if the program loads the file again. So once it has the DLL, all of the file comes from there the next time, and no method changes from literals of its own to those while it is used: methods
  from before that still run step by step are compiled (`owners`). Only a file with a Regexp that has the option `o` runs step by step
  or is compiled, as the DLL has its old value.
- Programs with a list of what they need at the start (below) load all from the DLLs, and from the 50th file on, others do, too.

- Making a DLL takes longer than compiling the file for one run: for all of Rails 15 s. So a thread of its own does it while the program goes on, and stops when the program ends; the next run does the rest. It begins after
  half a second and takes small files first, but a file in which the program is busy has its turn at once, so a short program that only has one hot loop is saved, too: it takes up to 90 ms longer once, and then a half or a quarter of the time. It parses each again, because the program changes the tree that it has. `Compiler` therefore has no static state that a DLL needs without a lock. With one CPU the thread
  rests four times as long as it works. `rails runner` took 17.8 s the first time instead of 16.4, and about 9 from the second on.
- Each build has a directory of its own. The first save of a run removes those that have not changed for 30 days, and any with more than 500 MB, instead of keeping track of what is used. It also removes temporary files older than an hour, which `exec` and SIGKILL can leave behind.
- The directory has to belong to the user and must not be writable by others, because what is in it is executed. A run that finds none at its start loads nothing from one that comes later. The home directory has to belong to the user, too: `sudo` can leave that of somebody else.
- Every write goes to a file of its own that is then renamed, so processes do not disturb each other. Whatever goes wrong, the program runs without the cache, and saves nothing more after a write has failed.
- `gem install` and `bundle install` save the files of a gem right after it is installed (`Gem.post_install` in `rubygems/defaults/boule.rb`, `CompileCache.Ahead`), on a thread for each processor. That is all in its
  `require_paths`, and in `app`, where Rails looks. C extensions usually take longer; if not, the command waits at its end, unless it failed or was interrupted, and Ctrl-C leaves the rest to the programs. Gems with `path:` are left out, since they change. What would be printed or fail is left out silently, for the program that needs the
  file. No more is added when the directory has 250 MB, as half of what it may have is for programs. Rails with the gems of a new app are 3,569 files and 190 MB. Gems that are there already, as after an update of Boule, are only
  compiled by programs, or by `gem pristine`.
- `-e` and standard input are not saved, but what they require is. A .NET program that uses `Boule.Hosting` has no cache.

The DLLs are IL, and .NET makes machine code of each method when it runs for the first time. For Rails that took more than half of the start, 5.5 s for 24,000 methods, while the program waited. So `StartCode` does
it ahead of the program on other threads:

- `UsedCode` notes which files, bodies of classes and methods a program needs in its first minute. After that minute, or at the end if that comes first, also by a signal, if at least 50 files came from the cache, the list goes into the cache, with the names of the DLLs and the
  numbers of the classes in them. Of files that ran step by step it has only the names, so it is complete after one more run. The next run prepares everything in it with `RuntimeHelpers.PrepareMethod`, which compiles a method without running anything.
- The list is for the program and its first argument, if that is a word: `rails server` uses other code than `rails routes`. Each run whose list is different writes it again, but not if it is less
  than half as long, as after an error or `--help`, unless the old one is a week old. A cache keeps the 30 lists that were used last, each of them about 120 KB for Rails.
- Nothing depends on the list. No machine code is saved, so it needs no check against the processor or the version of .NET.
- Two threads: a third one made it slower, because they wait for each other inside .NET. One with two or three CPUs, none with one.
- `rails runner` takes 5.5 s with it and 9.5 without, `rails server` 8.4 and 13.8 until the first page (x64, 4 CPUs). The first run compiles, the second writes the list, the third is the first that is this fast. Blocks are not in the list; they would save another 0.3 s at most.

## RBS types

The Loader reads the RBS comments of a file, if it can have any, and gives each `DefNode` its `MethodTypes`; see [rbs.md](rbs.md) for the rules.

- `Fn.Check` emits a call of `RT.CheckType` where a parameter gets its argument, and at the end of the body for the result, behind the place where all
  `return`s meet. Code that puts the body of a method elsewhere has to do the same. For `Integer` and `Float` the IL looks at the value itself first.
- A `TypeSite` holds the type as text, which a DLL can store. The classes in it are looked up from the method's `Cref` when a value of a
  class comes that the site does not know yet. It remembers classes that fit; for the first two the check is a comparison.
- `Compiler.ChecksTypes` decides by file. A library DLL notes the choice for files that have to be compiled from source.
  For gems that are not to be checked, `GemDirectories` finds the gem of a file: `Gem` and `Bundler` tell it the directory of each gem in use.
- A type in an installed gem that names no class is only found when a value does not fit. The site keeps nothing about it, as the class may come later.
- `LibraryBuilder` replaces short names of .NET types by the full ones, as the file with the constant may not have run.

## Compatibility of compiled code

A DLL made from Ruby runs on later versions of Boule without being compiled again. From version 1.0 on this holds within a major
version; until then the interface may still change.

- `[CompiledCode(n)]` marks every member of the runtime that emitted IL may use, about 200. The compiler refuses to emit a call to
  any other. IL uses methods and constructors only, and no fields, so the data structures behind them can change. The exception is
  `Value.O`, for [`GC.KeepAlive`](#lifetime-of-variables): a method for that would make programs slower.
- Members may be added. An existing one keeps its signature **and its meaning**, for example what `IsUnw` says about a returned
  value. To replace one, add another and move the old one to a file `Compat.cs`, written in terms of the new. The base classes
  of methods and blocks must not get new abstract members, which the classes in a DLL would lack. A virtual one that calls the
  old one is fine.
- `CompiledCodeAttribute.Current` goes up when members are added. A DLL notes that number (`CompiledFor`). If it is higher than
  `Current` or lower than `Oldest`, the IL does not run; the source is compiled instead, if it is in the DLL.
- Nobody chooses that number: the build adds the lines of the files in `test/compat/interface` to 21, the last one given by hand. So branches that add members at the
  same time, each in a file of its own, neither conflict nor take the same number, and what is merged has a higher one than each of them.
- IL refers to the `System.Runtime` that Boule itself was compiled for, not to `System.Private.CoreLib`, whose contents .NET may move.
- A fix in the runtime reaches old DLLs at once. One in the compiler needs the DLL to be built again.

Two tests guard this, and GitHub runs both for each pull request. `InterfaceTests` compares the marked members with `test/compat/interface.txt` and `test/compat/interface/*.txt`; after an addition,
run it with `UPDATE_INTERFACE=<subject>`, which writes `interface/<subject>.txt`, and build again. Every member has to be used by a saved DLL, and a new one by a snippet in `test/differential`, so that
the next DLLs have it. `test/compat/run.py` runs DLLs saved by earlier versions, also inside a Fiber, and compares what they print. It notices what no list of members shows: that a member means something else,
or that its strings and numbers are written in another way. It can only do that for members that a saved DLL uses, so save new ones with `test/compat/save.py` for each release, previews too. Among
them are two libraries for C#, one with a gem (`test/compat/gems`), because what such a DLL has beside its IL must stay readable too. Before 1.0, a change that breaks the interface raises `Oldest` and replaces
the saved DLLs that are older. What is gone stays in the list and gets a second line, `gone ...`, so that the number still goes up.

[C extensions](#c-extensions) that are installed have a list of their own, `test/compat/extensions.txt`, with the functions of `Boule.CApi.Api`.

## Regex (Loupe)

Pattern -> AST -> bytecode, interpreted at first and compiled to IL when hot. It works on UTF-8 bytes. Patterns without
backreferences, conditions or recursion switch to memoisation after too many steps (`Rx.Tried`), which stops most ReDoS. `Regexp.linear_time?` tells
which these are (`Rx.Linear`).
The .NET engine is generated from the same AST, and only used for ASCII subjects and constructs with equal semantics.

- What was tried in a lookaround or `(?>...)` that captures nothing is known the next time it is entered, too. A state that is still being tried has a mark on
  the stack, so that the end of the body can tell those that led there from those that failed. With captures the memo is for one entry only.
- Whatever a loop goes over without leaving a choice on the stack must be counted as steps, or a pattern gets quadratic before the memo starts.
  `test/fuzz/run.py --nested --remember --tier 100000` tests the memo.
- The clock for `Regexp.timeout` is only looked at now and then, by the interpreter. Compiled code gives up after some steps, and the interpreter goes on.
- Text in another encoding is converted to UTF-8 for a match, and the positions back (`RxText`). A byte that is no character becomes
  a code point outside of Unicode's planes in use, so that `.` matches it but `\w` does not.
- `\p{...}` comes from `UnicodeProperties.bin`, which `tools/generate-unicode-properties.rb` makes from Ruby's own table.
- `Loader` checks each literal while it reads a file, because a mistake in one is a SyntaxError, and warns as CRuby does. A file with
  warnings is not cached, so it warns each time. One in a DLL only warns when that is made.

## Ruby projects

`boule build --library`, which `.rbproj` projects run, writes one DLL with two layers:

- **Public classes**, static, one per exported module, emitted as IL by `PublicTypes`. They reference the framework's reference
  assemblies through a `MetadataLoadContext`; against the running `System.Private.CoreLib` C# would not accept them. Each method
  only calls `RubyModule`, whose members are part of the interface that [stays compatible](#compatibility-of-compiled-code).
- **Resources**: per Ruby file the IL that Verneuil makes, and its source. The source is compiled when there is no IL, because the
  file uses `eval`, or when the IL does not fit this version of Boule. For an entry of a program also what follows `__END__` (`boule/data/<file>`), which becomes `DATA`: a StringIO of
  the source if that is there, and otherwise of the part from `__END__` on, so that `DATA.pos` starts from there. `boule build app.rb` has only that part (`boule/data`).
  Such a DLL knows its source by the path that the build got, so its `require_relative` first looks next to the DLL (`RT.RunsFrom`), and then from that path.

The first call loads the project: its files are registered in `RT.Packed` under `/_/<assembly>/` and the main one is run, so
`require_relative` works as on disk.

A program (`--entry`, `OutputType` `Exe` and `RubyEntry` in a project) is the same DLL with a `Main` method, which calls `RubyProgram.Run`. That runs the main file as the `boule` command runs one
(`RT.RunProgram`, `RT.End`). Its files are compiled as `/_app/<assembly>/...`, which `PackedGems.Locate` turns into the program's directory, as for gems below.
Each entry has a launcher, .NET's `apphost` with the path from there to the DLL (`Boule.targets`), and `LibraryContents.EntryOf` finds the entry by where the running launcher is.
`boule build` with a `.rbproj` does the same without MSBuild (`ProgramBuilder`): `ProjectFile` reads the project, the DLL is compiled against the .NET that runs Boule instead of
reference assemblies, and the parts of Boule and .NET are copied from the directory of the command. Its own launcher is the model for the others (`Launcher`): the path of the DLL in it is replaced, and
for macOS the hashes in its signature. The DLLs are in `vendor/boule`, so the setting `Boule.ProgramDirectory` in the `.runtimeconfig.json` says where the program is (`PackedGems.BaseDirectory`).
Before the main file runs, the project counts as loaded: other threads may call its methods while it runs, and must not wait for its end.

The files are also known to `PackedFiles`, by the same paths, with their directories. `Dir` and `File` ask it: `FileStatus.Of` and `RT.OpenDescriptorOf` only after the system has not found a file, so
nothing gets slower for files that are there, and `Dir` and `Glob` add its names to those on the disk. What asks the system without these methods does not see the files. A packed file is opened as a
copy of its source, in memory on Linux (`memfd_create`) and as a temporary file elsewhere, deleted before the source is written to it, because an `IO` needs a descriptor. `--no-file-list` (`ListPackedFiles` in a project) leaves it out.

A program published with `PublishSingleFile` has its other files there as well. .NET only puts assemblies into such a file, so `boule build-files` (`FilePacker.cs`) makes one of all the rest, the standard
library, data files, gems and Boule's native libraries: `boule.files.dll`, with a list and the compressed files as resources. `ProgramFiles.Open` adds them to `PackedFiles` before anything else runs, since
`prelude.rb` and libprism are among them. So the runtime reads files that may belong to Boule or a gem with `RT.ReadFile` and `RT.IsFile`, not with .NET's `File`. The system can only load a native library,
or a C extension that is machine code, by a path: `ProgramFiles.Loadable` gives one, on Linux `/proc/self/fd/N` of a file in memory that stays open, elsewhere that of a copy in the user's directory for gems.

Gems of a Gemfile are resources too: the compiled Ruby files, each compressed, and one archive of all files (`GemPacker`, `PackedGems`). The archive is unpacked once, into a
directory named after its hash, and the compiled files are registered in `RT.Packed` under their paths there, so `Dir` and `File` find what `require` runs. Compiled code
cannot know that directory. It calls its file `/_gems/<assembly>/<gem>/...`, and `PackedGems.Locate` translates that wherever the runtime gets a file name from
compiled code: `__dir__`, `require_relative`, backtraces. `__FILE__` is compiled as the `__dir__` of a path below the file.

For a program, the files of its gems are not in the DLL but next to it, in `vendor/boule/gems` with the layout of `GEM_HOME` (`--gems`, `PackedGems.BesideProgram`), with the C extensions that RubyGems has compiled.
The DLL has the compiled Ruby files all the same. `Boule.targets` adds the directory to MSBuild's `ContentWithTargetPath` after the compiler has written it, and what goes there with
`Content` before. `Bundler` takes the program's own `Gemfile` there, before `BUNDLE_GEMFILE` and the current directory, and uses the gems that the DLL has registered (`built_in?` in `lib/bundler/runtime.rb`).
It does not run that `Gemfile`, which may read files that are not there, but reads `vendor/boule/gems/bundle`, where the build has written what it said. The same file tells the build that the directory is its own and may be
cleaned. `--gem-list` writes the names of all files that the gems came from, which `CoreCompile` takes as inputs, so a gem whose C extension was compiled again is copied again.

Which comment belongs to which method follows `RBS::InlineParser` (`RbsComments`); the comments themselves
are parsed by RBS's own C parser, whose syntax tree `RbsAnnotation` decodes with a table generated from RBS's `config.yml`.
