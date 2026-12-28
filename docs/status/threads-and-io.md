# Fibers, threads, processes and IO

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Fibers

`Fiber.yield` works in blocks and in the methods of the program that builtin methods call most: `to_s`, `inspect`, `<=>`, `===` and `hash`, the block of a Hash and those of `sort` and `class_eval`. Elsewhere it cannot
suspend code that C# or C calls, and raises a `FiberError`:

- `==`, `eql?` and `coerce` if a builtin method calls them (`include?`, `uniq`, `Array#==`), and implicit conversions such as `to_str`, `to_ary` and `to_proc`
- `respond_to_missing?`, `initialize_copy`, `const_missing`, and hooks such as `inherited` and `method_added`
- `rescue` with an own `===`, `Range#===`, the ends of a new Range, `+` of an object that `sum` adds, `full_message`, `format`, `IO#write` and `<<` of an object with its own `to_s`, `inspect` of an exception with one, and the `hash` of a Struct, Set or Hash that has such objects in it
- the blocks of `scrub`, `unpack`, `trace_var` and TracePoint, and blocks that C or .NET calls
- `marshal_dump`, `_load` and the like; `to_json`, `as_json` and `on_load`; and the `read` and `write` of an object that `GzipReader` and `GzipWriter` use
- a string of code, for `eval` as for `instance_eval`
- a method with a Hash, a call or a String that has hundreds of elements, arguments or interpolations which are calls themselves

Also different:

- `resume` and `transfer` return nil when the other Fiber is killed. CRuby returns what that Fiber got last
- `Fiber#kill` from another thread always says `fiber called across threads`
- `inspect` of an Array or Hash asks all elements first. If another Fiber changes the Array while an element waits, the result can have the new elements, too

## Fiber scheduler

`Fiber.set_scheduler` works, and with it gems such as `async` ([example](../../examples/fiber_scheduler.rb)). TLS was not tried. Different from CRuby:

- **A C extension that waits stops the whole thread**, because a Fiber cannot switch across C code. In CRuby the other Fibers go on. If the extension waits for one of them, the program hangs:
  `MessagePack::Unpacker.new(pipe).read` never returns if another Fiber of the same thread is to write to the pipe
- Writing to `$stdout` never asks the scheduler. If nobody reads from its pipe, the whole thread waits. CRuby lets the other Fibers go on if the scheduler has `io_write`, as that of `async`, or if `$stdout` is non-blocking
- `io_wait` gets the `timeout` of the IO, where CRuby gives nil
- `io_pread`, `io_pwrite`, `io_close` and `blocking_operation_wait` are never called, `read_nonblock` does not call `io_read`, and `IO::Buffer#read` and `write` do not ask the scheduler
- An error that ends `gets` or `read` while they wait leaves what they had read for the next read. CRuby loses it
- An error raised in `unblock` can be lost if the thread that calls it is ending
- Fibers that write to the same IO take turns, which is slower: four that each write 7 KB 200 times take about 210 ms (CRuby 4)

## Threads

- `Thread#raise` and `Thread#kill` reach a thread that runs Ruby code, waits for another thread, or on Linux and macOS waits for a file. One that is in another long call of .NET code, such as `sort`, or writes
  to a full `$stdout`, notices them only afterwards. If the main thread is in such a call, `exit` in another `Thread` ends the program after a second without the `ensure` blocks of the main thread
- `Thread#priority` has no effect, and there is no `Thread#set_trace_func`
- Finalizers run on a thread of their own, and not at exit

## Processes and signals

- **There is no `fork`.** `fork`, `Process.daemon` and `IO.popen("-")` raise NotImplementedError, and `respond_to?(:fork)` is false: a copy of the process would have only one of the threads that .NET needs, so no
  Ruby code could run in it. Servers that start workers with `fork` have to run with threads instead
- `spawn`, `system`, `exec`, `IO.popen`, `Process.wait` and Open3 work, without the options `uid` and `gid`. With `umask:` or `rlimit_*`, and on macOS while `SIGUSR1` is ignored, a shell starts the program:
  a name given for `$0` is lost, and an emptied environment has `SHLVL`
- `exec` raises NotImplementedError in a .NET program that embeds Boule, because it would replace that program. Otherwise it first writes what is still in the buffers of `$stdout` and `$stderr`,
  which CRuby loses. If it fails, the redirections are undone, which CRuby does not do
- In a .NET program that embeds Ruby, `$0 = "name"` and `Process.setproctitle` do not change what `ps` shows
- `Signal.trap` with a string of code sees the variables of the main program only if that mentions `TOPLEVEL_BINDING`. `trap("CHLD", "IGNORE")` runs no handler, but does not tell the system to forget
  processes that ended. SIGTERM ends a program also if it was ignored when the program started, because .NET's own handler has already taken its place. While `$stdout` waits because nobody reads
  from its pipe, no signal is handled

## Files, IO and sockets

- `IO#pathconf` is missing
- The warning about a nested `Dir.chdir` does not say where the first one was
- `each_byte` after a buffered write writes first, CRuby reads first
- `File.realdirpath` keeps the encoding of a relative path, where CRuby gives BINARY if it is not ASCII. The name of a file given to `eval` loses bytes that are not UTF-8
- `PTY.spawn` names the program in the error if it is not there, where CRuby says `fork failed`
- If another thread closes an IO that `IO.select` waits for, `select` raises an IOError, where CRuby goes on waiting
- `IO::Buffer`: a slice goes on working when its buffer is resized and still has these bytes, as in Ruby 4.1; in 4.0 that depends on whether the memory moved. An unknown encoding is an
  ArgumentError in `get_string`, where CRuby takes it for binary
- Sockets: `read_nonblock` and `write_nonblock` make a socket non-blocking, as they do with pipes, while CRuby on Linux leaves that as it was. `connect` to a UNIX socket whose queue is full waits for
  room, where CRuby returns as if it were connected
- .NET itself needs descriptors to start a thread and to load a part of itself. A program that has used up all of them, and still holds them, can get other errors than `Errno::EMFILE`, or hang
