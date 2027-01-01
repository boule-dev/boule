"""Writes what stands between the machine code of a C extension and the functions of Boule.CApi.Api:
src/Boule.CApi/c/native_api.c, a function of C for each that calls C# through a pointer, and src/Boule.CApi/NativeApi.g.cs, what these pointers lead to.
It removes the functions that Boule has from c/missing.c. Also c/weak.h, which lets an extension have functions of its own with the names of those in C.

    python3 tools/generate-native-api.py [--check]

Run this after adding a function to Api. With --check it only says whether that was forgotten."""
import pathlib, re, sys

CAPI = pathlib.Path(__file__).resolve().parents[1] / "src/Boule.CApi"
SIGNATURE = re.compile(r"^    public static (?!unsafe|partial|class)(\w+) (\w+)\(([^)]*)\)", re.M)

# A function of C with its body, or a macro that makes one
IN_C = re.compile(r"^(?:(?:HIDDEN )?(?!static|typedef|return|else)[A-Za-z_][\w \t*]*[ *]\(?((?:rb|ruby|onig|onigenc)_\w+)\)?\([^;{}]*\)\s*\{|[A-Z]\w*\(((?:rb|ruby)_\w+)[,)])", re.M)
OWN = ("boule.c", "methods.c", "trace.c", "transcode.c", "profile.c", "scheduler.c", "regexp.c", "memory_view.c")


def functions():
    found = {}
    for file in sorted(CAPI.glob("Api*.cs")):
        if file.name == "ApiLibc.cs":  # only musl calls these
            continue
        for result, name, parameters in SIGNATURE.findall(file.read_text()):
            types = [p.split()[0] for p in parameters.split(",") if p.strip()]
            if name in found or not {result, *types} <= {"void", "int", "long", "c_long", "double"}:
                sys.exit(f"{file.name}: {name} is there twice, or has types that C does not know")
            found[name] = (result, types)
    return dict(sorted(found.items()))


ON_WINDOWS = ("rb_num2long", "rb_num2ulong")  # c/windows.c has these, for numbers with 32 bits

# How C has the types of C#
TYPES = {"void": "void", "int": "int", "double": "double", "long": "word", "c_long": "long"}


def in_c(all):
    lines = [
        "/* Made by tools/generate-native-api.py. Only for extensions that are machine code: the functions that are in C#. */",
        '#include "native.h"',
        "#ifdef _WIN32 /* where the linker takes the first of several functions, and `long` is too short for a VALUE */",
        "#define API",
        *(f"#define {name} boule_{name}" for name in ON_WINDOWS),
        "typedef long long word;",
        "#else",
        '#define API __attribute__((weak, visibility("hidden")))',
        "typedef long word;",
        "#endif",
        "",
        "struct boule_function boule_functions[] = {",
        *(f'  {{"{name}"}},' for name in all),
        "  {0}",
        "};",
        "",
    ]
    for i, (name, (result, types)) in enumerate(all.items()):
        parameters = ", ".join(f"{TYPES[t]} {chr(97 + n)}" for n, t in enumerate(types)) or "void"
        inside = ["word" if t == "c_long" else TYPES[t] for t in types]
        got = "word" if result == "c_long" else TYPES[result]
        result = got if name in ON_WINDOWS else TYPES[result]
        call = f"(({got} (*)({', '.join(inside) or 'void'}))boule_functions[{i}].address)({', '.join(chr(97 + n) for n in range(len(types)))})"
        weak = "" if name.startswith("boule_") else "API "  # as in boule.c
        lines.append(weak + (f"{result} {name}({parameters}) {{ {call}; CHECK }}" if result == "void" else f"{result} {name}({parameters}) {{ {got} r = {call}; CHECK return r; }}"))
    return "\n".join(lines) + "\n"


def names_in_c():
    return {a or b for file in OWN for a, b in IN_C.findall((CAPI / "c" / file).read_text().replace("\\\n", " "))}


def missing(all):
    """What CRuby has and Boule does not."""
    there = {*all, *names_in_c()}
    return re.sub(r"^MISSING\((\w+)\)\n", lambda m: "" if m[1] in there else m[0], (CAPI / "c/missing.c").read_text(), flags=re.M)


def weak():
    names = names_in_c()
    return "\n".join([
        "/* Made by tools/generate-native-api.py. An extension can have functions with these names itself, for versions of Ruby without them. Its own are used then. */",
        *(f"#pragma weak {name}" for name in sorted(names)),
    ]) + "\n"


def in_cs(all):
    all = {name: tuple(("long" if t == "c_long" else t) if isinstance(t, str) else [("long" if x == "c_long" else x) for x in t] for t in types) for name, types in all.items()}
    lines = [
        "// Made by tools/generate-native-api.py",
        "using System.Runtime.InteropServices;",
        "",
        "namespace Boule.CApi;",
        "",
        "/// <summary>The functions of <see cref=\"Api\"/> for extensions that are machine code. No exception may pass that, so it waits until C has been left.</summary>",
        "static unsafe class NativeApi",
        "{",
        "    internal static readonly Dictionary<string, nint> All = new()",
        "    {",
        *(f'        ["{name}"] = (nint)(delegate* unmanaged<{", ".join([*types, result])}>)&{name},' for name, (result, types) in all.items()),
        "    };",
    ]
    for name, (result, types) in all.items():
        names = [chr(97 + n) for n in range(len(types))]
        call = f"Api.{name}({', '.join(names)});"
        lines += [
            "",
            "    [UnmanagedCallersOnly]",
            f"    static {result} {name}({', '.join(f'{t} {n}' for t, n in zip(types, names))})",
            "    {",
            f"        try {{ {'' if result == 'void' else 'return '}{call} }}",
            f"        catch (Exception error) {{ NativeExtension.Wait(error); {'' if result == 'void' else 'return 0; '}}}",
            "    }",
        ]
    return "\n".join([*lines, "}"]) + "\n"


all = functions()
old = []
for path, text in ((CAPI / "c/native_api.c", in_c(all)), (CAPI / "c/weak.h", weak()), (CAPI / "c/missing.c", missing(all)), (CAPI / "NativeApi.g.cs", in_cs(all))):
    if "--check" not in sys.argv:
        path.write_text(text)
    elif not path.exists() or path.read_text() != text:
        old.append(path.name)
if old:
    sys.exit(f"{' and '.join(old)} do not fit the functions: run tools/generate-native-api.py")
print(f"{len(all)} functions")
