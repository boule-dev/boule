#!/usr/bin/env python3
"""Uses the packages built by eng/pack.sh like a user would: C# and F# programs, Ruby projects that use each other,
incremental builds, error positions, a Ruby library that is itself installed from a package, and .rb files in C#, F# and VB
projects."""
import os
import pathlib
import subprocess
import sys
import tempfile

PACKAGES = pathlib.Path(__file__).resolve().parents[2] / "artifacts/packages"
RUBY = '<Project Sdk="Boule.Sdk/0.0.1"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>%s</Project>'
PROGRAM = (
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework>'
    "<OutputType>Exe</OutputType></PropertyGroup>%s</Project>"
)
FILES = {
    "tax/Tax.rbproj": RUBY % "",
    "tax/tax.rb": "module Tax\n  #: (Integer) -> Float\n  def self.on(cents) = cents * 0.05\nend\n",
    # Ruby using another Ruby project through .NET
    "shop/Shop.rbproj": RUBY % '<ItemGroup><ProjectReference Include="../tax/Tax.rbproj" /></ItemGroup>',
    "shop/shop.rb": 'require_relative "lib/names"\nmodule Shop\n'
    "  #: (Integer, ?Integer) -> Float\n  def self.total(price, count = 1) = price * count + DotNet::Tax.On(price * count)\n"
    "  #: (String?) -> String\n  def self.label(x) = x || Names::DEFAULT\nend\n",
    "shop/lib/names.rb": 'module Names\n  DEFAULT = "none"\nend\n',
    "cs/cs.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../shop/Shop.rbproj" /></ItemGroup>',
    "cs/Program.cs": 'System.Console.WriteLine($"{Shop.Total(100, 2)} {Shop.Label(null)}");',
    "fs/fs.fsproj": PROGRAM
    % '<ItemGroup><Compile Include="Program.fs" /><ProjectReference Include="../shop/Shop.rbproj" /></ItemGroup>',
    "fs/Program.fs": 'printfn "%g %s" (Shop.Total 100L) (Shop.Label "pen")\n',
    "installed/installed.csproj": PROGRAM % '<ItemGroup><PackageReference Include="Tax" Version="1.0.0" /></ItemGroup>',
    "installed/Program.cs": "System.Console.WriteLine(Tax.On(40));",
}
# .rb files next to those of another language
CALC = 'module Calc\n  #: (Integer) -> Integer\n  def self.twice(x) = x * 2\n  #: () -> String\n  def self.up = %s\nend\n'
MIXED = PROGRAM % '<ItemGroup><PackageReference Include="Boule.Build" Version="0.0.1" />%s</ItemGroup>'
FILES |= {
    "mixcs/Mix.csproj": MIXED % "",
    "mixcs/mix.rb": 'require_relative "rules/calc"\n',
    "mixcs/rules/calc.rb": CALC % 'DotNet::Texts.Upper("c#")',
    "mixcs/Program.cs": 'System.Console.WriteLine($"{Calc.Twice(2)} {Calc.Up()}");\n'
    "public static class Texts { public static string Upper(string s) => s.ToUpper(); }",
    "mixfs/Mix.fsproj": MIXED % '<Compile Include="Program.fs" />',
    "mixfs/calc.rb": CALC % 'DotNet::Program::Texts.upper("f#")',
    "mixfs/Program.fs": "module Texts =\n  let upper (s: string) = s.ToUpper()\n\n"
    '[<EntryPoint>]\nlet main _ =\n  printfn "%d %s" (Calc.Twice 2L) (Calc.Up())\n  0\n',
    "mixvb/Mix.vbproj": MIXED % "",
    "mixvb/calc.rb": CALC % 'DotNet::Mix::Texts.Upper("vb")',
    "mixvb/Program.vb": "Public Class Texts\n  Public Shared Function Upper(s As String) As String\n    Return s.ToUpper()\n"
    '  End Function\nEnd Class\nModule P\n  Sub Main()\n    System.Console.WriteLine(Calc.Twice(2) & " " & Calc.Up())\n'
    "  End Sub\nEnd Module\n",
    # a library with Ruby inside, referenced as a project and as a package
    "both/Both.csproj": (MIXED % "").replace("<OutputType>Exe</OutputType>", ""),
    "both/calc.rb": CALC % '"up"',
    "both/Api.cs": "public static class Api { public static long Four() => Calc.Twice(2); }",
    "useproject/app.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../both/Both.csproj" /></ItemGroup>',
    "useproject/Program.cs": "System.Console.WriteLine(Api.Four());",
    "usepackage/app.csproj": PROGRAM % '<ItemGroup><PackageReference Include="Both" Version="1.0.0" /></ItemGroup>',
    "usepackage/Program.cs": "System.Console.WriteLine(Api.Four());",
    "noruby/app.csproj": MIXED % "",
    "noruby/Program.cs": 'System.Console.WriteLine("fine");',
}
failed = 0


def check(name, ok, detail=""):
    global failed
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else "\n" + detail))


with tempfile.TemporaryDirectory(prefix="boule-packages-") as root:
    root = pathlib.Path(root)
    # its own package cache, as the version number does not change from build to build
    env = {**os.environ, "NUGET_PACKAGES": str(root / "nuget"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1"}

    def dotnet(*args):
        r = subprocess.run(["dotnet", *args], cwd=root, env=env, capture_output=True, text=True)
        return r.returncode, r.stdout + r.stderr

    def write(path, text):
        (root / path).parent.mkdir(parents=True, exist_ok=True)
        (root / path).write_text(text)

    for path, text in FILES.items():
        write(path, text)
    write(
        "nuget.config",
        f'<configuration><packageSources><add key="boule" value="{PACKAGES}" />'
        f'<add key="here" value="{root}/out" /></packageSources></configuration>',
    )
    (root / "out").mkdir()

    def runs(name, project, expected):
        code, output = dotnet("run", "--project", project)
        # the last line also shows that nothing was printed to standard error, such as a prelude from another build
        check(name, code == 0 and output.strip() == expected, output)

    runs("C# uses a Ruby project that uses another", "cs", "210 none")
    runs("F# uses the same project", "fs", "105 pen")

    dll = root / "shop/obj/Debug/net11.0/Shop.dll"
    before = dll.stat().st_mtime_ns
    dotnet("build", "cs")
    check("an unchanged project is not compiled again", dll.stat().st_mtime_ns == before)
    write("shop/lib/names.rb", 'module Names\n  DEFAULT = "nothing"\nend\n')
    runs("a changed file is", "cs", "210 nothing")
    (root / "shop/lib/names.rb").unlink()
    write("shop/shop.rb", FILES["shop/shop.rb"].replace('require_relative "lib/names"\n', "").replace("Names::DEFAULT", '"-"'))
    runs("and so is a project that lost one", "cs", "210 -")

    write("shop/shop.rb", "module Shop\n  #: (Strin) -> String\n  def self.label(x) = x\nend\n")
    code, output = dotnet("build", "shop")
    check("errors have a position", code != 0 and "shop.rb(2,3): error BOULE0001:" in output, output)

    code, output = dotnet("pack", "tax", "-o", "out")
    check("dotnet pack", code == 0, output)
    runs("a Ruby library from a package", "installed", "2")

    runs("Ruby in a C# project", "mixcs", "4 C#")
    runs("Ruby in an F# project", "mixfs", "4 F#")
    runs("Ruby in a VB project", "mixvb", "4 VB")
    runs("a project that has the package but no Ruby", "noruby", "fine")
    runs("a C# library with Ruby inside", "useproject", "4")
    dotnet("pack", "both", "-o", "out")
    runs("the same library from a package", "usepackage", "4")

    dll = root / "mixcs/obj/Debug/net11.0/Mix.Ruby.dll"
    before = dll.stat().st_mtime_ns
    write("mixcs/Program.cs", FILES["mixcs/Program.cs"].replace("s.ToUpper()", "s + s"))
    runs("changing the C# code", "mixcs", "4 c#c#")
    check("does not compile the Ruby code again", dll.stat().st_mtime_ns == before)
    write("mixcs/rules/calc.rb", FILES["mixcs/rules/calc.rb"].replace("x * 2", "x * 3"))
    runs("changing the Ruby code does", "mixcs", "6 c#c#")
    code, output = dotnet("publish", "mixcs", "-o", "published")
    code, output = dotnet("published/Mix.dll")
    check("dotnet publish", code == 0 and output.strip() == "6 c#c#", output)
    write("mixcs/rules/calc.rb", CALC.replace("Integer) ->", "Integr) ->") % "1")
    code, output = dotnet("build", "mixcs")
    check("errors in Ruby files have a position", code != 0 and "calc.rb(2,3): error BOULE0001:" in output, output)
    dotnet("clean", "mixcs")
    check("dotnet clean", not dll.exists())

sys.exit(failed > 0)
