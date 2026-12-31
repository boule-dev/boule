#!/usr/bin/env python3
"""
Compares the functions of Boule.CApi.Api with what CRuby's headers declare: number and machine type of the arguments and the result. A function with other
types compiles, but an extension that calls it gets a MissingMethodException.

BOULE_C_COMPILER is the directory that eng/build-c-compiler.sh makes. clang has to be installed.
"""
import json, os, pathlib, re, subprocess, sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
C = ROOT / "src/Boule.CApi/c"
TOOLS = pathlib.Path(os.environ.get("BOULE_C_COMPILER") or sys.exit("Set BOULE_C_COMPILER"))


def machine(t):
    t = re.sub(r"\b(const|volatile|restrict|struct|enum)\b", "", t).strip()
    if "*" in t or "[" in t or "va_list" in t:
        return "long"
    if t in ("void", "double", "float"):
        return t
    return "int" if t in ("int", "unsigned int", "_Bool", "bool", "char", "unsigned char", "short", "unsigned short") else "long"


def declared():
    """The functions in the headers, and those that c/boule.c calls."""
    resources = subprocess.run(["clang", "-print-resource-dir"], capture_output=True, text=True, check=True).stdout.strip()
    dump = subprocess.run(
        ["clang", "--target=aarch64-unknown-linux-musl", "-w", "-nostdinc", "-isystem", resources + "/include", "-isystem", TOOLS / "musl/include", f"-I{C}/include",
         f"-I{TOOLS}/ruby", f"-I{TOOLS}/ruby/arch", "-include", "ruby.h", "-include", "ruby/util.h", "-include", "ruby/vm.h", "-fsyntax-only", "-Xclang",
         "-ast-dump=json", C / "boule.c"], capture_output=True, text=True, check=True)
    found = {}
    for node in json.loads(dump.stdout)["inner"]:
        if node["kind"] != "FunctionDecl":
            continue
        parameters = [x["type"] for x in node.get("inner", []) if x["kind"] == "ParmVarDecl"]
        types = [t.get("desugaredQualType", t["qualType"]) for t in parameters]
        result = node["type"].get("desugaredQualType", node["type"]["qualType"]).split("(")[0].strip()
        found[node["name"]] = (names.get(result, machine(result)), [machine(t) for t in types])
    return found


# clang does not say what these stand for in the type of a function
names = dict.fromkeys(["VALUE", "ID", "size_t", "st_index_t", "rb_event_flag_t"], "long") | {"unsigned long long": "long", "rb_internal_thread_specific_key_t": "int"}


ON_WINDOWS = {"boule_socket_of", "boule_socket_number", "boule_socket_forget"}  # only c/windows.c calls these


def main():
    have = {}
    for source in sorted((ROOT / "src/Boule.CApi").glob("Api*.cs")):
        for result, name, arguments in re.findall(r"public static (\w+) (\w+)\(([^)]*)\)", source.read_text().replace("c_long", "long")):  # that is what C calls long, also on Windows
            have[name] = (result, [a.split()[0] for a in arguments.split(",") if a.strip()])
    known, wrong, checked = declared(), 0, 0
    for name, types in have.items():
        if name.startswith("__rilica") or name in ON_WINDOWS:
            continue
        if name not in known:
            print(f"FAIL {name} is in no header")
            wrong += 1
        elif known[name] != types:
            print(f"FAIL {name}: C has {known[name]}, C# {types}")
            wrong += 1
        else:
            checked += 1
    print(f"{checked}/{checked + wrong} functions")
    sys.exit(wrong > 0 or checked < 200)


if __name__ == "__main__":
    main()
