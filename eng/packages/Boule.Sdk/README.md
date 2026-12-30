# Boule.Sdk

Builds Ruby projects (`.rbproj`) into .NET libraries and programs. **This is a preview.** DLLs made from Ruby may have to be built again for a later version.

`dotnet new` makes such projects with the package `Boule.Templates`.

```xml
<!-- Greeter/Greeter.rbproj -->
<Project Sdk="Boule.Sdk/0.1.0-preview.2">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>
```

```ruby
# Greeter/greeter.rb
module Greeter
  #: (String) -> String
  def self.greet(name) = "Hello, #{name}"
end
```

```csharp
// App.csproj: <ProjectReference Include="../Greeter/Greeter.rbproj" />
string s = Greeter.Greet("Ada");
```

The project gets the package `Boule`, which runs the code, by itself. Needs the .NET 11 SDK on Linux, macOS or Windows, x64 or arm64. Windows on arm64 and Macs with an
Intel CPU are tested with a few programs only.
