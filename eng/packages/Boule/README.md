# Boule

Ruby 4 for .NET: compiles Ruby to .NET IL and runs it inside a .NET program. **This is a preview.** The API can still change, and DLLs made from Ruby may have to be built again for a later version.

```csharp
using Boule;

var ruby = RubyEngine.Shared;
ruby.Eval("def greet(name) = \"Hello, #{name}\"");
string s = ruby.Call<string>("greet", "Ada");
```

Needs .NET 11. For Linux with glibc, macOS and Windows, x64 and arm64. Windows and Macs with an Intel CPU are tested with a few programs only. Alpine Linux does not work.

The standard library of Ruby and its licences come with the package. To build Ruby projects (`.rbproj`) that C# and F# can reference, use the package `Boule.Sdk`.
