"""Shared by the test drivers: how to start Boule and the reference Ruby."""
import os, shlex, pathlib, sys
ROOT = pathlib.Path(__file__).resolve().parent.parent
ARTIFACTS = ROOT / "artifacts"

# Override with e.g. BOULE="artifacts/dist/boule run" or RUBY="/opt/ruby-4.0/bin/ruby".
BOULE = shlex.split(os.environ.get("BOULE", f"dotnet {ROOT}/src/Boule.Cli/bin/Release/net11.0/boule.dll run"))
os.environ.setdefault("BOULE_CACHE", "off")  # so that no test depends on an earlier run
RUBY = shlex.split(os.environ.get("RUBY", "ruby --disable-gems"))

def snippets():
    """The snippets of the differential tests by name: those in test/differential/cases.txt, then those in test/differential/cases/*.txt.
    What a file has as "before each" comes before each of its snippets."""
    found, where = {}, {}
    folder = ROOT / "test/differential"
    for path in [folder / "cases.txt", *sorted(folder.glob("cases/*.txt"))]:
        name, before = None, None
        for line in open(path, encoding="utf8"):
            if line.startswith("### "):
                name = line[4:].strip()
                if name == "before each":
                    before = ""
                    continue
                if name in found:
                    sys.exit(f"The snippet {name} is in {where[name].relative_to(ROOT)} and again in {path.relative_to(ROOT)}. Each needs a name of its own.")
                found[name], where[name] = before or "", path
            elif name is None:
                sys.exit(f"{path.relative_to(ROOT)} has to begin with the name of a snippet: ### name")
            elif name == "before each":
                before += line
            else:
                found[name] += line
    return found
