# Security

## Reporting a problem

Please do not open an issue for a security problem. Report it in private on GitHub:
[Security > Report a vulnerability](https://github.com/boule-dev/boule/security/advisories/new). Only the maintainers can read it.

Say which version you use (`boule -v`), on which system, and how to see the problem, best with a short program. You get an answer there, and are named in the advisory if you like.

## Supported versions

Boule is a preview. Only the newest version on NuGet gets fixes, as a new version.

## What counts

Boule runs Ruby programs with all rights of the user who starts them, as CRuby does. It is no sandbox, so a program that can read files or start others is no security problem. These are, among others:

- **Data that becomes code or crashes the process**: Strings, regexes, archives, JSON, YAML, certificates and the like that a careful program reads from others
- **TLS and `openssl`**: a certificate or signature that is accepted though CRuby would refuse it
- **The compile cache** (`~/.cache/boule`): another user of the machine who can make Boule load their files
- **Installing gems**: `boule gem` or `boule bundle` accepting a gem or a downloaded compiler with a wrong checksum
- **`boule build`**: files named `*.key` or `.env*` that get into the program without a warning

Problems in CRuby's own libraries that Boule ships, such as RubyGems, are best reported [to Ruby](https://www.ruby-lang.org/en/security/), and those of .NET
[to Microsoft](https://github.com/dotnet/runtime/security/policy). Please tell us as well if Boule needs a new version because of them.
