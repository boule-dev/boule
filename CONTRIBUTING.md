# Contributing

## Reporting a bug

The most useful report is a short Ruby program that prints something else in Boule than in CRuby 4.0, with both outputs and what `boule -v` says. Look into [docs/status.md](docs/status.md) first: known
differences are listed there. Security problems go [here](SECURITY.md) instead.

## Before a larger change

Please open an issue before you write a new feature, a change of the public API or anything that touches many files, so that no work is lost. Small fixes need none.

Boule follows CRuby 4.0.10, also where another behaviour looks nicer. Pure Ruby libraries are taken from CRuby unchanged and not written again (`eng/update-stdlib.sh`).

## Building and testing

[README.md](README.md#build-and-run) says how to build, and [which tests there are](README.md#test). Most compare Boule with a real Ruby 4.0.10. For a usual change these are enough:

```sh
export RUBY="/path/to/ruby-4.0.10 --disable-gems"
python3 test/differential/run.py range_ends range_cover       # some snippets; without names all of them
python3 test/spec/run.py --spec /path/to/ruby/spec core/range  # the part of ruby/spec for what you changed
dotnet test test/hosting -c Release                            # .NET interop, needs no Ruby
```

The first (all snippets) and the last also run on GitHub for each pull request.

- **Tests**: a snippet for each change that a Ruby program can see, in the file for its subject in `test/differential/cases/`
- **Examples**: a new feature that people use directly gets one in `examples/`, with its output in `test/examples/<name>.txt`
- **docs/status.md and docs/status/** are updated from time to time in one go. Say in the pull request what should change there
- [docs/architecture.md](docs/architecture.md) says how Boule works, and why. Code that compiled Ruby calls has [rules of its own](docs/architecture.md#compatibility-of-compiled-code), because old DLLs need it

### Changing the public .NET API

`eng/pack.sh` compares the package `Boule` with the last release on nuget.org, and fails if a public member is gone, has another signature or other parameter names. GitHub does that for each pull request, in the job
`windows-packages`. New members are fine, but a new optional parameter is not: programs that are already compiled look for the old signature, so add an overload. A changed default value is not noticed.

If the change is intended, this command records it in `eng/packages/Boule/CompatibilitySuppressions.xml`. Commit that file, and say in the pull request why the change is needed:

```sh
dotnet pack eng/packages/Boule -c Release -p:ApiCompatGenerateSuppressionFile=true
```

What counts is the namespace `Boule`. Types in others, such as `Boule.Runtime`, are [public for technical reasons](docs/interop.md#ruby-from-c). The check cannot leave them out, so record changes there too. What compiled
Ruby code uses of them has [rules of its own](docs/architecture.md#compatibility-of-compiled-code).

The release is downloaded once. Without a connection, `dotnet pack eng/packages/Boule -c Release -o artifacts/packages -p:EnablePackageValidation=false` packs without comparing.

### After a release

As soon as the packages are on nuget.org, and not before, since both steps need them:

- `PackageValidationBaselineVersion` in `eng/packages/Boule/Boule.csproj` becomes the released version, and `eng/packages/Boule/CompatibilitySuppressions.xml` is deleted: its changes are in the release now.
  Only what was merged after the commit of the release stays in it
- [`test/compat/save.py`](test/compat/save.py) saves the DLLs that the released `boule` makes

## Commits and pull requests

The title of both is `scope: What it does`, as in `string: Change long Strings in place`. The scope is one of

- `compiler`, `runtime`, `rbs`, `interop`, `capi`, `ffi`, `gems`, `stdlib`, `cli`, `build`, `test`, `docs`
- or the class or library: `string`, `array`, `fiber`, `io`, `openssl`...

If `main` has moved on, rebase the branch instead of merging `main` into it.

What you contribute is under the [MIT license](LICENSE) of the project. Name the source and its license in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) if you follow or copy code of others.

Everyone here is asked to follow the [code of conduct](CODE_OF_CONDUCT.md).
