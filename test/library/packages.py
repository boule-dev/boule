#!/usr/bin/env python3
"""Uses the packages built by eng/pack.sh like a user would: C# and F# programs, Ruby projects that use each other,
incremental builds, error positions, and a Ruby library that is itself installed from a package."""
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
    # the standard library comes with the package Boule
    "tax/tax.rb": 'require "stringio"\nmodule Tax\n  #: (Integer) -> Float\n  def self.on(cents) = StringIO.new("0.05").read.to_f * cents\nend\n',
    # Ruby that takes and returns types of a C# project and of .NET
    "model/model.csproj": '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>',
    "model/Order.cs": "namespace Model;\npublic record Order(string Name, System.DateTime Due);\n",
    "rules/Rules.rbproj": RUBY % '<ItemGroup><ProjectReference Include="../model/model.csproj" /></ItemGroup>',
    "rules/rules.rb": "module Rules\n  Order = DotNet::Model::Order\n"
    "  #: (Order, DotNet::System::TimeSpan) -> Order\n"
    "  def self.delay(order, by) = Order.new(order.name, order.due.Add(by))\nend\n",
    "orders/orders.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../rules/Rules.rbproj" /></ItemGroup>',
    "orders/Program.cs": "using System;\nusing Model;\nOrder later = Rules.Delay(new Order(\"pen\", new DateTime(2026, 12, 26)), TimeSpan.FromDays(1));\n"
    'Console.WriteLine($"{later.Name} {later.Due:yyyy-MM-dd}");',
    "ordersfs/ordersfs.fsproj": PROGRAM
    % '<ItemGroup><Compile Include="Program.fs" /><ProjectReference Include="../rules/Rules.rbproj" /></ItemGroup>',
    "ordersfs/Program.fs": "open System\nlet later = Rules.Delay(Model.Order(\"pen\", DateTime(2026, 12, 26)), TimeSpan.FromDays 1.0)\n"
    'printfn "%s %s" later.Name (later.Due.ToString "yyyy-MM-dd")\n',
    # Ruby using another Ruby project through .NET
    "shop/Shop.rbproj": RUBY % '<ItemGroup><ProjectReference Include="../tax/Tax.rbproj" /></ItemGroup>',
    "shop/shop.rb": 'require_relative "lib/names"\nmodule Shop\n'
    "  #: (Integer, ?Integer) -> Float\n  def self.total(price, count = 1) = price * count + DotNet::Tax.On(price * count)\n"
    "  #: (String?) -> String\n  def self.label(x) = x || Names::DEFAULT\n"
    "  #: (RubyString, String) -> void\n  def self.add(text, more) = text << more\nend\n",
    "shop/lib/names.rb": 'module Names\n  DEFAULT = "none"\nend\n',
    "cs/cs.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../shop/Shop.rbproj" /></ItemGroup>',
    "cs/Program.cs": 'System.Console.WriteLine($"{Shop.Total(100, 2)} {Shop.Label(null)}");',
    "fs/fs.fsproj": PROGRAM
    % '<ItemGroup><Compile Include="Program.fs" /><ProjectReference Include="../shop/Shop.rbproj" /></ItemGroup>',
    "fs/Program.fs": 'let s = Boule.RubyString "a"\nShop.Add(s, "b")\n'
    'let labels = [ "x" ] |> List.map Shop.Label\n'
    'printfn "%g %s %O %s" (Shop.Total 100L) (Shop.Label "pen") s labels.Head\n',
    "vb/vb.vbproj": PROGRAM % '<ItemGroup><ProjectReference Include="../shop/Shop.rbproj" /></ItemGroup>',
    "vb/Program.vb": "Module Program\n  Sub Main()\n    Dim s As Boule.RubyString = \"a\"\n    Shop.Add(s, \"b\")\n"
    '    System.Console.WriteLine($"{s} {Shop.Label("pen")} {Shop.Label(Nothing)}")\n  End Sub\nEnd Module\n',
    "words/words.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../split/Split.rbproj" /></ItemGroup>',
    "words/Program.cs": "System.Console.WriteLine(Split.Count(\"a 'b c'\"));",
    "split/Split.rbproj": RUBY % "",
    "split/split.rb": 'require "shellwords"\nmodule Split\n  #: (String) -> Integer\n  def self.count(x) = x.shellsplit.size\nend\n',
    "installed/installed.csproj": PROGRAM % '<ItemGroup><PackageReference Include="Tax" Version="1.0.0" /></ItemGroup>',
    "installed/Program.cs": "System.Console.WriteLine(Tax.On(40));",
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
    runs("F# uses the same project", "fs", "105 pen ab x")
    runs("and so does VB", "vb", "ab pen none")

    runs("C# passes its own types and .NET's to Ruby", "orders", "pen 2026-12-27")
    runs("and so does F#", "ordersfs", "pen 2026-12-27")
    write("model/Order.cs", FILES["model/Order.cs"].replace("Order(", "Purchase("))
    code, output = dotnet("build", "rules")
    check("a type that is gone from a C# project is an error", code != 0 and "no referenced assembly has a public type Model.Order" in output, output)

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

    # nothing reads the source, so the standard library in the package was compiled when Boule was built
    runs("a program that needs the standard library", "words", "2")
    (root / "words/bin/Debug/net11.0/rubylib/shellwords.rb").write_text("raise 'compiled again'")
    code, output = dotnet("words/bin/Debug/net11.0/words.dll")
    check("does not compile it", code == 0 and output.strip() == "2", output)

    code, output = dotnet("pack", "tax", "-o", "out")
    check("dotnet pack", code == 0, output)
    runs("a Ruby library from a package", "installed", "2")

sys.exit(failed > 0)
