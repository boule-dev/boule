"""Shared by save.py and run.py."""
import concurrent.futures as cf, hashlib, os, pathlib, subprocess, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
from common import BOULE, ROOT, snippets

BOULE = [os.path.abspath(part) if os.path.exists(part) else part for part in BOULE]

HERE = pathlib.Path(__file__).resolve().parent
RUNNER = ["dotnet", str(HERE / "Runner/bin/Release/net11.0/Runner.dll")]

def run(how, dll):
    """What a DLL prints, and its exit code. how is "run", "fiber" or "library"."""
    command = [*BOULE, str(dll)] if how == "run" else [*RUNNER, how, str(dll)]
    done = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=60,
                          cwd=pathlib.Path(dll).parent)  # some snippets write files
    out = done.stdout.decode("utf8", "backslashreplace")
    if len(out) > 10_000:
        out = f"{len(out)} characters, SHA-256 {hashlib.sha256(done.stdout).hexdigest()}\n"
    return out + f"exit code {done.returncode}\n", done.stderr.decode("utf8", "replace")

def build_runner():
    done = subprocess.run(["dotnet", "build", str(HERE / "Runner"), "-c", "Release"], stdout=subprocess.PIPE, text=True)
    if done.returncode:
        sys.exit(done.stdout)

def run_all(jobs):
    """Runs (how, dll) pairs, several at once, and returns the results in the same order."""
    with cf.ThreadPoolExecutor(os.cpu_count()) as pool:
        return list(pool.map(lambda job: run(*job), jobs))
