/* Compiled into every extension that is machine code: how C# enters it, and how an error of Ruby leaves it. Neither longjmp nor an exception may pass functions
   of the other side. So C# keeps the exception and says that it waits, the function of the API jumps to where C was entered, and C# throws it again there. */
#include <ruby.h>
#include <setjmp.h>
#include "native.h"

__thread int boule_error_waits;

#ifdef _WIN32
/* The longjmp of Windows looks at each function on the way and at the buffer, and ends a program that it does not like, such as one without information about its
   functions. This one, which Ruby uses there as well, only sets registers. So it also has to drop what the processor itself keeps about the calls in between */
struct place { void *registers[5]; unsigned long long calls; };
static inline unsigned long long kept_calls(void)
{
  unsigned long long at = 0;
  __asm__ volatile("rdsspq %0" : "+r"(at)); /* does nothing if the processor or the program keeps none */
  return at;
}
#define SET(place) ((place).calls = kept_calls(), __builtin_setjmp((place).registers))
static __attribute__((noreturn)) void jump(struct place *to)
{
  unsigned long long at = kept_calls();
  for (unsigned long long n = at ? (to->calls - at) / 8 : 0, part; n; n -= part) {
    part = n < 255 ? n : 255;
    __asm__ volatile("incsspq %0" : : "r"(part));
  }
  __builtin_longjmp(to->registers, 1);
}
#else
struct place { jmp_buf buffer; };
#ifdef _setjmp /* without the signal mask, which nothing changes */
#define SET(place) _setjmp((place).buffer)
#else
#define SET(place) setjmp((place).buffer)
#endif
#define jump(to) longjmp((to)->buffer, 1)
#endif
static __thread struct place *entered;
static __thread struct place *leave_to; /* in another extension */

void boule_let_wait(void) { boule_error_waits = 1; }

/* An extension can call functions of another one, which has its own variables for all this. C# has entered only the first. So it asks that one where it was entered,
   and tells all of them that an error waits, because any can be the next to return from the API. Without a place, none waits any more. */
void *boule_entered(void) { return entered; }
void boule_wait_for(void *place)
{
  leave_to = place;
  boule_error_waits = place != 0;
}

void boule_leave_c(void)
{
  struct place *to = leave_to ? leave_to : entered;
  leave_to = 0;
  boule_error_waits = 0;
  jump(to);
}

#define ENTER(call) \
  struct place here, *outer = entered; \
  VALUE result = Qnil; \
  *failed = 0; \
  entered = &here; \
  if (SET(here)) { \
    entered = outer; \
    *failed = 1; \
    return Qnil; \
  } \
  call; \
  entered = outer; \
  return result;

#ifdef _WIN32 /* what C# looks up. An extension need not name these itself, and may have a .def file that names only its Init_ */
__asm__(".section .drectve,\"yn\"\n\t.ascii \" -export:boule_functions,data -export:boule_start -export:boule_let_wait -export:boule_enter_method"
        " -export:boule_enter_block -export:boule_enter_any -export:boule_enter_data\"\n\t.text");
#endif

VALUE boule_call_method(void *f, int arity, int argc, const VALUE *a, VALUE self);
VALUE boule_call_any(void *f, int n, const VALUE *a);
VALUE boule_call_block(rb_block_call_func_t f, VALUE yielded, VALUE data, int argc, const VALUE *argv, VALUE block);

VALUE boule_enter_method(void *f, int arity, int argc, const VALUE *a, VALUE self, int *failed) { ENTER(result = boule_call_method(f, arity, argc, a, self)) }
VALUE boule_enter_block(void *f, VALUE yielded, VALUE data, int argc, const VALUE *a, VALUE block, int *failed)
{
  ENTER(result = boule_call_block((rb_block_call_func_t)f, yielded, data, argc, a, block))
}
VALUE boule_enter_any(void *f, int n, const VALUE *a, int *failed) { ENTER(result = boule_call_any(f, n, a)) }
VALUE boule_enter_data(void (*f)(void *), void *data, int *failed) { ENTER(f(data)) }
