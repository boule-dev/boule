# Boule.Templates

Ruby projects for `dotnet new`. **This is a preview.**

```sh
dotnet new install Boule.Templates

dotnet new boule-console -o Hello       # a program
dotnet run --project Hello -- Ada

dotnet new boule-classlib -o Greeter    # a library for C#, F# and Visual Basic
dotnet new console -o App
dotnet add App reference Greeter        # App can now call Greeter.Greet("Ada")
```

The projects use the package `Boule.Sdk` of the same version as the templates. To take a later one, change the number in the `.rbproj` file.

Needs the .NET 11 SDK on Linux, macOS or Windows, x64 or arm64. Windows on arm64 and Macs with an Intel CPU are tested with a few programs only.
[More about Ruby projects](https://github.com/boule-dev/boule/blob/main/docs/interop.md#ruby-projects)
