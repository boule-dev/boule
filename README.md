# Boule

**Ruby 4 for .NET.** Boule compiles Ruby to .NET IL and runs it on the CLR.

> A *boule* is the single crystal of synthetic ruby grown by the Verneuil process: chemically real ruby, made another way.
> That is also why the compiler is called **Verneuil**. The regex engine is **Loupe**, after the magnifier used to inspect gems.

Status: working prototype. It runs real programs and passes 80% of ruby/spec's `language` examples and more
than 95% of those for String, Array and Hash, but much of the core library is still missing. See [docs/status.md](docs/status.md).

## Build and run

Needs the .NET 11 SDK, a C compiler and curl. Only linux-x64 has been tried.

```sh
eng/build-prism.sh                      # the Ruby parser, once
dotnet build Boule.slnx -c Release

alias boule="dotnet $PWD/src/Boule.Cli/bin/Release/net11.0/boule.dll"
boule run app.rb
boule build app.rb -o app.dll && boule run app.dll
boule run --debug app.rb                # unoptimised, with symbols for a .NET debugger
```

A self-contained build with ahead-of-time compiled runtime and prelude, which starts much faster:

```sh
dotnet publish src/Boule.Cli -c Release -r linux-x64 --self-contained -o artifacts/dist
artifacts/dist/boule run app.rb
```

## Layout

| Path | What |
|---|---|
| `src/Boule.Verneuil` | the compiler: Prism AST to IL |
| `src/Boule.Runtime` | object model, method dispatch, fibers, core classes, and `prelude.rb` (the core methods written in Ruby) |
| `src/Boule.Loupe` | Onigmo-compatible regex engine, with System.Text.RegularExpressions as an optional second engine |
| `src/Boule.Cli` | the `boule` command |
| `test` | differential tests, regex fuzzing and the ruby/spec runner, all judged by a reference Ruby |
| `bench` | benchmarks |

## Test

The tests compare against a real Ruby 4.0. Point `RUBY` at one:

```sh
export RUBY="/path/to/ruby-4.0 --disable-gems"
python3 test/differential/run.py
python3 test/fuzz/run.py
python3 test/spec/run.py --spec /path/to/ruby/spec language
```

Set `BOULE="artifacts/dist/boule run"` to test the published build instead.

## Environment variables

| Variable | Effect |
|---|---|
| `BOULE_CACHE=<dir>` | keep compiled files in `<dir>`. Use a directory only you can write to: cached DLLs are executed |
| `BOULE_REGEX_ENGINE` | `onig` (default), `auto` (use .NET's engine where semantics match), `nb` (.NET NonBacktracking; see the known .NET bug in docs) |
| `BOULE_REGEX_TIER=<n>` | compile a regex to IL after `n` searches (default 200) |
| `BOULE_EAGER=1` | compile all methods up front |
| `BOULE_TIME=1`, `BOULE_TRACE=1` | print start-up timings, .NET stack traces |

## Debug

Any .NET debugger can set breakpoints in `.rb` files, step, inspect values and stop at uncaught errors, also inside Fibers.
Use a published build and `run --debug`. For VS Code with a debugger of type `coreclr`:

```json
{
  "type": "coreclr",
  "request": "launch",
  "name": "Ruby (Boule)",
  "program": "/path/to/artifacts/dist/boule",
  "args": ["run", "--debug", "${file}"],
  "cwd": "${workspaceFolder}"
}
```

In watches and conditions, a Ruby value's `Inspect` gives its Ruby form: `price.Inspect == "25"`.
`test/debugger/run.py` runs this against [netcoredbg](https://github.com/Samsung/netcoredbg); the VS Code setup itself is untested.

## License

[MIT](LICENSE). See also [third-party notices](THIRD-PARTY-NOTICES.md).
