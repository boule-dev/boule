"""Writes what stands between the machine code of a C extension and the functions of Boule.CApi.Api:
src/Boule.CApi/c/native_api.c, a function of C for each that calls C# through a pointer, and src/Boule.CApi/NativeApi.g.cs, what these pointers lead to.

    python3 tools/generate-native-api.py [--check]

Run this after adding a function to Api. With --check it only says whether that was forgotten."""
import pathlib, re, sys

CAPI = pathlib.Path(__file__).resolve().parents[1] / "src/Boule.CApi"
SIGNATURE = re.compile(r"^    public static (?!unsafe|partial|class)(\w+) (\w+)\(([^)]*)\)", re.M)

OLD = {"rb_get_alloc_func"}  # c/methods.c has another one now, but extensions that are installed ask for this one


def functions():
    found = {}
    for file in sorted(CAPI.glob("Api*.cs")):
        if file.name == "ApiLibc.cs":  # only musl calls these
            continue
        for result, name, parameters in SIGNATURE.findall(file.read_text()):
            types = [p.split()[0] for p in parameters.split(",") if p.strip()]
            if name in found or not {result, *types} <= {"void", "int", "long", "double"}:
                sys.exit(f"{file.name}: {name} is there twice, or has types that C does not know")
            found[name] = (result, types)
    return dict(sorted(found.items()))


def in_c(all):
    lines = [
        "/* Made by tools/generate-native-api.py. Only for extensions that are machine code: the functions that are in C#. */",
        '#include "native.h"',
        "",
        "struct boule_function boule_functions[] = {",
        *(f'  {{"{name}"}},' for name in all),
        "  {0}",
        "};",
        "",
    ]
    for i, (name, (result, types)) in enumerate(all.items()):
        parameters = ", ".join(f"{t} {chr(97 + n)}" for n, t in enumerate(types)) or "void"
        call = f"(({result} (*)({', '.join(types) or 'void'}))boule_functions[{i}].address)({', '.join(chr(97 + n) for n in range(len(types)))})"
        weak = "__attribute__((weak)) " if name in OLD else ""
        lines.append(weak + (f"{result} {name}({parameters}) {{ {call}; CHECK }}" if result == "void" else f"{result} {name}({parameters}) {{ {result} r = {call}; CHECK return r; }}"))
    return "\n".join(lines) + "\n"


def in_cs(all):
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
for path, text in ((CAPI / "c/native_api.c", in_c(all)), (CAPI / "NativeApi.g.cs", in_cs(all))):
    if "--check" not in sys.argv:
        path.write_text(text)
    elif not path.exists() or path.read_text() != text:
        old.append(path.name)
if old:
    sys.exit(f"{' and '.join(old)} do not fit Api: run tools/generate-native-api.py")
print(f"{len(all)} functions")
