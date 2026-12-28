# Fibers, threads, processes and IO

Part of the [status](../status.md) of Boule. Differences from CRuby 4.0.10. 

## Fibers

`Fiber.yield` cannot suspend code that C# calls, and raises a `FiberError` there:

- the blocks of `sort`, `sort!`, `scrub`, `unpack` and `Hash.new`, and blocks that C or .NET calls
- `<=>`, `hash`, `to_s` and `inspect` of the program if `sort`, a Hash, an interpolation or the `inspect` of an Array calls them
- `marshal_dump`, `_load` and the like; `to_json`, `as_json` and `on_load`; and the `read` and `write` of an object that `GzipReader` and `GzipWriter` use
- a string of code, for `eval` as for `instance_eval`
- a method with a Hash, a call or a String that has hundreds of elements, arguments or interpolations which are calls themselves

## Threads

- `Thread#raise` and `Thread#kill` reach a thread that runs Ruby code, waits for another thread, or on Linux and macOS waits for a file. One that is in another long call of .NET code, such as `sort`, or writes
  to a full `$stdout`, notices them only afterwards. If the main thread is in such a call, `exit` in another `Thread` ends the program after a second without the `ensure` blocks of the main thread
- `Thread#priority` has no effect, and there is no `Thread#set_trace_func`
- Finalizers run on a thread of their own, and not at exit

## Processes and signals

- `fork`, `Process.daemon` and `IO.popen("-")` raise NotImplementedError, and `respond_to?(:fork)` is false: a copy of the process would have only one of the threads that .NET needs, so no
  Ruby code could run in it
- `spawn`, `system`, `exec`, `IO.popen`, `Process.wait` and Open3 work, without the options `uid` and `gid`. With `umask:` or `rlimit_*`, and on macOS while `SIGUSR1` is ignored, a shell starts the program:
  a name given for `$0` is lost, and an emptied environment has `SHLVL`
- `exec` raises NotImplementedError in a .NET program that embeds Boule, because it would replace that program. Otherwise it first writes what is still in the buffers of `$stdout` and `$stderr`,
  which CRuby loses. If it fails, the redirections are undone, which CRuby does not do
- `Process.setproctitle` changes nothing that `ps` shows
- `Signal.trap` with a string of code sees the variables of the main program only if that mentions `TOPLEVEL_BINDING`. `trap("CHLD", "IGNORE")` runs no handler, but does not tell the system to forget
  processes that ended. SIGTERM ends a program also if it was ignored when the program started, because .NET's own handler has already taken its place. While `$stdout` waits because nobody reads
  from its pipe, no signal is handled

## Files, IO and sockets

- `Dir` lacks `chroot`, `fchdir`, `for_fd` and `fileno`, `IO` lacks `pathconf`. `Pathname` lacks what `File` lacks
- If another thread closes an IO that `IO.select` waits for, `select` raises an IOError, where CRuby goes on waiting
- `IO::Buffer`: a slice goes on working when its buffer is resized and still has these bytes, as in Ruby 4.1; in 4.0 that depends on whether the memory moved. An unknown encoding is an
  ArgumentError in `get_string`, where CRuby takes it for binary
- Sockets: `read_nonblock` and `write_nonblock` make a socket non-blocking, as they do with pipes, while CRuby on Linux leaves that as it was. `connect` to a UNIX socket whose queue is full waits for
  room, where CRuby returns as if it were connected
- .NET itself needs descriptors to start a thread and to load a part of itself. A program that has used up all of them, and still holds them, can get other errors than `Errno::EMFILE`, or hang
