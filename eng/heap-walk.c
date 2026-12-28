// Finds all objects of the program, for ObjectSpace.each_object. .NET offers this only to a profiler: a library that it loads itself and that
// speaks COM. This one watches nothing, so it slows nothing down. HeapWalk.cs attaches it when a program first asks for objects.
//
// COM objects are pointers to tables of functions. Of the interfaces in .NET's corprof.h (ICorProfilerCallback3, ICorProfilerInfo15) only the
// places of the functions used here matter, and they never change: an interface that is out stays as it is.
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN // without COM, whose names are used here
#include <windows.h>
#else
#define _GNU_SOURCE // for dladdr
#include <dlfcn.h>
#endif
#include <stdbool.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

typedef int32_t result; // HRESULT
typedef struct { uint32_t a; uint16_t b, c; uint8_t d[8]; } guid;
typedef struct { void **functions; } object;

enum { ok = 0, no_interface = (int)0x80004002, no_memory = (int)0x8007000E, no_profiler = (int)0x80004005 };

static const guid unknown = { 0, 0, 0, { 0xC0, 0, 0, 0, 0, 0, 0, 0x46 } };
static const guid factory = { 1, 0, 0, { 0xC0, 0, 0, 0, 0, 0, 0, 0x46 } };
static const guid callback = { 0x176FBED1, 0xA55C, 0x4796, { 0x98, 0xCA, 0xA9, 0xDA, 0x0E, 0xF8, 0x83, 0xE7 } };
static const guid callback2 = { 0x8A8CC829, 0xCCF2, 0x49FE, { 0xBB, 0xAE, 0x0F, 0x02, 0x22, 0x28, 0x07, 0x1A } };
static const guid callback3 = { 0x4FD2ED52, 0x7731, 0x4B8D, { 0x94, 0x69, 0x03, 0xD2, 0xCC, 0x30, 0x86, 0xC5 } };
static const guid info15 = { 0xB446462D, 0xBD22, 0x41DD, { 0x87, 0x2D, 0xDC, 0x71, 0x4C, 0x49, 0xEB, 0x56 } };

static object *info; // ICorProfilerInfo15, once .NET has attached this

static bool same(const guid *a, const guid *b) { return memcmp(a, b, sizeof *a) == 0; }
static uint32_t count(object *self) { (void)self; return 1; } // these objects stay for good
static result nothing(void) { return ok; }                    // for events: nobody asked for any

static result start(object *self, object *given, void *data, uint32_t size) {
    (void)self, (void)data, (void)size;
    return ((result (*)(object *, const guid *, object **))given->functions[0])(given, &info15, &info);
}

static result as_callback(object *self, const guid *wanted, object **to) {
    bool known = same(wanted, &unknown) || same(wanted, &callback) || same(wanted, &callback2) || same(wanted, &callback3);
    *to = known ? self : NULL;
    return known ? ok : no_interface;
}

static result create(object *self, object *outer, const guid *wanted, object **to) {
    enum { attached = 80, functions = 83 }; // InitializeForAttach
    static void *table[functions];
    static object profiler = { table };
    (void)self, (void)outer;
    for (int i = 0; i < functions; i++) table[i] = (void *)nothing;
    table[0] = (void *)as_callback;
    table[1] = table[2] = (void *)count;
    table[attached] = (void *)start;
    return as_callback(&profiler, wanted, to);
}

static result as_factory(object *self, const guid *wanted, object **to) {
    bool known = same(wanted, &unknown) || same(wanted, &factory);
    *to = known ? self : NULL;
    return known ? ok : no_interface;
}

// .NET looks for these two by name
result DllGetClassObject(const guid *class, const guid *wanted, object **to) {
    static void *table[] = { (void *)as_factory, (void *)count, (void *)count, (void *)create, (void *)nothing };
    static object maker = { table };
    (void)class;
    return as_factory(&maker, wanted, to);
}
result DllCanUnloadNow(void) { return 1; } // S_FALSE

typedef struct { uintptr_t type; bool wanted; } known_type;
typedef struct {
    uintptr_t base;
    known_type *types; // a hash table, its size a power of 2
    size_t size, used;
    void **handles;
    size_t found, room;
    result error;
} walk;

static known_type *place_of(walk *w, uintptr_t type) {
    size_t at = (type >> 3) * 0x9E3779B1u;
    while (w->types[at & (w->size - 1)].type != 0 && w->types[at & (w->size - 1)].type != type) at++;
    return &w->types[at & (w->size - 1)];
}

static bool derives(walk *w, uintptr_t type) {
    if (type == w->base) return true;
    if (type == 0) return false;
    known_type *known = place_of(w, type);
    if (known->type != 0) return known->wanted;
    uintptr_t parent = 0, module;
    uint32_t token;
    result (*look)(object *, uintptr_t, uintptr_t *, uint32_t *, uintptr_t *, uint32_t, uint32_t *, uintptr_t *) = (void *)info->functions[41]; // GetClassIDInfo2
    bool wanted = look(info, type, &module, &token, &parent, 0, NULL, NULL) >= 0 && derives(w, parent);
    if (2 * (w->used + 1) > w->size) {
        known_type *old = w->types, *more = calloc(2 * w->size, sizeof *more);
        if (more == NULL) { w->error = no_memory; return false; }
        size_t before = w->size;
        w->types = more;
        w->size *= 2;
        for (size_t i = 0; i < before; i++)
            if (old[i].type != 0) *place_of(w, old[i].type) = old[i];
        free(old);
    }
    *place_of(w, type) = (known_type){ type, wanted };
    w->used++;
    return wanted;
}

// Every thread that runs .NET code stands still meanwhile. An object may move as soon as they go on, so it gets a handle here.
static int32_t visit(uintptr_t found, void *state) {
    walk *w = state;
    if (derives(w, *(uintptr_t *)found)) {
        if (w->found == w->room) {
            void **more = realloc(w->handles, 2 * w->room * sizeof *more);
            if (more == NULL) w->error = no_memory;
            else { w->handles = more; w->room *= 2; }
        }
        enum { weak = 1 };
        if (w->error == ok) w->error = ((result (*)(object *, uintptr_t, int32_t, void **))info->functions[108])(info, found, weak, &w->handles[w->found]); // CreateHandle
        if (w->error == ok) w->found++;
    }
    return w->error == ok;
}

// The path of this library, which .NET wants to know. In UTF-16 on Windows. Returns whether it is known.
bool boule_heap_walk_path(void *to, int32_t bytes) {
#ifdef _WIN32
    HMODULE here;
    DWORD room = bytes / sizeof(wchar_t), length;
    return GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (void *)boule_heap_walk_path, &here)
        && (length = GetModuleFileNameW(here, to, room)) > 0 && length < room;
#else
    Dl_info here;
    if (dladdr((void *)boule_heap_walk_path, &here) == 0 || strlen(here.dli_fname) >= (size_t)bytes) return false;
    strcpy(to, here.dli_fname);
    return true;
#endif
}

bool boule_can_walk(void) { return info != NULL; }

// Makes a weak handle for each object of a .NET class or one derived from it. boule_free_handles frees the list, not the handles, also after an error.
result boule_walk(uintptr_t base, void ***handles, intptr_t *found) {
    walk w = { .base = base, .size = 1024, .room = 1024 };
    w.types = calloc(w.size, sizeof *w.types);
    w.handles = malloc(w.room * sizeof *w.handles);
    result r = w.types == NULL || w.handles == NULL ? no_memory : info == NULL ? no_profiler
        : ((result (*)(object *, int32_t (*)(uintptr_t, void *), void *))info->functions[114])(info, visit, &w); // EnumerateGCHeapObjects
    free(w.types);
    *handles = w.handles;
    *found = (intptr_t)w.found;
    return r < 0 ? r : w.error;
}

void boule_free_handles(void **handles) { free(handles); }
