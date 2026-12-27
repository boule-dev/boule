#!/usr/bin/env python3
"""Runs `boule gem` and `boule bundle` (CRuby's RubyGems and Bundler) with small gems that are made here. Needs neither a network nor a CRuby.

usage: run.py
"""
import os, pathlib, shlex, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, ROOT

GEMSPEC = """Gem::Specification.new do |s|
  s.name, s.version, s.summary, s.authors = "{name}", "{version}", "A test", ["Boule"]
  s.license, s.homepage, s.required_ruby_version = "MIT", "https://example.com", ">= 3.0"
  s.files = Dir["{{lib,exe,ext}}/**/*"]
  {more}
end
"""
# the files of the directory in which the commands run
FILES = {
    "hello/hello.gemspec": GEMSPEC.format(name="hello", version="1.2.0", more='s.bindir = "exe"; s.executables = ["hello"]; s.add_dependency "json"'),
    "hello/lib/hello.rb": "require 'json'\nmodule Hello\n  def self.to(name) = JSON.generate(hello: name)\nend\n",
    "hello/exe/hello": "#!/usr/bin/env ruby\nrequire 'hello'\nputs Hello.to(ARGV[0]), defined?(Bundler).inspect\n",
    "native/native.gemspec": GEMSPEC.format(name="native", version="0.1.0", more='s.extensions = ["ext/extconf.rb"]'),
    "native/lib/native.rb": "require 'native/native'\n",
    "native/ext/extconf.rb": "raise 'must not run'\n",
    # a gem for one platform, whose extension is built already, and one that asks for a newer version of a library that Boule has itself
    "built/built.gemspec": GEMSPEC.format(name="built", version="0.1.0", more='s.platform = Gem::Platform.local; s.files << "lib/built/built.so"'),
    "built/lib/built.rb": "begin\n  require 'built/9.9/built'\nrescue LoadError\n  require 'built/other'\nend\n",
    "built/lib/built/built.so": "",
    "newer/newer.gemspec": GEMSPEC.format(name="newer", version="0.1.0", more='s.add_dependency "json", ">= 50"'),
    "newer/lib/newer.rb": "require 'json'\nNEWER = JSON.generate(1)\n",
    # a newer version of a library that Boule has itself, for a C extension that Boule does not have
    "json/json.gemspec": GEMSPEC.format(name="json", version="99.0.0", more='s.extensions = ["ext/extconf.rb"]'),
    "json/lib/json.rb": "raise 'must not be loaded'\n",
    "json/ext/extconf.rb": "raise 'must not run'\n",
    # libraries whose C part Boule has in C#: it fits newer versions of the gem, but not older ones
    **{f"decimal/{v}/bigdecimal.gemspec": GEMSPEC.format(name="bigdecimal", version=v, more='s.extensions = ["ext/extconf.rb"]') for v in ("1.0.0", "99.0.0")},
    **{f"decimal/{v}/lib/bigdecimal.rb": f"require 'bigdecimal.so'\nFROM_GEM = '{v}'\n" for v in ("1.0.0", "99.0.0")},
    **{f"decimal/{v}/ext/extconf.rb": "raise 'must not run'\n" for v in ("1.0.0", "99.0.0")},
    "decimal/wants.gemspec": GEMSPEC.format(name="wants", version="0.1.0", more='s.add_dependency "bigdecimal", "< 2"'),
    "decimal/lib/wants.rb": "require 'bigdecimal'\n",
    "decimal/app.rb": "require 'bigdecimal'\np defined?(FROM_GEM) && FROM_GEM, BigDecimal::VERSION, BigDecimal('1e-10').round(0, :up)\n",
    "console/io-console.gemspec": GEMSPEC.format(name="io-console", version="0.9.6", more='s.extensions = ["ext/extconf.rb"]'),
    "console/ext/extconf.rb": "raise 'must not run'\n",
    "console/app.rb": """gem 'io-console'
require 'io/console'
r, w = IO.pipe
p IO::Console::Mode
begin
  r.console_input_events
rescue NotImplementedError => e
  p e.class
end
p IO::Console::VERSION, r.input_pending?, w.write('a'), r.input_pending?, r.tty?(:any), (r.tty?(:x) rescue $!.message)
mode = IO::Console::Mode.allocate
mode.min, mode.time = 300, 0.5
p mode.min, mode.time, mode.echo?, mode.raw(time: 100).time, IO.instance_method(:hide_cursor).arity
""",
    "parser.rb": """require 'psych'
class Again < Psych::Handler
  attr_accessor :parser
  def scalar(*) = @parser.parse('b')
end
handler = Again.new
handler.parser = Psych::Parser.new(handler)
begin
  handler.parser.parse('a')
rescue Psych::Exception => e
  p e.class
end
class TooMuch
  def external_encoding = Encoding::UTF_8
  def read(size) = @done ? nil : (@done = true; "- a\\n#" + "\u3042" * size)
end
p Psych.load(TooMuch.new)
""",
    "new/Gemfile": "gem 'bigdecimal'\n",
    "old/Gemfile": "gem 'bigdecimal', '< 2'\n",
    "signed/signed.gemspec": GEMSPEC.format(name="signed", version="1.0.0", more='s.cert_chain, s.signing_key = ["../gem-public_cert.pem"], "../gem-private_key.pem"'),
    "signed/lib/signed.rb": "SIGNED = true\n",
    "app/Gemfile": "source 'https://rubygems.org'\ngem 'hello'\n",
    "app/app.rb": "require 'bundler/setup'\nrequire 'hello'\nputs Hello.to('app'), Gem.loaded_specs['hello'].full_gem_path.sub(Dir.pwd, '')\n",
    "path/Gemfile": "gem 'hello', path: '../hello'\ngem 'json'\n",
    "path/app.rb": "require 'bundler/setup'\nBundler.require\nputs Hello.to('path')\n",
    # one directory with two gems, whose RBS types are wrong
    "wrong/wrong.gemspec": GEMSPEC.format(name="wrong", version="1.0", more=""),
    "wrong/lib/wrong.rb": "module Wrong\n  #: () -> Integer\n  def self.a = 'a'\nend\n",
    "wrong/part/wrong-part.gemspec": GEMSPEC.format(name="wrong-part", version="1.0", more=""),
    "wrong/part/lib/part.rb": "module Part\n  #: () -> Integer\n  def self.b = 'b'\nend\n",
    "types/Gemfile": "path('../wrong') { gem 'wrong'; gem 'wrong-part' }\n",
    "types/app.rb": "require 'wrong'\nrequire 'part'\nputs [-> { Wrong.a }, -> { Part.b }].map { |x| x.call rescue 'TypeError' }.join(' ')\n",
    "types/inline.rb": "require 'bundler/inline'\ngemfile { path('../wrong') { gem 'wrong'; gem 'wrong-part' } }\nload 'app.rb'\n",
    "inline.rb": "require 'bundler/inline'\ngemfile { gem 'hello', path: 'hello'; gem 'json' }\nputs Hello.to('inline')\n",
}
# Each has a directory, a command, its exit status, and parts of what it prints (or, after !, what it does not print), in any order.
STEPS = [
    (".", "boule gem --version", 0, ["4.0."]),
    (".", "boule gem env home", 0, ["/.local/share/gem/boule/4.0.0"]),
    ("hello", "boule gem build hello.gemspec", 0, ["File: hello-1.2.0.gem"]),
    ("native", "boule gem build native.gemspec", 0, ["File: native-0.1.0.gem"]),
    ("json", "boule gem build json.gemspec", 0, ["File: json-99.0.0.gem"]),
    (".", "boule gem install --local json/json-99.0.0.gem hello/hello-1.2.0.gem", 0,
     ["2 gems installed", "Boule cannot use json-99.0.0, and goes on with its own json 2.", "!C extension", "!ERROR"]),
    (".", "boule gem install --local native/native-0.1.0.gem", 0, ["native-0.1.0 has a C extension, which Boule cannot use", "1 gem installed"]),
    (".", "boule gem list", 0, ["hello (1.2.0)", "json (99.0.0, default: 2.", "bundler (default: 4.0."]),
    (".", "boule -e 'require \"hello\"; puts Hello.to(1)'", 0, ['{"hello":1}']),
    (".", "hello you", 0, ['{"hello":"you"}']),
    (".", "boule gem install --local hello/hello-1.2.0.gem", 0, ["1 gem installed"]),
    ("hello", "sed -i s/1.2.0/1.3.0/ hello.gemspec && boule gem build hello.gemspec", 0, ["File: hello-1.3.0.gem"]),
    ("hello", "boule gem install --local hello-1.3.0.gem", 0, ["Successfully installed hello-1.3.0"]),
    (".", "hello you && boule gem uninstall hello --version 1.3.0 && hello you", 0, ['{"hello":"you"}', "Successfully uninstalled hello-1.3.0"]),
    ("built", "boule gem build built.gemspec", 0, ["File: built-0.1.0-"]),
    (".", "boule gem install --local built/built-0.1.0-*.gem", 0, ["has a C extension, which Boule cannot use", "1 gem installed"]),
    (".", "boule -e 'require \"built\"'", 1, ["has a C extension, which Boule cannot load"]),
    ("newer", "boule gem build newer.gemspec", 0, ["File: newer-0.1.0.gem"]),
    (".", "boule gem install --local newer/newer-0.1.0.gem", 0, ["1 gem installed"]),
    (".", "boule -e 'require \"newer\"; p NEWER, JSON::VERSION'", 0, ['"1"', '"2.', "warning: a gem needs json (>= 50), but Boule uses its own json 2."]),
    (".", "boule -e 'require \"json\"; gem \"json\"; require \"newer\"; p NEWER'", 0, ['"1"', "warning: a gem needs json (>= 50)"]),
    ("decimal/99.0.0", "boule gem build bigdecimal.gemspec && boule gem install --local bigdecimal-99.0.0.gem", 0, ["1 gem installed", "!WARNING:  Boule", "!C extension"]),
    ("console", "boule gem build io-console.gemspec && boule gem install --local io-console-0.9.6.gem", 0, ["1 gem installed", "!WARNING:  Boule"]),
    ("console", "boule app.rb", 0, ['IO::Console::Mode\nNotImplementedError\n"0.9.6"\nfalse\n1\ntrue\nfalse\n"unknown tty type: :x"\n255\n(1/2)\nfalse\n(51/2)\n0\n']),
    ("console", "boule -rio/console -e 'p IO::ConsoleMode::VERSION, $stdin.respond_to?(:input_pending?)'", 0, ['"0.8.2"', "false"]),
    ("decimal/1.0.0", "boule gem build bigdecimal.gemspec && boule gem install --local bigdecimal-1.0.0.gem", 0,
     ["1 gem installed", "Boule cannot use bigdecimal-1.0.0, and goes on with its own bigdecimal 4."]),
    ("decimal", "boule gem build wants.gemspec && boule gem install --local wants-0.1.0.gem", 0, ["1 gem installed"]),
    ("decimal", "boule app.rb", 0, ["nil", '"4.', "0.0"]),
    ("decimal", "boule -e 'gem \"bigdecimal\"; load \"app.rb\"'", 0, ['"99.0.0"\n"99.0.0"', "0.1e1"]),
    ("decimal", "boule -e 'gem \"bigdecimal\", \"< 2\"'", 1, ["bigdecimal"]),
    ("decimal", "boule -e 'require \"wants\"; load \"app.rb\"'", 0, ["warning: a gem needs bigdecimal (< 2), but Boule uses its own bigdecimal 4.", "nil", '"4.']),
    ("decimal", "boule -e 'gem \"bigdecimal\"; require \"wants\"'", 1, ["because bigdecimal-99.0.0 conflicts with bigdecimal (< 2)"]),
    # what the newest psych tests, and CRuby's own version gets wrong
    (".", "boule parser.rb", 0, ["Psych::Exception", '["a"]']),
    ("new", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("new", "boule -rbundler/setup ../decimal/app.rb", 0, ['"99.0.0"\n"99.0.0"', "!warning"]),
    # for the warning about C extensions in the build of a Ruby project
    ("new", "boule -rbundler/packing -e 'Bundler::Packing.gems(\"Gemfile\", []).first.each { p [it[2], it[5]] }'", 0, ['["bigdecimal-99.0.0", false]']),
    ("new", "boule -rbigdecimal -rbundler/setup ../decimal/app.rb", 0,
     ["nil", '"4.', "versions that come too late, after the libraries have been loaded: bigdecimal 99.0.0 (Boule uses its own 4."]),
    ("decimal", "boule -rbigdecimal -e 'gem \"bigdecimal\"; load \"app.rb\"'", 0, ["nil", '"4.', "!warning"]),
    ("decimal", "boule -rbigdecimal -e 'gem \"bigdecimal\", \"> 5\"'", 1, ["already activated bigdecimal-4."]),
    ("old", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("old", "boule -rbundler/setup ../decimal/app.rb", 0,
     ["nil", '"4.', "warning: Gemfile.lock has versions that Boule cannot use: bigdecimal 1.0.0 (Boule uses its own 4."]),
    ("old", "boule -W0 -rbundler/setup ../decimal/app.rb", 0, ['"4.', "!warning"]),
    ("old", "sed -i 's/bigdecimal (1.0.0)/logger (0.1.0)/; s/bigdecimal (< 2)/logger/' Gemfile.lock && echo 'gem \"logger\"' > Gemfile && boule -rbundler/setup -e 'require \"logger\"'", 0,
     ["warning: Gemfile.lock has versions that are not installed: logger 0.1.0 (Boule uses its own 1.", "Run `boule bundle install`."]),
    (".", "boule bundle nope", 15, ['Could not find command "nope".', "!backtrace"]),
    (".", "boule -e 'require \"native\"'", 1, ["native-0.1.0 has a C extension, which Boule cannot load"]),
    (".", "boule gem contents hello", 0, ["gems/hello-1.2.0/lib/hello.rb"]),
    (".", "boule gem install --local nothing", 2, ["Could not find a valid gem 'nothing'"]),
    ("app", "boule app.rb", 1, ["Run `boule bundle install` first"]),
    ("app", "boule bundle config set --local path vendor/bundle", 0, []),
    ("app", "boule bundle install --local", 0, ["Bundle complete! 1 Gemfile dependency"]),
    ("app", "boule app.rb", 0, ['{"hello":"app"}', "/vendor/bundle/boule/4.0.0/gems/hello-1.2.0", "Boule cannot use: json 99.0.0 (Boule uses its own 2."]),
    ("app", "boule bundle list", 0, ["* hello (1.2.0)", "* json (99.0.0)"]),
    ("app", "boule bundle exec hello you", 0, ['{"hello":"you"}', '"constant"']),
    ("app", "boule bundle exec boule -e 'require \"hello\"; puts Hello.to(2)'", 0, ['{"hello":2}']),
    ("app", "boule bundle exec boule gem list hello", 0, ["hello (1.2.0)"]),
    ("app", "boule bundle exec nothing", 127, ["command not found: nothing"]),
    ("path", "boule bundle install --local", 0, ["Bundle complete! 2 Gemfile dependencies"]),
    ("path", "boule app.rb", 0, ['{"hello":"path"}']),
    (".", "boule inline.rb", 0, ['{"hello":"inline"}']),
    ("types", "boule bundle install --local", 0, ["Bundle complete!"]),
    ("types", "boule -rbundler/setup app.rb", 0, ["TypeError TypeError"]),
    ("types", "boule --no-rbs-checks -rbundler/setup app.rb", 0, ["a b"]),
    ("types", "boule run --no-rbs-checks=wrong --no-rbs-checks=unused -rbundler/setup app.rb", 0, ["a TypeError"]),
    ("types", "boule --no-rbs-checks=wrong-part -rbundler/setup app.rb", 0, ["TypeError b"]),
    ("types", "boule --no-rbs-checks=wrong --no-rbs-checks=wrong-part -rbundler/setup app.rb", 0, ["a b"]),
    ("types", "boule --no-rbs-checks=wrong-part inline.rb", 0, ["TypeError b"]),
    ("types", "boule --no-rbs-checks= app.rb", 1, ["missing gem name"]),
    ("types", "RUBYOPT=--no-rbs-checks=wrong boule bundle exec boule app.rb", 0, ["a TypeError"]),
    ("types", "boule build --no-rbs-checks=wrong app.rb -o app.dll && boule --no-rbs-checks=wrong -rbundler/setup app.dll", 0, ["a TypeError"]),
    ("wrong", "boule gem build wrong.gemspec && boule gem install --local wrong-1.0.gem", 0, ["1 gem installed"]),
    (".", "boule --no-rbs-checks=wrong -e 'require \"wrong\"; puts Wrong.a'", 0, ["a"]),
    (".", "boule gem uninstall --executables hello", 0, ["Successfully uninstalled hello-1.2.0"]),
    (".", "boule -e 'require \"hello\"'", 1, ["cannot load such file -- hello"]),
    (".", "boule gem cert --build me@example.com < /dev/null", 0, ["Certificate: ", "Private Key: "]),
    ("signed", "boule gem build signed.gemspec", 0, ["File: signed-1.0.0.gem"]),
    (".", "boule gem install --local -P HighSecurity signed/signed-1.0.0.gem", 1, ["root cert /CN=me/DC=example/DC=com is not trusted"]),
    (".", "boule gem cert --add gem-public_cert.pem", 0, ["Added '/CN=me/DC=example/DC=com'"]),
    (".", "boule gem install --local -P HighSecurity signed/signed-1.0.0.gem", 0, ["1 gem installed"]),
    (".", "boule gem install --local -P HighSecurity json/json-99.0.0.gem", 1, ["unsigned gems are not allowed by the High Security policy"]),
]

with tempfile.TemporaryDirectory() as root:
    root = pathlib.Path(root).resolve()
    for name, text in FILES.items():
        (root / "work" / name).parent.mkdir(parents=True, exist_ok=True)
        (root / "work" / name).write_text(text)
    (root / "work/hello/exe/hello").chmod(0o755)
    (root / "work/app/vendor/cache").mkdir(parents=True)
    # `boule` in PATH, without the `run` that BOULE may have at its end
    command = [str(ROOT / c) if os.path.exists(ROOT / c) else c for c in BOULE if c != "run"]
    (root / "bin").mkdir()
    (root / "bin/boule").write_text(f'#!/bin/sh\nexec {shlex.join(command)} "$@"\n')
    (root / "bin/boule").chmod(0o755)
    env = {k: v for k, v in os.environ.items() if not k.startswith(("GEM", "BUNDLE", "RUBY", "XDG_"))}
    env |= {"HOME": str(root), "LC_ALL": "C.UTF-8", "PATH": f"{root}/bin:{root}/.local/share/gem/boule/4.0.0/bin:{env['PATH']}"}
    failed = 0
    for directory, command, status, parts in STEPS:
        if command == "boule bundle install --local" and directory == "app":
            for name in ("hello/hello-1.2.0.gem", "json/json-99.0.0.gem"):
                (root / "work/app/vendor/cache" / pathlib.Path(name).name).write_bytes((root / "work" / name).read_bytes())
        done = subprocess.run(command, shell=True, cwd=root / "work" / directory, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, timeout=120, encoding="utf8", errors="backslashreplace")
        wrong = [p for p in parts if (p[1:] in done.stdout if p[0] == "!" else p not in done.stdout)]
        if done.returncode != status or wrong:
            failed += 1
            print(f"FAIL {directory}$ {command}\n  status {done.returncode}, expected {status}; wrong: {wrong}\n{done.stdout[:3000]}")
print(f"{len(STEPS) - failed}/{len(STEPS)} commands")
sys.exit(failed > 0)
