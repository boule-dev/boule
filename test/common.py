"""Shared by the test drivers: how to start Boule and the reference Ruby."""
import os, shlex, pathlib
ROOT = pathlib.Path(__file__).resolve().parent.parent
ARTIFACTS = ROOT / "artifacts"

# Override with e.g. BOULE="artifacts/dist/boule run" or RUBY="/opt/ruby-4.0/bin/ruby".
BOULE = shlex.split(os.environ.get("BOULE", f"dotnet {ROOT}/src/Boule.Cli/bin/Release/net11.0/boule.dll run"))
RUBY = shlex.split(os.environ.get("RUBY", "ruby --disable-gems"))
