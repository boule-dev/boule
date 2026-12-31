/* Calls of the system that another thread ends with a signal. Only for machine code: in IL, the C library is musl on top of .NET, which no signal reaches.
   signals_test.rb calls it */
#include <ruby.h>
#include <ruby/thread.h>
#include <errno.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <sys/select.h>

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
/* rb_fd_select is only the function of the system. Its numbers of files are those of Ruby in machine code */
static VALUE select_file(VALUE self, VALUE file)
{
  int n = NUM2INT(file);
  struct timeval now = {0};
  rb_fdset_t set, writes;
  rb_fd_init(&set);
  rb_fd_init(&writes);
  rb_fd_set(n, &set);
  int result = rb_fd_select(n + 1, &set, &writes, NULL, &now);
  VALUE v = rb_ary_new_from_args(3, INT2NUM(result), rb_fd_isset(n, &set) ? Qtrue : Qfalse, rb_fd_max(&writes) == n + 1 ? Qtrue : Qfalse);
  rb_fd_term(&set);
  rb_fd_term(&writes);
  return v;
}
static VALUE has_started(VALUE self) { return waits ? Qtrue : Qfalse; }

static VALUE variable(VALUE self, VALUE name) { char *p = getenv(StringValueCStr(name)); return p ? rb_utf8_str_new_cstr(p) : Qnil; }

/* snprintf in a handler, which can interrupt any code */
static volatile int handled;
static pthread_t receiver;
static void on_signal(int number)
{
  char text[500];
  handled += snprintf(text, sizeof text, "%d %f %s", 7, 1e200, "x") > 200 && text[0] == '7';
}
static VALUE handle(VALUE self) { signal(SIGUSR2, on_signal); receiver = pthread_self(); return Qnil; }
static VALUE send_signal(VALUE self) { return INT2NUM(pthread_kill(receiver, SIGUSR2)); }
static VALUE handled_all(VALUE self) { return INT2NUM(handled); }

void Init_signals_test(void)
{
  VALUE m = rb_define_module("SignalsTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(wait_with_signal, 1) F(poll_twice, 1) F(has_started, 0) F(select_file, 1) F(variable, 1) F(handle, 0) F(send_signal, 0) F(handled_all, 0)
}
