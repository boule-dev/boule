// The command boule, and the programs that `boule build` makes, on Linux and macOS with arm64. It does what .NET's own launcher does for a program that has .NET
// beside it, and first tells the garbage collector how much to allocate between two collections of the youngest generation: 16 MB. .NET would take 6 MB at most on
// Apple's processors, so that a program with more objects than that in use collects all the time. .NET reads this only from the environment, and only when it starts.
// See "The launcher" in docs/architecture.md.
#define _GNU_SOURCE
#include <dlfcn.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#ifdef __APPLE__
#include <mach-o/dyld.h>
#define HOST "libhostfxr.dylib"
#else
#define HOST "libhostfxr.so"
#endif

// The DLL to run, relative to this file. Launcher.cs writes others there, and finds the place by its content and size. Without volatile the compiler could use the
// path that it sees here
static volatile char program[1024] = "boule.dll";

// As in LaunchSettings.cs, which removes it, so that the program and others that it starts do not get it. Nobody else would write it with that zero
#define YOUNGEST "01000000"

static int chosen(const char *name) {
    const char *value = getenv(name);
    return value && *value;
}

#ifndef __APPLE__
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
    if (chosen("DOTNET_GCgen0size") || chosen("COMPlus_GCgen0size")) return;
#ifndef __APPLE__
    if (largest_cache() >= 32 * 1024) return;
#endif
    setenv("DOTNET_GCgen0size", YOUNGEST, 1);
}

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
    return run(count, arguments, self, root, dll);
}
