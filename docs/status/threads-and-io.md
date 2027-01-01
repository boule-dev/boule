# Fibers, threads, processes and IO

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Fibers

`Fiber.yield` works in blocks and in the methods of the program that builtin methods call most: `to_s`, `inspect`, `<=>`, `===` and `hash`, the block of a Hash and those of `sort` and `class_eval`.
Elsewhere it cannot suspend code that C# or C calls, and raises a `FiberError`:

- `==`, `eql?` and `coerce` if a builtin method calls them (`include?`, `uniq`, `Array#==`), and implicit conversions such as `to_str`, `to_ary` and `to_proc`
- `respond_to_missing?`, `initialize_copy`, `const_missing`, and hooks such as `inherited` and `method_added`
- `rescue` with an own `===`, `Range#===` and `cover?` (also with an own `<=>`), the ends of a new Range, `+` of an object that `sum` adds, `full_message`, `format`, `IO#write` and `<<` of an object with its own `to_s`,
  `inspect` of an exception with one, and the `hash` of a Struct, Set or Hash that has such objects in it
- the blocks of `scrub`, `unpack`, `trace_var` and TracePoint, and blocks that C or .NET calls
- `marshal_dump`, `_load` and the like; `to_json`, `as_json` and `on_load`; and the `read` and `write` of an object that `GzipReader` and `GzipWriter` use
- the body of a `class` or `module`, and a string of code for `instance_eval` or `class_eval`. `eval`, `require` and `load` can suspend a Fiber
- a method with a single `when` that has hundreds of values which are calls themselves

Also different:

- `resume` and `transfer` return nil when the other Fiber is killed. CRuby returns what that Fiber got last
- `Fiber#kill` from another thread always says `fiber called across threads`
- `inspect` of an Array or Hash asks all elements first. If another Fiber changes the Array while an element waits, the result can have the new elements, too

## Fiber scheduler

`Fiber.set_scheduler` works, and with it gems such as `async` ([example](../../examples/fiber_scheduler.rb)). TLS and extensions in C work with it, too. Different from CRuby:

- Each Fiber that waits in the C code of a gem takes a thread of the system, until the Ruby Thread ends if the program has lost the Fiber. The `ensure` blocks of such Fibers run then
  ([gems](../gems.md#c-extensions))
- If nobody reads from the pipe of `$stdout`, writing to it asks the scheduler with `io_write`, or `io_wait` if it has none. In CRuby the second is only so if `$stdout` is non-blocking, otherwise the
  whole thread waits. `$stderr.puts` calls `io_write` once for the whole line, CRuby twice
- `io_wait` gets the `timeout` of the IO, where CRuby gives nil
- `io_close` is never called, `io_pread` and `io_pwrite` only by `IO::Buffer`, and `blocking_operation_wait` only for C extensions. `read_nonblock` does not call `io_read`
- An error that ends `gets` or `read` while they wait leaves what they had read for the next read. CRuby loses it
- An error raised in `unblock` can be lost if the thread that calls it is ending
- Fibers that write to the same IO take turns, which is slower: four that each write 7 KB 200 times to a pipe take about 70 ms (CRuby 28)

## Threads

- `Thread#raise` and `Thread#kill` reach a thread that runs Ruby code, waits for another thread, or on Linux and macOS waits for a file. One that is in another long call of .NET code, such as `sort`,
  or writes to a full `$stdout`, notices them only afterwards. If the main thread is in such a call, `exit` in another `Thread` ends the program after a second without the `ensure` blocks of the main
  thread
- An error or `Thread#kill` that arrives while another error is on its way out through an `ensure` can replace that one and get lost. It needs a thread that raises all the time: of 300 `Thread#raise`
  against a loop of `Timeout.timeout(0.0005)`, 19 were lost (CRuby none). Signals are safe from this but for rare cases
- `Thread#priority` has no effect
- Finalizers run on a thread of their own, and at exit on the main thread. There they can start a Thread, which is a ThreadError in CRuby

## Ractors

`Ractor.new`, `Ractor::Port`, `select`, `value`, `monitor`, `make_shareable`, `shareable_proc` and `move: true` work as in Ruby 4.0 ([example](../../examples/ractors.rb), [Ractors and
.NET](../interop.md#ractors)). A Ractor is a Thread with a mailbox, and runs at the same time as the others. Different from CRuby:

- **Constants, global variables and class variables are not checked**, on purpose. CRuby raises an error if a Ractor uses one whose value can change. So more programs work here, for example
  `OptionParser` inside of a Ractor, but they have to take care of what they share
- A block counts as using a variable also if that code can never run, as in `x = 1 if false`, and is then refused
- Fiber, Dir, ThreadGroup, WeakMap and `Encoding::Converter` cannot be sent; CRuby gives a copy that does not work. A Set with elements that cannot be shared is copied, which is an error in CRuby
- `dup` and `clone` of a shareable Proc are not shareable
- After `move: true`, a few builtin methods that get the moved object raise a TypeError where CRuby has `Ractor::MovedError`, for example `"#{x}"`, and `{} == h` is true for a moved Hash (false)
- `binding.local_variable_set` with the name of a variable outside of the block is a SyntaxError

## Processes and signals

- **There is no `fork`.** `fork` and `IO.popen("-")` raise NotImplementedError, and `respond_to?(:fork)` is false: a copy of the process would have only one of the threads that .NET needs, so no
  Ruby code could run in it. Servers that start workers with `fork` have to run with threads instead
- **`Process.daemon`** needs `boule --allow-daemon` or `AllowDaemon="true"` in a Ruby project, otherwise it raises a NotImplementedError that says so. Other threads go on in the daemon, and `$$` does
  not change ([more](../interop.md#programs))
- `spawn`, `system`, `exec`, `IO.popen`, `Process.wait` and Open3 work, without the options `uid` and `gid`. Except on Windows, with `umask:` or `rlimit_*`, and on macOS while `SIGUSR1` is ignored, a shell starts the
  program: a name given for `$0` is lost, and an emptied environment has `SHLVL`
- `exec` raises NotImplementedError in a .NET program that embeds Boule, because it would replace that program. Otherwise it first writes what is still in the buffers of `$stdout` and `$stderr`,
  which CRuby loses. If it fails, the redirections are undone, which CRuby does not do
- In a .NET program that embeds Ruby, `$0 = "name"` and `Process.setproctitle` do not change what `ps` shows
- `Signal.trap` with a string of code sees the variables of the main program only if that mentions `TOPLEVEL_BINDING`. `trap("CHLD", "IGNORE")` runs no handler, but does not tell the system to forget
  processes that ended. SIGTERM ends a program also if it was ignored when the program started, because .NET's own handler has already taken its place, and `trap` does not tell that SIGPIPE was
  ignored then. While `$stdout` waits because nobody reads from its pipe, no signal is handled
- The limit of open files is raised to the highest allowed one (10240 on macOS) before the program starts. `Process.getrlimit(:NOFILE)` shows that number and child processes inherit it, unless `spawn`
  gets `rlimit_nofile:`
- Without a standard input (`<&-`) .NET does not start

## Files, IO and sockets

- `$stdout.syswrite` to a pipe or file waits in the buffer of `$stdout`, and is lost if the program is killed
- The warning about a nested `Dir.chdir` does not say where the first one was
- `each_byte` after a buffered write writes first, CRuby reads first
- `File.realdirpath` keeps the encoding of a relative path, where CRuby gives BINARY if it is not ASCII. The name of a file given to `eval` loses bytes that are not UTF-8
- `PTY.spawn` names the program in the error if it is not there, where CRuby says `fork failed`
- If another thread closes an IO that `IO.select` waits for, `select` raises an IOError at once, CRuby only when the timeout is over
- `IO::Buffer`: a slice goes on working when its buffer is resized and still has these bytes, as in Ruby 4.1; in 4.0 that depends on whether the memory moved. An unknown encoding is an
  ArgumentError in `get_string`, where CRuby takes it for binary
- Sockets: `read_nonblock` and `write_nonblock` make a socket non-blocking, as they do with pipes, while CRuby on Linux leaves that as it was. `connect` to a UNIX socket whose queue is full waits for
  room, where CRuby returns as if it were connected
- .NET itself needs descriptors to start a thread and to load a part of itself. A program that has used up all of them, and still holds them, can get other errors than `Errno::EMFILE`, or hang
