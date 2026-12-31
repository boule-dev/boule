#!/usr/bin/env python3
"""Uses the packages built by eng/pack.sh like a user would: C# and F# programs, Ruby projects that use each other,
incremental builds, error positions, and a Ruby library that is itself installed from a package."""
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

REPOSITORY = pathlib.Path(__file__).resolve().parents[2]
PACKAGES = REPOSITORY / "artifacts/packages"
VERSION = re.search("<Version>(.*)</Version>", (REPOSITORY / "Directory.Build.props").read_text())[1]
NATIVE = {"linux": ["libprism.so", "librbs.so"], "osx": ["libprism.dylib", "librbs.dylib"], "win": ["prism.dll", "rbs.dll"]}
MUSL = any(pathlib.Path("/lib").glob("ld-musl-*"))  # Alpine Linux
HERE = f"{'osx' if sys.platform == 'darwin' else 'linux-musl' if MUSL else 'linux'}-{'arm64' if os.uname().machine in ('arm64', 'aarch64') else 'x64'}"
RUBY = '<Project Sdk="Boule.Sdk/0.1.0-preview.3"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>%s</Project>'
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
    "found/Found.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="found.rb" /><RubyCompile Remove="skipped/**" /></ItemGroup>',
    "found/skipped/x.rb": "def (\n",
    "found/found.rb": 'files = Dir[File.join(__dir__, "**/*.rb")].reject { it.match?(%r{rubylib/|bundled/}) || it.end_with?("/prelude.rb") }.sort_by { File.basename(it) }\n'
    'p files.map { File.basename(it) }, Dir.children("#{__dir__}/lib").grep(/a/)\np (File.read("#{__dir__}/lib/a.rb") rescue $!.class)\n'
    'files.each { require it unless it == __FILE__ }\np [(A if defined?(A)), (B if defined?(B))].compact\n',
    "found/lib/a.rb": "A = 1\n",
    "found/lib/b.rb": "B = 2\n",
    # a program in Ruby. Its gem is a directory, so nothing needs to be downloaded
    "tool/Tool.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="bin/tool" />'
    '<Content Include="texts/**;config/**;lib/twice.rb" Exclude="config/*.key;**/.env*" /><Content Include="shown/**;vendor/**" /></ItemGroup>',
    "tool/config/.env.local": "SECRET=1\n",
    "tool/config/master.key": "secret\n",
    "tool/vendor/boule.txt": "not a gem\n",
    "tool/config/settings.yml": "a: 1\n",
    "tool/shown/public.key": "not secret\n",
    "tool/Gemfile": 'source "https://rubygems.org"\ngem "dishes", path: "dishes"\n',
    "tool/Gemfile.lock": "PATH\n  remote: dishes\n  specs:\n    dishes (1.2.0)\n\nGEM\n  remote: https://rubygems.org/\n  specs:\n\n"
    "PLATFORMS\n  ruby\n\nDEPENDENCIES\n  dishes!\n\nBUNDLED WITH\n  4.0.20\n",
    "tool/dishes/dishes.gemspec": 'Gem::Specification.new do |s|\n  s.name = "dishes"\n  s.version = "1.2.0"\n  s.summary = "x"\n'
    '  s.authors = ["x"]\n  s.files = ["lib/dishes.rb", "data/soup.txt", "exe/helper"]\n'
    '  s.extensions = ["ext/extconf.rb"]\nend\n',
    "tool/dishes/data/soup.txt": "soup\n",
    "tool/dishes/exe/helper": "#!/bin/sh\necho helped\n",
    # like a compiled extension in machine code; nothing loads it
    "tool/dishes/lib/dishes_ext.so.dll": "\x7fELF",
    "tool/dishes/lib/dishes.rb": 'module Dishes\n  def self.all = [File.read(File.join(__dir__, "../data/soup.txt")).chomp]\nend\n',
    "tool/bin/tool": '#!/usr/bin/env ruby\nrequire "dishes"\nrequire_relative "../lib/greet"\nat_exit { puts "bye #{$!.inspect}" }\nlocal = 1\n'
    "case ARGV[0]\n"
    'when "facts"\n'
    "  p ARGV, __FILE__ == $0, __dir__ == File.dirname(File.expand_path($0)), TOPLEVEL_BINDING.local_variables, DATA.read, self.to_s\n"
    '  p Dishes.all, Greet.new.to_s, caller_locations(0).first.lineno\n  begin; require "nosuch"; rescue LoadError; puts $!.message; end\n'
    'when "files" then print File.read(File.join(__dir__, "../texts/note.txt")), Dir.children(File.join(__dir__, "../texts")), "\\n"\n'
    'when "twice" then 2.times { load File.join(__dir__, "../lib/twice.rb") }\n'
    # GEM_HOME has a gem that the program does not have
    'when "bundler" then require "bundler/setup"; Bundler.require; p Bundler.default_gemfile.to_s.delete_prefix(File.expand_path("..", __dir__))\n'
    'p Gem.loaded_specs["dishes"].full_gem_path.delete_prefix(File.expand_path("..", __dir__))\n'
    'when "gems" then p Gem::Specification.map(&:name).include?("other"), (begin; gem "other"; rescue LoadError; $!.class; end)\n'
    'when "exit" then exit 3\nwhen "raise" then raise "boom"\nwhen "abort" then abort "stop"\n'
    'when "thread" then Thread.new { exit 4 }.join\nwhen "deep" then def f(n) = n == 0 ? 0 : 1 + f(n - 1); p f(9_000)\n'
    'when "term" then trap("TERM") { exit 9 }; Process.kill(:TERM, $$); sleep 5\n'
    # it comes with Boule, but is not in the Gemfile
    'when "csv" then def Warning.warn(text, **) = print(text.sub(/\\A.*?\\d: /, "")); begin; require "csv"; rescue LoadError; puts $!.message; end\n'
    'when "parts" then print(*Dir[File.expand_path("../parts/*", __dir__)].sort.map { File.read(it) })\n'
    # as for the command boule, see "The size of the youngest generation" and "Large objects" in docs/architecture.md
    'when "large" then DotNet::System::GC.get_configuration_variables.each { |k, v| p v > 4_000_000 if k == "LOHThreshold"; p v == 16 << 20 if k == "GCGen0MaxBudget" }\n'
    'when "daemon" then Process.daemon(false, true); p Dir.pwd, Process.getsid == $$, Process.ppid == 1\nend\n__END__\nsome data\n',
    "tool/texts/note.txt": "a note\n",
    **{f"tool/parts/{x}": f"{x}\n" for x in ("a.dll", "b.exe", "c.pdb", "d.deps.json", "e.runtimeconfig.json")},
    "installed_gems/specifications/other-1.0.gemspec": 'Gem::Specification.new do |s|\n  s.name = "other"\n  s.version = "1.0"\nend\n',
    "installed_gems/gems/other-1.0/lib/other.rb": "",
    "tool/lib/twice.rb": "TWICE = 1\n",
    "tool/lib/greet.rb": 'class Greet\n  def to_s = "hello from #{File.basename(__FILE__)}"\nend\n',
    # eval and binding see the variables of the file
    "evals/Evals.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="evals.rb" /></ItemGroup>',
    "evals/evals.rb": '# a comment\nx = 1\nprint eval("x + 1"), __FILE__ == $0, binding.local_variables, TOPLEVEL_BINDING.local_variables, DATA.read\n__END__\n!',
    # several programs
    "many/Many.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="bin/*" Exclude="bin/*.sh" />'
    '<RubyEntry Include="lib/three.rb" Launcher="more/3" AllowDaemon="true" /></ItemGroup>',
    "many/bin/one": '#!/usr/bin/env ruby\na = 1\np [:one, __FILE__ == $0, TOPLEVEL_BINDING.local_variables, DATA.read, ARGV]\n'
    'load File.join(__dir__, "two.rb")\np TOPLEVEL_BINDING.local_variables\n__END__\n1',
    "many/bin/two.rb": "b = 1\np [:two, __FILE__ == $0, TOPLEVEL_BINDING.local_variables, DATA.read]\nbegin; Process.daemon; rescue NotImplementedError; puts $!.message; end if ARGV[0] == \"daemon\"\n__END__\n2",
    "many/bin/three.sh": "#!/bin/sh\n",
    "many/lib/three.rb": "p [:three, File.basename($0), defined?(DATA), Process.respond_to?(:daemon)]\n",
    # a program that is a gem itself, with a Gemfile that reads other files
    "own/Own.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="exe/own" /></ItemGroup>',
    "own/exe/own": 'require "bundler/setup"\nBundler.require\nBundler.require(:tools)\np Own::NAME, Plates.count, Bundler.load.dependencies.map(&:name)\n',
    "own/lib/own.rb": 'module Own\n  NAME = "own"\nend\n',
    "own/own.gemspec": 'Gem::Specification.new do |s|\n  s.name = "own"\n  s.version = "1.0"\n  s.summary = "x"\n  s.authors = ["x"]\n  s.files = ["lib/own.rb"]\nend\n',
    "own/Gemfile": 'ruby file: ".ruby-version"\ngemspec\neval_gemfile "more.rb"\n'
    'group(:test) { gem "missing" }\ngem "never", platforms: :jruby\n',
    "own/.ruby-version": "4.0.10\n",
    "own/more.rb": 'gem "plates", path: "../both/plates", group: :tools, require: ["plates"]\n',
    "own/Gemfile.lock": "PATH\n  remote: ../both/plates\n  specs:\n    plates (1.0)\n\nPATH\n  remote: .\n  specs:\n    own (1.0)\n\nGEM\n  remote: https://rubygems.org/\n  specs:\n"
    "    missing (1.0)\n    never (1.0)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  missing\n  never\n  own!\n  plates!\n",
    # C# can use a program like a library
    "both/Both.rbproj": PROGRAM.replace("Microsoft.NET.Sdk", "Boule.Sdk/0.1.0-preview.3") % '<ItemGroup><RubyEntry Include="both.rb" /><Content Include="lib/names.rb" /></ItemGroup>',
    "both/both.rb": 'require "plates"\nrequire_relative "lib/names"\nmodule Both\n  #: () -> String\n  def self.name = Names::DEFAULT + Plates.count\nend\n'
    'puts "main" if __FILE__ == $0\n',
    "both/Gemfile": 'gem "plates", path: "plates"\n',
    "both/Gemfile.lock": "PATH\n  remote: plates\n  specs:\n    plates (1.0)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  plates!\n",
    "both/plates/plates.gemspec": 'Gem::Specification.new do |s|\n  s.name = "plates"\n  s.version = "1.0"\n  s.summary = "x"\n'
    '  s.authors = ["x"]\n  s.files = ["lib/plates.rb", "count.txt"]\nend\n',
    "both/plates/count.txt": "7",
    "both/plates/lib/plates.rb": 'module Plates\n  def self.count = File.read(File.expand_path("../count.txt", __dir__))\nend\n',
    "both/lib/names.rb": 'module Names\n  DEFAULT = "none"\nend\n',
    "usesboth/usesboth.csproj": PROGRAM % '<ItemGroup><ProjectReference Include="../both/Both.rbproj" /></ItemGroup>',
    "usesboth/Program.cs": "System.Console.WriteLine(Both.Name());",
    "installed/installed.csproj": PROGRAM % '<ItemGroup><PackageReference Include="Tax" Version="1.0.0" /></ItemGroup>',
    "installed/Program.cs": "System.Console.WriteLine(Tax.On(40));",
}
failed = 0


def check(name, ok, detail=""):
    global failed
    failed += not ok
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else "\n" + detail))


text = subprocess.run(["git", "grep", "-hoE", "Boule.Sdk/[0-9][^\";> ]*", "--", ".", ":!src"], cwd=REPOSITORY, capture_output=True, text=True).stdout
check("documents, examples and tests name the version of Directory.Build.props", set(text.split()) == {"Boule.Sdk/" + VERSION}, text)

for package, directory in ("Boule", ""), ("Boule.Sdk", "tools/"):
    with zipfile.ZipFile(PACKAGES / f"{package}.{VERSION}.nupkg") as archive:
        files = archive.namelist()
        libraries = {f: archive.read(f) for f in files if f.endswith(".dylib")}
    found = sorted(re.fullmatch(directory + "runtimes/(.*)/native/(.*)", f).groups() for f in files if f.startswith(directory + "runtimes/"))
    platforms = sorted({platform for platform, _ in found})
    expected = sorted((p, f) for p in platforms for f in NATIVE[p.split("-")[0]])
    check(f"{package} has the C libraries for {', '.join(platforms)}", len(platforms) in (1, 8) and found == expected, str(found))
    # with a path of the machine that made them, two builds would differ
    if len(platforms) == 8:
        check("  those for macOS have no path in them", len(libraries) == 4 and all(b"@rpath/" + f.split("/")[-1].encode() in x for f, x in libraries.items()))
    check(f"{package} has the licences of the gems", "licenses/json/COPYING" in files and "README.md" in files)

for path in sorted(PACKAGES.glob(f"Boule*.{VERSION}.nupkg")):
    with zipfile.ZipFile(path) as archive:
        described = archive.read(next(f for f in archive.namelist() if f.endswith(".nuspec"))).decode()
        ok = "<icon>icon.png</icon>" in described and "<projectUrl>https://boule.dev/</projectUrl>" in described and "icon.png" in archive.namelist()
    check(f"{path.name} has the icon and the address of the website", ok, described)


with zipfile.ZipFile(PACKAGES / f"Boule.Templates.{VERSION}.nupkg") as archive:
    projects = [archive.read(f).decode() for f in archive.namelist() if f.endswith(".rbproj")]
check("the templates name the Boule.Sdk of their version", len(projects) == 2 and all(f'Sdk="Boule.Sdk/{VERSION}"' in x for x in projects), str(projects))


def nuget_config(boule, here=None):
    """Boule's packages must come from the directory boule, and Tax from here, also when nuget.org has the same version of them."""
    sources = {"boule": (boule, ["Boule", "Boule.*"]), "nuget.org": ("https://api.nuget.org/v3/index.json", ["*"])}
    if here:
        sources["here"] = here, ["Tax"]
    return (
        "<configuration><packageSources><clear />"
        + "".join(f'<add key="{key}" value="{value}" />' for key, (value, _) in sources.items())
        + "</packageSources><packageSourceMapping><clear />"
        + "".join(f'<packageSource key="{key}">' + "".join(f'<package pattern="{p}" />' for p in patterns) + "</packageSource>" for key, (_, patterns) in sources.items())
        + "</packageSourceMapping></configuration>"
    )


for path in PACKAGES.glob(f"Boule.Cli.*-*.{VERSION}.nupkg"):
    platform = path.name.removeprefix("Boule.Cli.").removesuffix(f".{VERSION}.nupkg")
    with zipfile.ZipFile(path) as archive:
        files = {f.removeprefix(f"tools/any/{platform}/") for f in archive.namelist()}
    found = sorted(f for f in files if re.fullmatch(r"(lib)?(prism|rbs)\.(so|dylib|dll)", f))
    check(f"the command for {platform} has its C libraries only", found == NATIVE[platform.split("-")[0]], str(found))
    check("  and the licences of .NET", {"licenses/dotnet/LICENSE.TXT", "licenses/dotnet/THIRD-PARTY-NOTICES.TXT"} <= files)
if (PACKAGES / f"Boule.Cli.{VERSION}.nupkg").exists():
    with tempfile.TemporaryDirectory(prefix="boule-command-") as root:
        root = pathlib.Path(root)
        (root / "work").mkdir()
        # the SDK wants a file from nuget.org on a Mac with arm64, for a command that it does not know the .NET version of
        (root / "work/nuget.config").write_text(nuget_config(boule=PACKAGES))
        (root / "work/tool.rb").write_text('require "json"\nputs JSON.generate([RUBY_ENGINE_VERSION, ARGV])\n')
        # nothing of this user's, and no .NET, which the command brings itself
        env = {**os.environ, "HOME": str(root), "NUGET_PACKAGES": str(root / "nuget"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_UI_LANGUAGE": "en"}
        without = {k: v for k, v in env.items() if not k.startswith("DOTNET_ROOT")}

        def run(*command, env=without):
            r = subprocess.run(command, cwd=root / "work", env=env, capture_output=True, text=True)
            return r.stdout + r.stderr

        output = run("dotnet", "tool", "install", "Boule.Cli", "--version", VERSION, "--tool-path", str(root / "bin"), env=env)
        boule = str(root / "bin/boule")
        check("the command is installed", "was successfully installed" in output, output)
        output = run(boule, "tool.rb", "a")
        check("  and runs a program", output == f'["{VERSION}",["a"]]\n', output)
        output = run(boule, "gem", "--version") + run(boule, "bundle", "--version")
        check("  and gem and bundle", len(re.findall(r"\d+\.\d+\.\d+", output)) == 2, output)
        (root / "work/main.rb").write_text("puts 1 + 1\n")
        output = run(boule, "build", "main.rb", "-o", "main.dll") + run(boule, "main.dll")
        check("  and builds one", output.endswith("2\n"), output)

        # an update deletes the directory of the version before
        (root / "work/hey.gemspec").write_text('Gem::Specification.new { |s| s.name = "hey"; s.version = "1"; s.summary = "x"; s.authors = ["x"]; s.files = ["exe/hey"]; s.bindir = "exe"; s.executables = ["hey"] }')
        (root / "work/exe").mkdir()
        (root / "work/exe/hey").write_text("#!/usr/bin/env ruby\nputs RUBY_ENGINE, ARGV\n")
        output = run(boule, "gem", "build", "hey.gemspec") + run(boule, "gem", "install", "--local", "hey-1.gem", "--install-dir", str(root / "gems"))
        newer = VERSION + "9"
        (root / "newer").mkdir()
        for package in "Boule.Cli", f"Boule.Cli.{HERE}":
            with zipfile.ZipFile(PACKAGES / f"{package}.{VERSION}.nupkg") as old, zipfile.ZipFile(root / f"newer/{package}.{newer}.nupkg", "w") as new:
                for file in old.infolist():
                    data = old.read(file)
                    new.writestr(file, data.replace(VERSION.encode(), newer.encode()) if file.filename.endswith((".nuspec", "DotnetToolSettings.xml")) else data)
        (root / "work/nuget.config").write_text(nuget_config(boule=root / "newer"))
        output += run("dotnet", "tool", "update", "Boule.Cli", "--version", newer, "--tool-path", str(root / "bin"), env=env)
        env["GEM_HOME"] = without["GEM_HOME"] = str(root / "gems")
        started = run(str(root / "gems/bin/hey"), "a")
        check("  and programs of gems work after an update", "was successfully updated" in output and started == "boule\na\n", output + started)
else:
    print("skip the command: eng/pack-command.sh makes its package")

with tempfile.TemporaryDirectory(prefix="boule-packages-") as root:
    root = pathlib.Path(root)
    # its own package cache, as the version number does not change from build to build
    env = {**os.environ, "NUGET_PACKAGES": str(root / "nuget"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_UI_LANGUAGE": "en"}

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
        nuget_config(boule=PACKAGES, here=root / "out"),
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

    native = ["publish", "words", "--use-current-runtime", "-p:PublishReadyToRun=true"]
    # crossgen2 is already there if Boule itself was built on this machine. Otherwise it is downloaded
    installed = pathlib.Path(os.environ.get("NUGET_PACKAGES") or pathlib.Path.home() / ".nuget/packages")
    if installed.is_dir():
        native.append(f"-p:RestoreAdditionalProjectFallbackFolders={installed}")
    il = {f: (root / "words/bin/Debug/net11.0" / f).stat().st_size for f in ("boule.prelude.dll", "boule.rubylib.dll")}
    for option, expected in ("true", [True, True]), ("false", [True, False]):
        code, output = dotnet(*native, "-o", "words/" + option, "-p:PublishReadyToRunRubyLibrary=" + option)
        grown = [(root / "words" / option / f).stat().st_size > 2 * size for f, size in il.items()] if code == 0 else None
        r = subprocess.run(["dotnet", root / "words" / option / "words.dll"], env=env, capture_output=True, text=True)
        check(f"native code, for the standard library: {option}", grown == expected and r.stdout + r.stderr == "2\n", output + r.stdout + r.stderr)

    (root / "tool/dishes/exe/helper").chmod(0o755)
    code, output = dotnet("build", "tool")
    check("a program in Ruby with a gem", code == 0, output)
    check("  says which files may be secrets", "the program comes with files that may be secrets: shown/public.key. Exclude" in output, output)
    check("  and that a gem has machine code", re.search(r"boule : machine code for \S+ is in the C extensions of dishes-1.2.0", output) and "warning" not in output.split("Build succeeded")[0], output)
    made = root / "tool/bin/Debug/net11.0"
    program = made / "bin/tool"

    def files(directory):
        return sorted(f.relative_to(made).as_posix() for d in directory.split() for f in (made / d).rglob("*") if f.is_file())

    data = ["config/settings.yml", "lib/twice.rb", "shown/public.key", "texts/note.txt"]
    check("  its data files", files("config lib shown texts") == data and (made / "lib/twice.rb").read_text() == "TWICE = 1\n", str(files("config lib shown texts")))
    gem = "vendor/boule/gems/gems/dishes-1.2.0/"
    gems = ["vendor/boule/gems/bundle", gem + "data/soup.txt", gem + "exe/helper", gem + "lib/dishes.rb", gem + "lib/dishes_ext.so.dll", "vendor/boule/gems/specifications/dishes-1.2.0.gemspec"]
    check("  its gems", files("vendor") == ["vendor/boule.txt", *gems], str(files("vendor")))
    check("  and not all that come with Boule", not (made / "bundled").exists() and not (made / "boule.bundled.dll").exists() and (made / "rubylib").exists())
    helper = made / gem / "exe/helper"
    check("  a program in a gem can be started", os.name == "nt" or subprocess.run([helper], capture_output=True, text=True).stdout == "helped\n")

    def ends(argument, status, out, err=""):
        # from another directory, as the program must find its files anyway
        r = subprocess.run([program, argument], cwd="/", env={**env, "GEM_HOME": str(root / "installed_gems")}, capture_output=True, text=True)
        ok = r.returncode == status and r.stdout == out and (err in r.stderr if err else r.stderr == "")
        check(f"  and how it ends: {argument}", ok, f"{r.returncode}\n{r.stdout}{r.stderr}")

    ends(
        "facts",
        0,
        '["facts"]\ntrue\ntrue\n[:local]\n"some data\\n"\n"main"\n["soup"]\n"hello from greet.rb"\n9\ncannot load such file -- nosuch\nbye nil\n',
    )
    ends("files", 0, 'a note\n["note.txt"]\nbye nil\n')
    places = root / "tool/bin/Debug/net11.0/lib/twice.rb"
    ends("twice", 0, "bye nil\n", f"{places}:1: warning: previous definition of TWICE was here")
    ends("bundler", 0, '"/Gemfile"\n"/vendor/boule/gems/gems/dishes-1.2.0"\nbye nil\n')
    ends("gems", 0, "false\nGem::MissingSpecError\nbye nil\n")
    ends("exit", 3, "bye #<SystemExit: exit>\n")
    ends("raise", 1, "bye #<RuntimeError: boom>\n", "/tool/bin/Debug/net11.0/bin/tool:17:in '<main>': boom (RuntimeError)")
    ends("abort", 1, "bye #<SystemExit: stop>\n", "stop\n")
    ends("thread", 4, "bye #<SystemExit: exit>\n")
    ends("deep", 0, "9000\nbye nil\n")
    ends("large", 0, "true\ntrue\nbye nil\n")
    if os.name != "nt":
        ends("term", 9, "bye #<SystemExit: exit>\n")
    # the same program without the .NET SDK
    dist = PACKAGES.parent / "dist" / ("boule.exe" if os.name == "nt" else "boule")
    if dist.exists():
        r = subprocess.run([dist, "build", "tool/Tool.rbproj", "-o", root / "standalone"], cwd=root, env=env, capture_output=True, text=True)
        built = {f.relative_to(root / "standalone").as_posix(): f.read_bytes() for f in (root / "standalone").rglob("*") if f.is_file()}
        other = {f: built[f] for f in built if not f.startswith("vendor/boule/") or f.startswith("vendor/boule/gems/")}
        want = {f: (made / f).read_bytes() for f in [*files("config lib shown texts vendor"), "Gemfile", "Gemfile.lock"]}
        launcher = program.relative_to(made).as_posix()
        check("  boule build makes the same data files, gems and launchers", r.returncode == 0 and other.pop(launcher, None) and other == want, f"{r.stdout}{r.stderr}{sorted(other.keys() ^ want.keys())}")
        r = subprocess.run([root / "standalone" / launcher, "files"], cwd="/", env=env, capture_output=True, text=True)
        check("  and it runs", r.stdout + r.stderr == 'a note\n["note.txt"]\nbye nil\n', r.stdout + r.stderr)
    else:
        print("skip boule build: artifacts/dist is missing, see README.md")
    # and as a single file, which is copied to another place under another name
    alone = ["--use-current-runtime", "--self-contained", "false", "-p:PublishSingleFile=true", "-p:PublishReadyToRun=false"]
    write("tool/Tool.rbproj", FILES["tool/Tool.rbproj"].replace('"bin/tool" />', '"bin/tool" Launcher="tool" AllowDaemon="true" />').replace('"shown/**;vendor/**"', '"shown/**;vendor/**" ExcludeFromSingleFile="true"')
        .replace("</Project>", '<ItemGroup><Content Include="parts/**" CopyToOutputDirectory="PreserveNewest" /></ItemGroup></Project>'))
    code, output = dotnet("publish", "tool", "-o", "alone", *alone)
    left = sorted(f.relative_to(root / "alone").as_posix() for f in (root / "alone").rglob("*") if f.is_file())
    one = "tool.exe" if os.name == "nt" else "tool"
    check("  as a single file, without what is to stay outside", code == 0 and left == ["shown/public.key", one, "vendor/boule.txt"], f"{output}{left}")
    if code == 0:
        (root / "elsewhere").mkdir()
        # it writes nothing, so it needs neither a home directory nor one for temporary files
        nowhere = {**env, "HOME": "/nonexistent", "TMPDIR": "/nonexistent", "GEM_HOME": str(root / "installed_gems")}
        program = shutil.copy(root / "alone" / one, root / "elsewhere" / one.replace("tool", "renamed"))
        # Boule takes its own libraries, not these
        for library in ("libprism.so", "librbs.so", "libprism.dylib", "librbs.dylib", "prism.dll", "rbs.dll"):
            write(f"elsewhere/{library}", "not a library")
        for argument, out in [
            ("files", 'a note\n["note.txt"]\nbye nil\n'),
            ("facts", '["facts"]\ntrue\ntrue\n[:local]\n"some data\\n"\n"main"\n["soup"]\n"hello from greet.rb"\n9\ncannot load such file -- nosuch\nbye nil\n'),
            ("bundler", '"/Gemfile"\n"/vendor/boule/gems/gems/dishes-1.2.0"\nbye nil\n'),
            ("gems", "false\nGem::MissingSpecError\nbye nil\n"),
            ("csv", "warning: csv used to be loaded from the standard library, but is not part of the default gems since Ruby 3.4.0.\n"
                "You can add csv to your Gemfile or gemspec to fix this error.\nThen build the program again.\ncannot load such file -- csv\nbye nil\n"),
            ("large", "true\ntrue\nbye nil\n"),
            ("parts", "a.dll\nb.exe\nc.pdb\nd.deps.json\ne.runtimeconfig.json\nbye nil\n"),
            *([("daemon", '"/"\ntrue\ntrue\nbye nil\n')] if os.name != "nt" else []),
        ]:
            r = subprocess.run([program, argument], cwd="/", env=nowhere, capture_output=True, text=True)
            check(f"    {argument}", r.stdout + r.stderr == out, r.stdout + r.stderr)
        write("elsewhere/texts/note.txt", "another note\n")
        (root / "elsewhere/bin").mkdir()  # or the system would not find bin/../texts
        r = subprocess.run([program, "files"], cwd="/", env=nowhere, capture_output=True, text=True)
        check("    a file on the disk comes first", r.stdout + r.stderr == 'another note\n["note.txt"]\nbye nil\n', r.stdout + r.stderr)
    write("tool/Tool.rbproj", FILES["tool/Tool.rbproj"])
    # a C# program finds the C extension that comes with Boule next to it
    write("types/types.csproj", PROGRAM % '<ItemGroup><PackageReference Include="Boule" Version="0.1.0-preview.3" /></ItemGroup>')
    write("types/Program.cs", """System.Console.WriteLine(Boule.RubyEngine.Shared.Eval("require 'rbs'; RBS::Parser.parse_type('Array[Integer]').to_s"));""")
    code, output = dotnet("publish", "types", "-o", "types-alone", *alone)
    check("  a single file of a C# program", code == 0, output)
    if code == 0:
        r = subprocess.run([root / "types-alone" / ("types.exe" if os.name == "nt" else "types")], cwd="/", env=nowhere, capture_output=True, text=True)
        check("    has a gem with a C extension", r.stdout + r.stderr == "Array[Integer]\n", r.stdout + r.stderr)
    # without a Gemfile the gems that come with Boule are inside, too, also one with a C extension
    write("whole/Whole.rbproj", FILES["tool/Tool.rbproj"].split("<ItemGroup>")[0] + '<ItemGroup><RubyEntry Include="types.rb" /></ItemGroup></Project>')
    # programs that `boule build` and `dotnet publish` have written into the project are left out, but not the user's files there
    wrong = ["a/vendor/boule/rubylib/x.rb", "a/vendor/boule/gems/gems/x-1/lib/x.rb", "a/vendor/boule/prelude.rb", "a/data/x.rb", "b/rubylib/x.rb", "b/prelude.rb", "b/vendor/boule/gems/gems/x-1/lib/x.rb"]
    write("whole/Whole.rbproj", (root / "whole/Whole.rbproj").read_text().replace('<RubyEntry Include="types.rb" />', '<RubyEntry Include="types.rb" /><RubyCompile Include="b/rubylib/named.rb" />'))
    for file in wrong:
        write(f"whole/{file}", "def (\n")
    for file, text in {"a/vendor/boule/files.txt": "a\ndata/x.rb\n", "a/vendor/boule/boule.rubylib.dll": "", "b/boule.rubylib.dll": "", "a/mine.rb": "", "b/mine.rb": "", "c/rubylib/mine.rb": "", "b/rubylib/named.rb": ""}.items():
        write(f"whole/{file}", text)
    write("whole/types.rb", 'require_relative "a/mine"\nrequire_relative "b/mine"\nrequire_relative "c/rubylib/mine"\nrequire_relative "b/rubylib/named"\nrequire "rbs"\nputs RBS::Parser.parse_type("Array[Integer]")\n')
    code, output = dotnet("publish", "whole", "-o", "whole-alone", *alone)
    check("  a single file with Boule's own gems", code == 0, output)
    if code == 0:
        program = shutil.copy(root / "whole-alone" / ("types.exe" if os.name == "nt" else "types"), root / "elsewhere")
        r = subprocess.run([program], cwd="/", env=nowhere, capture_output=True, text=True)
        check("    and it runs", r.stdout + r.stderr == "Array[Integer]\n", r.stdout + r.stderr)
    dotnet("restore", "tool")
    shutil.rmtree(root / "tool/dishes/data")
    write("tool/dishes/dishes.gemspec", FILES["tool/dishes/dishes.gemspec"].replace(', "data/soup.txt"', ''))
    code, output = dotnet("build", "tool", "--no-restore", "--no-incremental")
    check("  what is gone from a gem", code == 0 and files("vendor") == ["vendor/boule.txt", *(g for g in gems if "soup" not in g)], output)
    (root / "tool/dishes/exe/helper").chmod(0o644)
    code, output = dotnet("build", "tool", "--no-restore", "--no-incremental")
    check("  and not when that was only taken away", code == 0 and (os.name == "nt" or not helper.stat().st_mode & 0o111), output)
    for launcher in "texts", "shown/public.key":
        write("tool/Tool.rbproj", FILES["tool/Tool.rbproj"].replace('"bin/tool" />', f'"bin/tool" Launcher="{launcher}" />'))
        code, output = dotnet("build", "tool", "--no-restore")
        check(f"  a launcher where {launcher} is", code != 0 and f"The launcher {launcher} of bin/tool would be where the program has a data file" in output, output)

    runs("the first of several programs", "many", '[:one, true, [:a], "1", []]\n[:two, false, [:a], ""]\n[:a]')
    many = root / "many/bin/Debug/net11.0"
    for launcher, expected in [
        ("bin/one", '[:one, true, [:a], "1", ["x"]]\n[:two, false, [:a], ""]\n[:a]\n'),
        ("bin/two", '[:two, true, [:b], "2"]\n'),
        ("more/3", f'[:three, "three.rb", nil, {str(os.name != "nt").lower()}]\n'),
    ]:
        r = subprocess.run([many / launcher, "x"], cwd="/", env=env, capture_output=True, text=True)
        check(f"  its launcher {launcher}", r.stdout + r.stderr == expected, r.stdout + r.stderr)
    if os.name != "nt":
        r = subprocess.run([many / "bin/two", "daemon"], env=env, capture_output=True, text=True)
        check("  says how to allow a daemon", r.stdout.endswith('Allow it in the project: <RubyEntry Include="..." AllowDaemon="true" />\n'), r.stdout + r.stderr)
    end = ".exe" if os.name == "nt" else ""
    renamed = shutil.copy(many / ("bin/one" + end), many / ("bin/renamed" + end))
    r = subprocess.run([renamed], env=env, capture_output=True, text=True)
    check("  a renamed launcher runs nothing", (r.returncode, r.stdout) == (1, "") and "bin/renamed: this launcher was renamed" in r.stderr, r.stdout + r.stderr)
    code, output = dotnet(str(many / "Many.dll"))
    check("  dotnet Many.dll runs the first", code == 0 and output.startswith("[:one, true"), output)
    check("  and no other", not list(many.glob("Many")) + list(many.glob("Many.exe")) + list(many.glob("bin/three*")))
    for entry, expected in [("bin/two.rb", "[:two, true"), ("./bin/two.rb", "[:two, true"), ("more/3", "[:three"), ("bin/four", "bin/four is no RubyEntry of the project. There is bin/one, bin/two.rb, lib/three.rb")]:
        code, output = dotnet("run", "--no-build", "--project", "many", "-p:RubyEntry=" + entry)
        check(f"  dotnet run -p:RubyEntry={entry}", expected in output, output)
    code, output = dotnet("publish", "many", "--no-restore", "-o", "many/out")
    check("  published", code == 0 and all((root / "many/out" / x).exists() for x in ("bin/one", "bin/two", "more/3")) or os.name == "nt", output)
    code, output = dotnet("publish", "many", "-o", "many/alone", *alone)
    check("  but not as a single file", code != 0 and "A program in a single file can only have one RubyEntry, not bin/one, bin/two.rb, lib/three.rb" in output, output)
    dotnet("restore", "many")
    write("many/Many.rbproj", FILES["many/Many.rbproj"].replace(' Exclude="bin/*.sh"', ""))
    code, output = dotnet("build", "many", "--no-restore")
    check("  a shell script is none", code != 0 and "three.sh(1,1): error BOULE0001: this is not a Ruby program. Leave it out" in output, output)

    runs("a program that is a gem, with a Gemfile that reads files", "own", '"own"\n"7"\n["own", "plates"]')
    write("both/plates/count.txt", "8")
    runs("a changed file of a gem", "own", '"own"\n"8"\n["own", "plates"]')
    write("both/plates/count.txt", "7")
    write("own/exe/own", 'require "bundler/setup"\np defined?(Plates)\n')
    write("own/Own.rbproj", FILES["own/Own.rbproj"].replace("</ItemGroup>", '<Content Include="Gemfile*" /></ItemGroup>'))
    code, output = dotnet("publish", "own", "--no-restore", "-o", "own/out")
    check("a Gemfile that is Content, too", code == 0 and (root / "own/out/Gemfile").exists(), output)
    write("own/Own.rbproj", (root / "own/Own.rbproj").read_text().replace("<OutputType>", "<PackGems>false</PackGems><OutputType>"))
    code, output = dotnet("build", "own", "--no-restore", "--no-incremental")
    r = subprocess.run([root / "own/bin/Debug/net11.0/exe/own"], cwd="/", env=env, capture_output=True, text=True)
    check("  and only a data file without PackGems", r.stdout + r.stderr == "nil\n", output + r.stdout + r.stderr)
    runs("a program that uses eval", "evals", "2true[:x][:x]!")
    runs("C# calls methods of a program, whose main part does not run", "usesboth", "none7")
    runs("which it does otherwise", "both", "main")
    names = root / "both/bin/Debug/net11.0/lib/names.rb"
    check("  a Ruby file on the disk, too", names.read_text() == FILES["both/lib/names.rb"])
    code, output = dotnet("build", "both", "--no-restore", "-p:EmbedRubySource=false")
    check("  which is empty without the source", code == 0 and names.read_text() == "", output)
    code, output = dotnet("build", "both", "--no-restore")
    check("  and back", code == 0 and names.read_text() == FILES["both/lib/names.rb"], output)

    found = '["a.rb", "b.rb", "found.rb"]\n["a.rb"]\n"A = 1\\n"\n[1, 2]'
    runs("a program that looks for its Ruby files", "found", found)
    code, output = dotnet("publish", "found", "--no-restore", "-o", "found/out", "-p:EmbedRubySource=false")
    r = subprocess.run([root / "found/out/found"], cwd="/", env=env, capture_output=True, text=True)
    check("  without the source", r.stdout + r.stderr == found.replace('"A = 1\\n"', "Errno::EACCES") + "\n" and not list((root / "found/out/lib").iterdir()), output + r.stdout + r.stderr)
    write("found/out/lib/a.rb", "on the disk")
    r = subprocess.run([root / "found/out/found"], cwd="/", env=env, capture_output=True, text=True)
    check("  with a file on the disk, which require does not use", r.stdout + r.stderr == found.replace("A = 1\\n", "on the disk") + "\n", r.stdout + r.stderr)
    write("found/Found.rbproj", FILES["found/Found.rbproj"].replace("<OutputType>", "<ListPackedFiles>false</ListPackedFiles><OutputType>"))
    runs("  and with ListPackedFiles=false", "found", "[]\n[]\nErrno::ENOENT\n[]")

    for name, change, message in [
        ("without an entry", ('Include="both.rb"', 'Remove="both.rb"'), "Which file does the program start with?"),
        ("with two launchers of one name", ('"both.rb" />', '"both.rb" /><RubyEntry Include="lib/names.rb" Launcher="both" />'), "the launcher both of lib/names.rb is already that of both.rb"),
        ("that is not there", ('"both.rb"', '"bin/both"'), "there is no such file; RubyEntry in the project"),
        ("that is a library", ("<OutputType>Exe</OutputType>", ""), "A library has no RubyEntry"),
    ]:
        write("both/Both.rbproj", FILES["both/Both.rbproj"].replace(*change))
        code, output = dotnet("build", "both", "--no-restore")
        check(f"a program {name} is an error", code != 0 and message in output, output)

    # `dotnet new`, with templates of its own instead of this user's. packages_smoke.py builds and runs such projects
    new = "new", "--debug:custom-hive", str(root / "templates")
    code, output = dotnet(*new, "install", f"Boule.Templates@{VERSION}")
    check("the templates are installed", code == 0 and "boule-classlib" in output and "boule-console" in output, output)
    # the name of the project becomes that of a Ruby file and a module
    for name, file, module in [
        ("Prices", "prices", "Prices"), ("MyPrices", "my_prices", "MyPrices"), ("my-prices", "my_prices", "MyPrices"), ("Shop.My prices", "shop_my_prices", "ShopMyPrices"),
        ("3d", "3_d", "Lib3D"), ("價格", "價格", "Lib價格"),
    ]:
        code, output = dotnet(*new, "boule-classlib", "--no-restore", "-n", name, "-o", "new/" + name)
        made = {f.name: f.read_text() for f in (root / "new" / name).iterdir()} if code == 0 else {}
        check(f"  a library {name}", made.keys() == {name + ".rbproj", file + ".rb"} and f"module {module}\n" in made[file + ".rb"] and f"{module}.Greet" in made[file + ".rb"], f"{output}{made}")
    code, output = dotnet("build", "new/價格")
    check("  builds with such a name", code == 0 and "0 Warning(s)" in output, output)
    # packages_smoke.py cannot test this, as Windows has no < in file names
    code, output = dotnet(*new, "boule-console", "--no-restore", "-n", "Tom & <Jerry>", "-o", "new/program")
    code, output = dotnet("run", "--project", "new/program")
    check("  a program with a name that XML has to escape", code == 0 and output.strip() == "Hello, World!" and (root / "new/program/bin/Debug/net11.0/Tom & <Jerry>").exists(), output)

    code, output = dotnet("pack", "tax", "-o", "out")
    check("dotnet pack", code == 0, output)
    runs("a Ruby library from a package", "installed", "2")

sys.exit(failed > 0)
