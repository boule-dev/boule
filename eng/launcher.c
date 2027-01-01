// The command boule, and the programs that `boule build` makes. It does what .NET's own launcher does for a program that has .NET beside it, and first sets what .NET
// reads only from the environment, and only when it starts. See "The launcher" in docs/architecture.md.
#define _GNU_SOURCE
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#include <windows.h>
#else
#include <dlfcn.h>
#include <unistd.h>
#endif
#ifdef __APPLE__
#include <mach-o/dyld.h>
#define HOST "libhostfxr.dylib"
#else
#define HOST "libhostfxr.so"
#endif

// The DLL to run, relative to this file. Launcher.cs writes others there, and finds the place by its content and size. Without volatile the compiler could use the
// path that it sees here
static volatile char program[1024] = "boule.dll";

// Both as in LaunchSettings.cs, which removes them, so that the program and others that it starts do not get them. Nobody else would write them with these zeros

// How much to allocate between two collections of the youngest generation: 16 MB. On arm64 .NET would take 6 MB at most if it does not know the size of the caches, as
// on Apple's processors, so that a program with more objects than that in use collects all the time
#define YOUNGEST "01000000"
// Not to compile the methods that have native code twice, first to count what they do and then for good: Boule's DLLs come with such counts
#define COUNT_COMPILED "00"

#ifdef _WIN32
static int chosen(const char *name) { return GetEnvironmentVariableA(name, NULL, 0) > 1; }
static void set(const char *name, const char *value) { SetEnvironmentVariableA(name, value); }
#else
static int chosen(const char *name) {
    const char *value = getenv(name);
    return value && *value;
}
static void set(const char *name, const char *value) { setenv(name, value, 1); }
#endif

#if defined __aarch64__ && defined __linux__
// If the system tells its size, .NET takes about half of the largest cache, which can be more
static long largest_cache(void) { // in KB
    long largest = 0;
    for (int i = 0; i < 10; i++) {
        char name[80], unit = 0;
        long size = 0;
        snprintf(name, sizeof name, "/sys/devices/system/cpu/cpu0/cache/index%d/size", i);
        FILE *file = fopen(name, "re");
        if (!file) continue;
        if (fscanf(file, "%ld%c", &size, &unit) == 2 && unit == 'M') size *= 1024;
        fclose(file);
        if (size > largest) largest = size;
    }
    return largest;
}
#endif

static void set_youngest(void) {
#if defined __aarch64__ && !defined _WIN32
    if (chosen("DOTNET_GCgen0size") || chosen("COMPlus_GCgen0size")) return;
#ifndef __APPLE__
    if (largest_cache() >= 32 * 1024) return;
#endif
    set("DOTNET_GCgen0size", YOUNGEST);
#endif
}

static void use_profile(void) {
    if (!chosen("DOTNET_TieredPGO_InstrumentOnlyHotCode") && !chosen("COMPlus_TieredPGO_InstrumentOnlyHotCode"))
        set("DOTNET_TieredPGO_InstrumentOnlyHotCode", COUNT_COMPILED);
}

#ifdef _WIN32
#define PLACES 32768 // the longest path that Windows has

// The C library of MinGW would replace * and ? in the arguments by names of files
int _dowildcard = 0;

static int fail(const wchar_t *what, const wchar_t *why) {
    fwprintf(stderr, L"%ls: %ls\n", what, why);
    return 1;
}

int wmain(int count, const wchar_t **arguments) {
    static wchar_t self[PLACES], path[PLACES + sizeof program], dll[PLACES], root[PLACES], host[PLACES + 16], relative[sizeof program];
    char bytes[sizeof program];
    for (size_t i = 0; i < sizeof program; i++) bytes[i] = program[i];
    DWORD size = GetModuleFileNameW(NULL, self, PLACES);
    if (!size || size >= PLACES) return fail(arguments[0], L"cannot find its own file");
    MultiByteToWideChar(CP_UTF8, 0, bytes, -1, relative, sizeof program);
    wcscpy(path, self);
    wcscpy(wcsrchr(path, L'\\') + 1, relative);
    size = GetFullPathNameW(path, PLACES, dll, NULL);
    if (!size || size >= PLACES || GetFileAttributesW(dll) == INVALID_FILE_ATTRIBUTES) return fail(path, L"this file is missing, which the program consists of");
    wcscpy(root, dll);
    *wcsrchr(root, L'\\') = 0;
    wcscpy(host, root);
    wcscat(host, L"\\hostfxr.dll");
    HMODULE library = LoadLibraryExW(host, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!library) return fail(host, L"cannot load .NET");
    int (*run)(int, const wchar_t **, const wchar_t *, const wchar_t *, const wchar_t *) = (void *)GetProcAddress(library, "hostfxr_main_startupinfo");
    if (!run) return fail(host, L"cannot start .NET");
    use_profile();
    return run(count, arguments, self, root, dll);
}
#else
static int fail(const char *what, const char *why) {
    fprintf(stderr, "%s: %s\n", what, why);
    return 1;
}

int main(int count, const char **arguments) {
    char found[PATH_MAX], self[PATH_MAX], dll[PATH_MAX + sizeof program], root[sizeof dll], host[sizeof dll + sizeof HOST];
#ifdef __APPLE__
    uint32_t size = sizeof found;
    if (_NSGetExecutablePath(found, &size) != 0) return fail(arguments[0], "its path is too long");
#else
    strcpy(found, "/proc/self/exe");
#endif
    if (!realpath(found, self)) return fail(arguments[0], "cannot find its own file");
    int directory = strrchr(self, '/') + 1 - self;
    char relative[sizeof program];
    for (size_t i = 0; i < sizeof program; i++) relative[i] = program[i];
    snprintf(root, sizeof root, "%.*s%s", directory, self, relative);
    if (!realpath(root, dll)) return fail(root, "this file is missing, which the program consists of");
    strcpy(root, dll);
    *strrchr(root, '/') = 0;
    snprintf(host, sizeof host, "%s/" HOST, root);
    void *library = dlopen(host, RTLD_LAZY | RTLD_LOCAL);
    if (!library) return fail("cannot load .NET", dlerror());
    int (*run)(int, const char **, const char *, const char *, const char *) = dlsym(library, "hostfxr_main_startupinfo");
    if (!run) return fail("cannot start .NET", dlerror());
    set_youngest();
    use_profile();
    return run(count, arguments, self, root, dll);
}
#endif
