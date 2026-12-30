#!/usr/bin/env python3
"""Builds programs with `boule build` from a .rbproj, runs them, and checks what it says about projects that it cannot build.
It needs a Boule that brings its own .NET: artifacts/dist, see README.md, or that of BOULE_DIST.

usage: build.py
"""
import os, pathlib, shutil, subprocess, sys, tempfile
ROOT = pathlib.Path(__file__).resolve().parents[2]
EXE = ".exe" if os.name == "nt" else ""
BOULE = pathlib.Path(os.environ.get("BOULE_DIST", ROOT / "artifacts/dist")).resolve() / f"boule{EXE}"
# neither the .NET SDK nor Ruby may be needed
ENV = {k: v for k, v in os.environ.items() if not k.startswith(("DOTNET", "RUBY", "GEM", "BUNDLE", "MSBUILD"))} | {"BOULE_CACHE": "off", "LC_ALL": "C.UTF-8"}
if os.name != "nt":
    ENV["PATH"] = "/usr/bin:/bin"
failed = 0


def check(name, good, *details):
    global failed
    failed += not good
    print("ok  " if good else "FAIL", name, *([] if good else details), sep=" " if good else "\n", flush=True)


def run(*command, cwd, **env):
    done = subprocess.run([str(c) for c in command], cwd=cwd, env=ENV | env, capture_output=True, encoding="utf8", timeout=300, stdin=subprocess.DEVNULL)
    return done.returncode, done.stdout, done.stderr


def write(directory, files):
    for name, text in files.items():
        path = directory / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf8", newline="\n")
    return directory


HEAD = '<Project Sdk="Boule.Sdk/0.1.0-preview.2">\n'
EXECUTABLE = "<PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>\n"
ENTRY = '<ItemGroup><RubyEntry Include="main.rb" /></ItemGroup>\n'
PLAIN = HEAD + EXECUTABLE + ENTRY + "</Project>"
TOOL = {
    "Tool.rbproj": HEAD + """<!-- a comment -->
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <OutputType>Exe</OutputType>
  <Version>1.2.3-beta</Version>
  <DefaultItemExcludes>$(DefaultItemExcludes);drafts/**</DefaultItemExcludes>
</PropertyGroup>
<ItemGroup>
  <RubyCompile Remove="test/**" />
  <RubyEntry Include="bin/*" Exclude="bin/setup.sh" />
  <RubyEntry Include="tools\\import.rb"><Launcher>sbin/import</Launcher><AllowDaemon>true</AllowDaemon></RubyEntry>
  <Content Include="data/**;lib/shared.rb;*.txt" Exclude="**/*.key;**/.env*" />
  <Content Remove="data/no/*.*" />
  <Content Include="left.md" CopyToOutputDirectory="Never" />
</ItemGroup>
</Project>""",
    "bin/tool": '#!/usr/bin/env ruby\nrequire "dishes"\nrequire "json"\nrequire_relative "../lib/shared"\np __dir__ == File.dirname(File.expand_path($0)), __FILE__ == $0, ARGV, DATA.read, eval("1 + 1")\n'
    'puts JSON.generate(shared: SHARED, soup: Dishes.soup, data: File.read(File.join(__dir__, "../data/a.txt")), files: Dir[File.expand_path("../**/*.rb", __dir__)].reject { it.include?("/vendor/") }.map { File.basename(it) }.sort)\n'
    'require "bundler/setup"\np Bundler.default_gemfile.to_s.end_with?("/Gemfile")\nexit 3\n__END__\nend\n',
    "bin/setup.sh": "#!/bin/sh\n",
    "tools/import.rb": 'puts "import", Process.respond_to?(:daemon)\nraise "wrong"\n',
    "lib/shared.rb": "SHARED = 1\n",
    "test/shared_test.rb": "",
    "drafts/x.rb": "def (\n",
    ".hidden/x.rb": "def (\n",
    "old/bundled/gems/x-1.0/lib/x.rb": "def (\n", # of a program that was published there
    "vendor/bundle/x.rb": "def (\n",
    "data/a.txt": "a",
    "data/sub/.b": "b",
    "data/secret.key": "s",
    "data/.env.local": "s",
    "data/no/c": "c",
    "left.md": "",
    "notes.txt": "",
    "Gemfile": 'source "https://rubygems.org"\ngem "dishes", path: "dishes"\n',
    "Gemfile.lock": "PATH\n  remote: dishes\n  specs:\n    dishes (1.2.0)\n\nGEM\n  remote: https://rubygems.org/\n  specs:\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  dishes!\n\nBUNDLED WITH\n  4.0.20\n",
    "dishes/dishes.gemspec": 'Gem::Specification.new do |s|\n  s.name = "dishes"\n  s.version = "1.2.0"\n  s.summary = "x"\n  s.authors = ["x"]\n  s.files = ["lib/dishes.rb", "data/soup.txt"]\nend\n',
    "dishes/lib/dishes.rb": 'module Dishes\n  def self.soup = File.read(File.join(__dir__, "../data/soup.txt"))\nend\n',
    "dishes/data/soup.txt": "soup",
}


def wrong(body, *said, head=HEAD):
    """Checks what the build says about a project with this in it, which has a main.rb."""
    with tempfile.TemporaryDirectory() as directory:
        project = write(pathlib.Path(directory), {"main.rb": "p 1\n", "a/b.txt": "", "X.rbproj": head + body + "</Project>"})
        code, out, err = run(BOULE, "build", cwd=project)
        check("error: " + said[-1], code == 1 and all(s in err for s in said) and not out and not (project / "out").exists(), code, out, err)


def files_of(directory):
    return {p.relative_to(directory).as_posix() for p in directory.rglob("*") if p.is_file()}


def outside_vendor(directory):
    return {f for f in files_of(directory) if not f.startswith("vendor/boule/")}


def tool(directory):
    project = write(directory / "a project", TOOL)
    code, out, err = run(BOULE, "build", cwd=project)
    check("builds", code == 0 and not err and "bin/tool" in out.replace("\\", "/"), code, out, err)
    want = {"Gemfile", "Gemfile.lock", f"bin/tool{EXE}", f"sbin/import{EXE}", "data/a.txt", "data/sub/.b", "lib/shared.rb", "notes.txt"}
    check("the right files", outside_vendor(project / "out") == want, outside_vendor(project / "out") ^ want)
    names = {p.name for p in (project / "out/vendor/boule").iterdir()}
    check("nothing that only builds", not names & {"boule.dll", "boule.deps.json", "Boule.Build.dll", "capi", "rubygems", "boule.rubygems.dll", f"boule{EXE}"}, names)

    # another place, without the project
    program = directory / "elsewhere"
    shutil.move(project / "out", program)
    project.rename(directory / "moved")
    project = directory / "moved"
    expected = 'true\ntrue\n["1", "x y"]\n"end\\n"\n2\n{"shared":1,"soup":"soup","data":"a","files":["import.rb","shared.rb"]}\ntrue\n'
    result = run(program / f"bin/tool{EXE}", "1", "x y", cwd=directory)
    check("runs", result == (3, expected, ""), *result)
    code, out, err = run(program / f"sbin/import{EXE}", cwd="/")
    check("the other launcher", code == 1 and out == f"import\n{str(os.name != 'nt').lower()}\n" and "tools/import.rb:2:in" in err and "wrong (RuntimeError)" in err, code, out, err)
    if os.name != "nt":
        (directory / "link").symlink_to(program / "bin/tool")
        result = run(directory / "link", "1", "x y", cwd=directory)
        check("runs by a link", result[0] == 3 and result[1].endswith(expected.split("\n", 1)[1]), *result)

    # again, into the same directory
    write(program, {"data/users.db": "mine", "own/x": "mine"})
    (project / "data/sub/.b").unlink()
    write(project, {"data/a.txt": "A"})
    text = TOOL["Tool.rbproj"].replace("<Version>", "<EmbedRubySource>false</EmbedRubySource><Version>")
    write(project, {"Tool.rbproj": text})
    (project / "bin/tool").write_text((project / "bin/tool").read_text().replace('eval("1 + 1")', "2"))
    code, out, err = run(BOULE, "build", "Tool.rbproj", "-o", program, cwd=project)
    check("builds again", code == 0 and not err, code, out, err)
    check("keeps the files of others only", outside_vendor(program) == want - {"data/sub/.b"} | {"data/users.db", "own/x"}, outside_vendor(program))
    check("no empty directory stays", not (program / "data/sub").exists())
    check("no source", (program / "lib/shared.rb").read_bytes() == b"")
    result = run(program / f"bin/tool{EXE}", "1", "x y", cwd=directory)
    check("runs again", result == (3, expected.replace('"data":"a"', '"data":"A"'), ""), *result)

    # a mistake leaves the program as it is
    write(project, {"lib/bad.rb": "def (\n"})
    code, out, err = run(BOULE, "build", "-o", program, cwd=project)
    check("a mistake in Ruby", code == 1 and "bad.rb(1," in err, code, out, err)
    check("the old program stays", run(program / f"bin/tool{EXE}", "1", "x y", cwd=directory) == result)


def places(directory):
    code, out, err = run(BOULE, "build", cwd=directory)
    check("no project", code == 1 and "there is no .rbproj in this directory" in err and "<RubyEntry Include=" in err, code, err)
    # what it proposes has to work
    write(directory, {"main.rb": "puts 'hi'\n", "Own.rbproj": err[err.index("<Project"):]})
    code, out, err = run(BOULE, "build", cwd=directory)
    check("the proposed project", code == 0 and not err and run(directory / f"out/main{EXE}", cwd=directory)[1] == "hi\n", code, out, err)
    code, out, err = run(BOULE, "build", "-o", ".", cwd=directory)
    check("not over the project", code == 1 and "has the project in it" in err and (directory / "main.rb").exists(), code, err)
    write(directory, {"full/x": "mine"})
    code, out, err = run(BOULE, "build", "-o", "full", cwd=directory)
    check("not over other files", code == 1 and "did not write" in err and files_of(directory / "full") == {"x"}, code, err)
    # the output is inside the project, but no part of it
    write(directory, {"All.rbproj": HEAD + EXECUTABLE + ENTRY + '<ItemGroup><Content Include="**" /></ItemGroup></Project>'})
    code, out, err = run(BOULE, "build", cwd=directory)
    check("two projects", code == 1 and "All.rbproj, Own.rbproj" in err, code, err)
    for _ in range(2):
        code, out, err = run(BOULE, "build", "All.rbproj", cwd=directory)
        check("a program is not in itself", code == 0 and outside_vendor(directory / "out") == {f"main{EXE}", "main.rb", "All.rbproj", "Own.rbproj", "full/x"}, code, err, outside_vendor(directory / "out"))
    code, out, err = run(BOULE, "build", "None.rbproj", cwd=directory)
    check("no such project", code == 1 and "there is no file None.rbproj" in err, code, err)


def kept(directory):
    """What is in the way of a build, or goes wrong while it writes, must not harm the last program or the files of others."""
    head = HEAD + EXECUTABLE + '<ItemGroup><RubyEntry Include="main.rb"%s /><Content Include="d/**%s" /></ItemGroup></Project>'
    project = write(directory, {"main.rb": "puts File.read(File.join(__dir__, 'd/a'))\n", "d/a": "hi", "d/sub/b": "b", "X.rbproj": head % ("", "")})
    launcher = project / f"out/main{EXE}"
    check("a program to keep", run(BOULE, "build", cwd=project)[0] == 0 and run(launcher, cwd=project)[1] == "hi\n")
    before = files_of(project / "out")

    def refused(name, said):
        code, out, err = run(BOULE, "build", cwd=project)
        check(name, code == 1 and said in err, code, out, err)
        check("  and the old program stays", run(launcher, cwd=project)[1] == "hi\n" and before <= files_of(project / "out"), before ^ files_of(project / "out"))

    write(project, {"X.rbproj": head % (' Launcher="vendor"', "")})
    refused("a launcher named vendor", "The launcher vendor of main.rb would be where")
    write(project, {"X.rbproj": head % ("", ""), "out/d/x": "mine", "d/x/y": ""})
    refused("a file of the user where a directory has to be", "is a file that `boule build` did not write")
    (project / "out/d/x").unlink()
    shutil.rmtree(project / "d/x")
    write(project, {"out/d/x/mine": "mine", "d/x": ""})
    refused("a directory of the user where a file has to be", "is a directory with something in it")
    shutil.rmtree(project / "out/d/x")
    (project / "d/x").unlink()
    if os.name != "nt":
        (project / "d/link").symlink_to("/nowhere")
        refused("a link to nowhere", "this is a link to a file that is not there")
        (project / "d/link").unlink()
        os.mkfifo(project / "d/pipe")
        refused("a pipe", "this is no file, but a pipe")
        write(project, {"X.rbproj": head % ("", '" Exclude="d/pipe')})
        check("  which can be excluded", run(BOULE, "build", cwd=project)[0] == 0)
        # as for a directory that several versions of a program share
        shutil.move(project / "out/d", project / "old")
        write(project, {"shared/a": "shared", "shared/sub/b": "shared"})
        (project / "out/d").symlink_to(project / "shared")
        code, out, err = run(BOULE, "build", cwd=project)
        check("not through a link", code == 1 and "is a link, which `boule build` did not make" in err, code, out, err)
        write(project, {"X.rbproj": PLAIN})
        code, out, err = run(BOULE, "build", cwd=project)
        check("  also when deleting", code == 0 and files_of(project / "shared") == {"a", "sub/b"} and (project / "out/d").is_symlink(), code, out, err)
        (project / "out/d").unlink()
    code, out, err = run(BOULE, "build", "-o", "main.rb/x", cwd=project)
    check("a file where a directory of the output should be", code == 1 and err.endswith("main.rb is a file, not a directory\n") and err.count("\n") == 1, code, out, err)
    # a build that was interrupted while it wrote
    write(project, {"X.rbproj": PLAIN, "out/vendor/boule/new/x": ""})
    code, out, err = run(BOULE, "build", cwd=project)
    check("after an interrupted build", code == 0 and not (project / "out/vendor/boule/new").exists(), code, out, err)


def data(directory):
    """The positions in DATA are those in the source, if that is in the program."""
    source = "p DATA.pos, DATA.gets, DATA.lineno, DATA.read\nDATA.rewind\np DATA.gets\n__END__\na\nb"
    for name, project, want in [
        ("DATA", PLAIN, (source.index("a\nb"), source[: source.index("\n") + 1])),
        ("DATA without the source", PLAIN.replace("<OutputType>", "<EmbedRubySource>false</EmbedRubySource><OutputType>"), (8, "__END__\n")),
    ]:
        place = write(directory / name, {"main.rb": source, "X.rbproj": project})
        run(BOULE, "build", cwd=place)
        result = run(place / f"out/main{EXE}", cwd=directory)
        check(name, result == (0, '{}\n"a\\n"\n1\n"b"\n{}\n'.format(want[0], '"' + want[1].replace("\n", "\\n") + '"'), ""), *result)


def copies(directory):
    """The same gem is where CRuby has its gems, and in GEM_HOME, compiled for Boule."""
    spec = """# -*- encoding: utf-8 -*-
# stub: dishes 1.0 ruby lib
# stub: ext/extconf.rb

Gem::Specification.new { |s| s.name = "dishes"; s.version = "1.0"; s.require_paths = ["lib"]; s.extensions = ["ext/extconf.rb"] }
"""
    for name in ("cruby", "home"):
        write(directory / name, {"specifications/dishes-1.0.gemspec": spec, "gems/dishes-1.0/lib/dishes.rb": "HERE = 1\n"})
    write(directory, {"home/gems/dishes-1.0/lib/dishes_ext.so.dll": "MZ"})
    project = write(directory / "project", {
        "main.rb": "require 'bundler/setup'\nrequire 'dishes'\np HERE\n", "X.rbproj": PLAIN, "Gemfile": "gem 'dishes'\n",
        "Gemfile.lock": "GEM\n  remote: https://rubygems.org/\n  specs:\n    dishes (1.0)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  dishes\n",
    })
    env = {**os.environ, "GEM_HOME": str(directory / "home"), "GEM_PATH": os.pathsep.join(str(directory / x) for x in ("cruby", "home"))}
    done = subprocess.run([str(BOULE), "build"], cwd=project, env=env, capture_output=True, text=True)
    check("the copy of a gem that is compiled for Boule", done.returncode == 0 and "BOULE0005" not in done.stdout + done.stderr, done)
    check("  its extension is packed", (project / "out/vendor/boule/gems/gems/dishes-1.0/lib/dishes_ext.so.dll").exists())
    check("  and it works", run(project / f"out/main{EXE}", cwd=project)[1] == "1\n")


def older(directory):
    """A program that was built into another directory of the project is not a part of the next one, but the user's files there are."""
    lock = "GEM\n  remote: https://rubygems.org/\n  specs:\n    csv (3.3.5)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  csv\n"
    data = PLAIN.replace("</Project>", '<ItemGroup><Content Include="data/**" /></ItemGroup></Project>')
    project = write(directory, {"main.rb": 'p Dir["**/*.rb", base: __dir__].reject { it.start_with?("vendor/") }.sort\n', "data/x.rb": "", "X.rbproj": data, "Gemfile": "gem 'csv'\n", "Gemfile.lock": lock})
    run(BOULE, "build", "-o", "first", cwd=project)
    # as `dotnet publish` does it
    write(project, {"second/boule.rubylib.dll": "", "second/rubylib/json.rb": "def (\n", "second/prelude.rb": "def (\n", "second/vendor/boule/gems/gems/x-1/lib/x.rb": "def (\n"})
    write(project, {"first/mine.rb": "", "second/mine.rb": "", "third/rubylib/mine.rb": "", "third/prelude.rb": ""})
    code, out, err = run(BOULE, "build", cwd=project)
    check("a project with older programs in it", code == 0, code, out, err)
    listed = run(project / f"out/main{EXE}", cwd=directory)[1]
    want = ["data/x.rb", "first/mine.rb", "main.rb", "second/mine.rb", "third/prelude.rb", "third/rubylib/mine.rb"]
    check("  only has its own files", listed == "[" + ", ".join(f'"{x}"' for x in want) + "]\n", listed)


def names(directory):
    """Characters that mean something in the name of an assembly"""
    project = write(directory, {"main.rb": "require_relative \"it's, a=b/m\"\n", "it's, a=b/m.rb": "p __FILE__\n", "X.rbproj": PLAIN})
    code, out, err = run(BOULE, "build", cwd=project)
    check("a directory with a comma and a quote in its name", code == 0 and run(project / f"out/main{EXE}", cwd=directory)[1].endswith("it's, a=b/m.rb\"\n"), code, out, err)


def own_gems(directory):
    """Gems that come with Boule are there once: all without a Gemfile, otherwise those that it names."""
    main = """
require "csv"
p CSV.parse("1,2"), $".any? { it.end_with?("bundled/gems/csv-3.3.5/lib/csv.rb") }
begin; require "matrix"; rescue LoadError; puts $!.message; end
Gem.paths = {"GEM_HOME" => ARGV[0], "GEM_PATH" => ARGV[0]}
require "other"
p Gem.path == ARGV, OTHER, CSV.parse("3")
"""
    write(directory, {"home/specifications/other-1.0.gemspec": 'Gem::Specification.new { |s| s.name = "other"; s.version = "1.0"; s.require_paths = ["lib"] }',
                      "home/gems/other-1.0/lib/other.rb": "OTHER = 1\n"})
    lock = "GEM\n  remote: https://rubygems.org/\n  specs:\n    csv (3.3.5)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  csv\n"
    for name, files, there, second in [
        ("Boule's gems without a Gemfile", {}, True, ""),
        ("Boule's gems with a Gemfile", {"Gemfile": "gem 'csv'\n", "Gemfile.lock": lock}, False, "cannot load such file -- matrix\n"),
    ]:
        project = write(directory / name, {"main.rb": main, "X.rbproj": PLAIN, **files})
        code, out, err = run(BOULE, "build", cwd=project)
        parts = project / "out/vendor/boule"
        check(name, code == 0 and (parts / "bundled").exists() == (parts / "boule.bundled.dll").exists() == there, code, out, err)
        result = run(project / f"out/main{EXE}", directory / "home", cwd=directory)
        check("  and it runs", result == (0, f'[["1", "2"]]\n{str(there).lower()}\n{second}true\n1\n[["3"]]\n', ""), *result)
    # what the user has to do for a gem that is not there
    for first in "", 'require "bundler/setup"; ':
        write(project, {"main.rb": first + 'begin; require "drb"; rescue LoadError; puts $!.message; end\nbegin; binding.irb; rescue LoadError; puts $!.message; end\n'})
        code, out, err = run(BOULE, "build", cwd=project)
        result = run(project / f"out/main{EXE}", cwd=directory)
        want = 'cannot load such file -- drb\nbinding.irb needs the gem irb, which is not in this program. Add `gem "irb"` to its Gemfile and build it again\n'
        check("  a gem that is missing", result[:2] == (0, want) and "main.rb:1: warning: drb used to be loaded" in result[2] and "\nYou can add drb to your Gemfile or gemspec to fix this error.\nThen build the program again.\n" in result[2]
              and "erb" not in result[2].replace("drb", ""), *result)
    write(project, {"main.rb": "binding.irb\n"})
    code, out, err = run(BOULE, "build", cwd=project)
    code, out, err = run(project / f"out/main{EXE}", cwd=directory)
    check("  and nothing else about irb without a rescue", code == 1 and err.count("LoadError") == 1 and "binding.irb needs the gem irb" in err and "cannot load" not in err, code, out, err)


if not BOULE.exists():
    sys.exit(f"{BOULE} is missing. README.md says how to publish it")
for test in (tool, places, kept, data, copies, older, names, own_gems):
    with tempfile.TemporaryDirectory() as made:
        test(pathlib.Path(made).resolve())

USE = "`dotnet publish` of the .NET SDK can build this project"
wrong(EXECUTABLE + '<PropertyGroup Condition="true" />' + ENTRY, "X.rbproj(3,16): error", USE, "Condition at <PropertyGroup>")
wrong(EXECUTABLE + '<ItemGroup><RubyEntry Include="main.rb" Condition="true" /></ItemGroup>', USE, "Condition at <RubyEntry>")
wrong(EXECUTABLE + '<ItemGroup><RubyEntry Include="main.rb" AllowDaemon="yes" /></ItemGroup>', "AllowDaemon is true or false, not yes")
wrong(EXECUTABLE + ENTRY + '<Import Project="x.props" />', USE, "does not support <Import>")
wrong(EXECUTABLE + ENTRY + '<Target Name="x" />', "does not support <Target>")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><ProjectReference Include="x.csproj" /></ItemGroup>', "does not support <ProjectReference>")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><PackageReference Include="x" Version="1" /></ItemGroup>', "does not support <PackageReference>")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Include="a/**" Link="x" /></ItemGroup>', "does not support Link at <Content>")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Include="$(Data)/**" /></ItemGroup>', "does not support $(Data)")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Include="../x/**" /></ItemGroup>', "is outside the project's directory")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Include="a" /></ItemGroup>', "a is a directory. a/** names all files in it")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Include="b.txt" /></ItemGroup>', "there is no file b.txt")
wrong(EXECUTABLE + ENTRY + "<PropertyGroup><PublishSingleFile>true</PublishSingleFile></PropertyGroup>", "the property PublishSingleFile")
wrong(EXECUTABLE + ENTRY + "<PropertyGroup><PackGems>maybe</PackGems></PropertyGroup>", "PackGems is true or false, not maybe")
wrong(EXECUTABLE + ENTRY + "<PropertyGroup><SelfContained>false</SelfContained></PropertyGroup>", "always puts .NET into the program")
wrong(EXECUTABLE.replace("net11.0", "net10.0") + ENTRY, "is net11.0, not net10.0")
wrong(EXECUTABLE.replace("Exe", "Library") + ENTRY, "OutputType has to be Exe, not Library")
wrong(ENTRY, "this project is a library. Set <OutputType>Exe</OutputType>")
wrong(EXECUTABLE + '<ItemGroup>junk<RubyEntry Include="main.rb" /></ItemGroup>', "there is text in <ItemGroup>: junk")
wrong(EXECUTABLE + ENTRY + '<ItemGroup><Content Remove="a/**" Exclude="a/b" /></ItemGroup>', "does not support Exclude together with Remove")
wrong(EXECUTABLE + ENTRY, "does not support several SDKs", head='<Project Sdk="Boule.Sdk/0.1.0-preview.2;Other/1">\n')
wrong(EXECUTABLE + ENTRY + "<PropertyGroup><AssemblyName>system.runtime</AssemblyName></PropertyGroup>", "system.runtime.dll is already a part of")
wrong(EXECUTABLE, "Which file does the program start with?")
wrong(EXECUTABLE + '<ItemGroup><RubyEntry Include="nosuch.rb" /></ItemGroup>', "there is no file nosuch.rb")
wrong(EXECUTABLE + '<ItemGroup><RubyEntry Include="main.rb" Launcher="a" /><Content Include="a/**" /></ItemGroup>', "The launcher a of main.rb would be where")
wrong(EXECUTABLE + '<ItemGroup><RubyEntry Include="main.rb" Launcher="../x" /></ItemGroup>', "has to be a path inside the program's directory")
wrong(EXECUTABLE + ENTRY + "<PropertyGroup><AssemblyName>System.Runtime</AssemblyName></PropertyGroup>", "System.Runtime.dll is already a part of")
wrong(EXECUTABLE + ENTRY + "<ItemGroup>", "X.rbproj(")
wrong(EXECUTABLE + ENTRY, "only reads projects with <Project Sdk=", head='<Project Sdk="Microsoft.NET.Sdk">\n')
with tempfile.TemporaryDirectory() as made:
    project = write(pathlib.Path(made), {"main.rb": "p 1\n", "X.rbproj": PLAIN.replace("0.1.0-preview.2", "9.0.0"), "Directory.Build.props": "<Project />"})
    code, out, err = run(BOULE, "build", cwd=project)
    check("warnings", code == 0 and err.count("warning BOULE0009") == 2 and "names Boule 9.0.0" in err, code, out, err)
    write(project, {"X.rbproj": PLAIN.replace("0.1.0-preview.2", "9.0.0").replace("<OutputType>", "<NoWarn>$(NoWarn);BOULE0009</NoWarn><OutputType>")})
    code, out, err = run(BOULE, "build", cwd=project)
    check("no warnings", code == 0 and not err, code, out, err)
sys.exit(failed > 0)
