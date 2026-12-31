#!/usr/bin/env python3
"""A small test of the packages in artifacts/packages that runs on every system, also on Windows, where packages.py does not:
the command is installed, runs programs and installs gems, C# uses Ruby through the packages Boule and Boule.Sdk, and `dotnet new` makes projects."""
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

REPOSITORY = pathlib.Path(__file__).resolve().parents[2]
PACKAGES = REPOSITORY / "artifacts/packages"
VERSION = re.search("<Version>(.*)</Version>", (REPOSITORY / "Directory.Build.props").read_text())[1]
FILES = {
    "tool.rb": 'require "json"\nputs JSON.generate([RUBY_ENGINE_VERSION, ARGV])\n',
    "std.rb": 'require "digest"\nrequire "yaml"\nrequire "zlib"\nrequire "tmpdir"\nrequire "open3"\n'
    'Dir.mktmpdir { |d| File.write("#{d}/ä.txt", "a\\nb\\n"); p File.readlines("#{d}/ä.txt", chomp: true, encoding: "utf-8") }\n'
    'p Digest::SHA256.hexdigest("a")[0, 8], YAML.load("a: [1, 2]"), Zlib.inflate(Zlib.deflate("text"))\n'
    'p Open3.capture2e("dotnet", "--version")[1].success?, 4.times.map { |i| Thread.new { i * i } }.sum(&:value)\n',
    "rbs.rb": 'require "rbs"\nm = RBS::Parser.parse_method_type("(Integer) -> String")\np m.type.required_positionals.map { it.type.to_s }\n',
    "types.rb": "def twice(x) = x * 2\ntwice(4)\n",
    "stop.rb": "a = 1\np a\n",
    "end.rb": 'at_exit { puts "bye" }\ntrap("INT") { }\np `echo hi`.strip, Signal.list["INT"], system(RbConfig.ruby, "-e", "exit 3"), $?.exitstatus\nabort "gone"\n',
    # a server far away does not answer at once, and nobody listens at the port of one that is closed
    "net.rb": 'require "socket"\nserver = TCPServer.new("127.0.0.1", 0)\nport = server.addr[1]\nTCPSocket.open("127.0.0.1", port) { |s| s.setsockopt(:TCP, :NODELAY, 1) }\n'
    'server.close\nbegin\n  TCPSocket.new("127.0.0.1", port)\n  puts "connected"\nrescue Errno::ECONNREFUSED\n  puts "refused"\nend\n',
    "gem/hey.gemspec": 'Gem::Specification.new { |s| s.name = "hey"; s.version = "1"; s.summary = "x"; s.authors = ["x"]; s.files = ["lib/hey.rb"] }\n',
    "gem/lib/hey.rb": 'HEY = "hey"\n',
    "greeter/Greeter.rbproj": f'<Project Sdk="Boule.Sdk/{VERSION}"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>',
    "greeter/greeter.rb": 'module Greeter\n  #: (String) -> String\n  def self.greet(name) = "Hello, #{name}"\nend\n',
    "app/app.csproj": '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>'
    f'<ItemGroup><PackageReference Include="Boule" Version="{VERSION}" /><ProjectReference Include="../greeter/Greeter.rbproj" /></ItemGroup></Project>',
    "app/Program.cs": 'System.Console.WriteLine($"{Greeter.Greet("Ada")} {Boule.RubyEngine.Shared.Eval<long>("(1..10).sum")}");\n',
    # Boule's packages must come from the directory, also when nuget.org has the same version
    "nuget.config": f'<configuration><packageSources><clear /><add key="boule" value="{PACKAGES}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>'
    '<packageSourceMapping><clear /><packageSource key="boule"><package pattern="Boule" /><package pattern="Boule.*" /></packageSource>'
    '<packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping></configuration>',
}
failed = 0

with tempfile.TemporaryDirectory(prefix="boule-smoke-", ignore_cleanup_errors=True) as root:
    root = pathlib.Path(root).resolve()
    for path, text in FILES.items():
        (root / path).parent.mkdir(parents=True, exist_ok=True)
        (root / path).write_text(text, encoding="utf8")
    # Not the packages of an earlier build with this version, and no gems of this user. rdbg would start $RUBY, and on Windows Reline only reads from a
    # console, so with input from a pipe rdbg waits forever, in CRuby, too
    env = {**{k: v for k, v in os.environ.items() if k != "RUBY"}, "NUGET_PACKAGES": str(root / "nuget"), "GEM_HOME": str(root / "gems"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_UI_LANGUAGE": "en", "RUBY_DEBUG_NO_RELINE": "1"}

    def check(name, expected, *command, within=".", status=0, input=None):
        """The output has to be `expected`, or to match it if that is a pattern."""
        global failed
        # files, because after the end of a program that hangs, those that it started could keep a pipe open
        with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
            p = subprocess.Popen([str(c) for c in command], cwd=root / within, env=env, stdin=None if input is None else subprocess.PIPE, stdout=out, stderr=err)
            try:
                p.communicate(input and input.encode(), timeout=180)
                ended = f"exit code {p.returncode}"
            except subprocess.TimeoutExpired:
                ended = "still running after 180 seconds"
                if os.name == "nt":
                    subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], capture_output=True)
                p.kill()
                p.wait()
            output = ""
            for file in out, err:
                file.seek(0)
                output += file.read().decode("utf8", "replace").replace("\r\n", "\n")
        ok = ended == f"exit code {status}" and (expected.search(output) if isinstance(expected, re.Pattern) else output == expected)
        failed += not ok
        print(("ok   " if ok else "FAIL ") + name + ("" if ok else f"\n{ended}\n{output}"), flush=True)

    check("the command is installed", re.compile("was successfully installed"), "dotnet", "tool", "install", "Boule.Cli", "--version", VERSION, "--tool-path", root / "bin")
    boule = shutil.which("boule", path=str(root / "bin"))  # boule.exe or boule.cmd on Windows
    if boule:
        check("  runs a program", f'["{VERSION}",["a b","c"]]\n', boule, "tool.rb", "a b", "c")
        check("  the standard library, files and processes", '["a", "b"]\n"ca978112"\n{"a" => [1, 2]}\n"text"\ntrue\n14\n', boule, "std.rb")
        check("  other programs, signals and how it ends", '"hi"\n2\nfalse\n3\nbye\ngone\n', boule, "end.rb", status=1)
        check("  connections", "refused\n", boule, "net.rb")
        check("  installs a gem from rubygems.org", re.compile("1 gem installed"), boule, "gem", "install", "rainbow", "--version", "3.1.1", "--no-document")
        check("  and uses it", '"\\e[31mred\\e[0m"\n', boule, "-r", "rainbow", "-e", 'Rainbow.enabled = true; p Rainbow("red").red')
        check("  the gems that come along", '[["1", "2"]]\n3\n', boule, "-e", 'require "csv"; require "matrix"; p CSV.parse("1,2"), Matrix[[3]].det')
        check("  one with a C extension", '["Integer"]\n', boule, "rbs.rb")
        check("  and the types it has", re.compile(r"accessibility: public"), boule, "-S", "rbs", "method", "String", "upcase")
        check("  typeprof", re.compile(r"def twice: \(Integer\) -> Integer"), boule, "-S", "typeprof", "types.rb")
        check("  irb", re.compile(r"^6\n", re.M), boule, "irb", "-f", input="p 2 * 3\n")
        check("  the debugger", re.compile(r"=>\s+2\| p a.*^a = 1$", re.M | re.S), boule, "-S", "rdbg", "--no-color", "stop.rb", input="n\ninfo\nc\n")
        check("  makes a gem", re.compile("Successfully built RubyGem"), boule, "gem", "build", "hey.gemspec", within="gem")
        check("  installs it", re.compile("1 gem installed"), boule, "gem", "install", "--local", "hey-1.gem", within="gem")
        check("  and finds it", "hey\n", boule, "-r", "hey", "-e", "puts HEY")
        check("  has Bundler", re.compile(r"\d+\.\d+\.\d+"), boule, "bundle", "--version")
        check("  finds the way to a root", "ok\n", boule, REPOSITORY / "test/library/cross_signed.rb")
        check("  is a TLS server, with a client that shows who it is", "ok\n", boule, REPOSITORY / "test/library/tls_server.rb")
        if os.name == "nt":
            check("  changes files in place", "ok\n", boule, REPOSITORY / "test/library/windows_in_place.rb")
            check("  uses what belongs to Windows", "ok\n", boule, REPOSITORY / "test/library/windows_files.rb")
        if os.name == "nt" and os.environ.get("GITHUB_ACTIONS"):
            check("  trusts what Windows trusts", re.compile(r"\A(ok .*\n)+\Z"), boule, REPOSITORY / "test/library/windows_certificates.rb")
        check("  compiles to a DLL", "", boule, "build", "tool.rb", "-o", "tool.dll")
        check("  and runs it", f'["{VERSION}",[]]\n', boule, "tool.dll")
    else:
        failed += 1
        print("FAIL there is no boule in", [f.name for f in (root / "bin").glob("*")])
    check("C# uses a Ruby project and RubyEngine", "Hello, Ada 55\n", "dotnet", "run", "--project", "app")

    # the templates of this user stay as they are
    new = "dotnet", "new", "--debug:custom-hive", root / "templates"
    check("dotnet new has the templates", re.compile("boule-classlib.*boule-console", re.S), *new, "install", f"Boule.Templates@{VERSION}")
    check("  a program", re.compile("Restore succeeded"), *new, "boule-console", "-o", "my-tool")
    check("  runs", "Hello, World!\n", "dotnet", "run", "--project", "my-tool")
    check("  with an argument", "Hello, Ada!\n", "dotnet", "run", "--no-build", "--project", "my-tool", "--", "Ada")
    launcher = root / "my-tool/bin/Debug/net11.0" / ("my-tool.exe" if os.name == "nt" else "my-tool")
    if launcher.exists():
        check("  and has the name of the project", "Hello, Ada!\n", launcher, "Ada")
    else:
        failed += 1
        print("FAIL there is no", launcher)
    check("  a library", re.compile("Restore succeeded"), *new, "boule-classlib", "-o", "my-names")
    check("  and a C# program", re.compile("Restore succeeded"), *new, "console", "-o", "user")
    check("  that references it", re.compile("added to the project"), "dotnet", "add", "user", "reference", "my-names")
    (root / "user/Program.cs").write_text('Console.WriteLine(MyNames.Greet("Ada"));\n')
    check("  and uses it", "Hello, Ada!\n", "dotnet", "run", "--project", "user")
    check("  in a solution", re.compile("created successfully"), *new, "sln", "-n", "all")
    check("  with both", re.compile("my-names.rbproj` added to the solution"), "dotnet", "sln", "add", "user", "my-names")
    check("  which builds", re.compile("Build succeeded"), "dotnet", "build")

sys.exit(1 if failed else 0)
