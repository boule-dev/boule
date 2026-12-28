/* Only for extensions that are machine code. In IL an exception of .NET passes the functions of C by itself. */
struct boule_function {
  const char *name;
  void *address; /* from C#, when the extension is loaded */
};
extern struct boule_function boule_functions[];

extern __thread int boule_error_waits;
void boule_leave_c(void) __attribute__((noreturn));
#define CHECK if (__builtin_expect(boule_error_waits, 0)) boule_leave_c();
