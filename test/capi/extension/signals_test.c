/* Calls of the system that another thread ends with a signal. Only for machine code: in IL, the C library is musl on top of .NET, which no signal reaches.
   signals_test.rb calls it */
#include <ruby.h>
#include <ruby/thread.h>
#include <errno.h>
#include <poll.h>

static int waits; /* whether a function has started */

static void *long_poll(void *ms)
{
  struct pollfd none = {-1};
  waits = 1;
  return (void *)(long)(poll(&none, 1, (int)(long)ms) < 0 ? errno : 0);
}
static VALUE wait_with_signal(VALUE self, VALUE ms) { waits = 0; return LONG2NUM((long)rb_thread_call_without_gvl(long_poll, (void *)NUM2LONG(ms), RUBY_UBF_IO, 0)); }
static VALUE poll_twice(VALUE self, VALUE ms)
{
  waits = 0;
  long first = (long)rb_thread_call_without_gvl2(long_poll, (void *)NUM2LONG(ms), RUBY_UBF_IO, 0);
  long second = (long)rb_thread_call_without_gvl2(long_poll, (void *)NUM2LONG(ms), RUBY_UBF_IO, 0); /* does not start */
  rb_thread_check_ints();
  return rb_ary_new_from_args(2, LONG2NUM(first), LONG2NUM(second));
}
static VALUE has_started(VALUE self) { return waits ? Qtrue : Qfalse; }

static VALUE variable(VALUE self, VALUE name) { char *p = getenv(StringValueCStr(name)); return p ? rb_utf8_str_new_cstr(p) : Qnil; }

void Init_signals_test(void)
{
  VALUE m = rb_define_module("SignalsTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(wait_with_signal, 1) F(poll_twice, 1) F(has_started, 0) F(variable, 1)
}
