/* Compiled into every extension that is machine code: how C# enters it, and how an error of Ruby leaves it. Neither longjmp nor an exception may pass functions
   of the other side. So C# keeps the exception and says that it waits, the function of the API jumps to where C was entered, and C# throws it again there. */
#include <errno.h>
static int *errno_of_c(void) { return &errno; } /* in ruby.h, errno is a call of rb_errno_ptr */
#include <ruby.h>
#include <setjmp.h>
#include "native.h"

__thread int boule_error_waits;
static __thread jmp_buf *entered;

void boule_let_wait(void) { boule_error_waits = 1; }

void boule_leave_c(void)
{
  boule_error_waits = 0;
  longjmp(*entered, 1);
}

/* Without the signal mask, which nothing changes */
#ifndef _setjmp
#define _setjmp(buffer) setjmp(buffer)
#endif

#define ENTER(call) \
  jmp_buf here, *outer = entered; \
  VALUE result = Qnil; \
  *failed = 0; \
  entered = &here; \
  if (_setjmp(here)) { \
    entered = outer; \
    *failed = 1; \
    return Qnil; \
  } \
  call; \
  entered = outer; \
  return result;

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

int *rb_errno_ptr(void) { return errno_of_c(); }
