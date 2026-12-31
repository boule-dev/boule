/* What ruby/win32.h declares, for descriptors, handles and signals. windows_test.rb calls it, only on Windows */
#include <ruby.h>
#include <ruby/io.h>
#include <errno.h>
#include <signal.h>
#include <unistd.h>

static VALUE result(int n) { return rb_ary_new_from_args(2, INT2NUM(n), INT2NUM(n < 0 ? errno : 0)); }

static VALUE close_number(VALUE self, VALUE file) { return result(close(NUM2INT(file))); }
static VALUE handle_of(VALUE self, VALUE file) { return LL2NUM(rb_w32_get_osfhandle(NUM2INT(file))); }
static VALUE unwrap(VALUE self, VALUE file) { return result(rb_w32_unwrap_io_handle(NUM2INT(file))); }
static VALUE wrap(VALUE self, VALUE handle) { return INT2NUM(rb_w32_wrap_io_handle((HANDLE)NUM2LL(handle), O_RDWR | O_BINARY)); }
static VALUE is_socket(VALUE self, VALUE file) { return rb_w32_is_socket(NUM2INT(file)) ? Qtrue : Qfalse; }

static VALUE is_open(VALUE self, VALUE handle) { DWORD flags; return GetHandleInformation((HANDLE)NUM2LL(handle), &flags) ? Qtrue : Qfalse; }

/* The system's own functions, which know nothing about descriptors */
static VALUE send_to_socket(VALUE self, VALUE handle, VALUE text)
{
  DWORD n = 0;
  WSABUF part = {RSTRING_LEN(text), RSTRING_PTR(text)};
  return WSASend((SOCKET)NUM2LL(handle), &part, 1, &n, 0, NULL, NULL) ? Qnil : UINT2NUM(n);
}
static VALUE send_to_handle(VALUE self, VALUE handle, VALUE text)
{
  DWORD n = 0;
  return WriteFile((HANDLE)NUM2LL(handle), RSTRING_PTR(text), RSTRING_LEN(text), &n, NULL) ? UINT2NUM(n) : Qnil;
}
static VALUE close_handle(VALUE self, VALUE handle) { return CloseHandle((HANDLE)NUM2LL(handle)) ? Qtrue : Qfalse; }

static VALUE send_signal(VALUE self, VALUE process, VALUE signal) { errno = 0; return result(kill(NUM2INT(process), NUM2INT(signal))); }

/* pg waits this way. CRuby exports it, but no header has it. Gives the number of the event, and that after the last one if another thread wants something */
int rb_w32_wait_events(HANDLE *events, int n, DWORD timeout);
static VALUE wait_events(VALUE self, VALUE is_set, VALUE ms)
{
  HANDLE events[2] = {CreateEvent(NULL, TRUE, FALSE, NULL), CreateEvent(NULL, TRUE, RTEST(is_set), NULL)};
  int n = rb_w32_wait_events(events, 2, NUM2INT(ms));
  CloseHandle(events[0]);
  CloseHandle(events[1]);
  rb_thread_check_ints();
  return INT2NUM(n);
}

void Init_windows_test(void)
{
  VALUE m = rb_define_module("WindowsTest");
  rb_define_singleton_method(m, "close_number", close_number, 1);
  rb_define_singleton_method(m, "handle_of", handle_of, 1);
  rb_define_singleton_method(m, "unwrap", unwrap, 1);
  rb_define_singleton_method(m, "wrap", wrap, 1);
  rb_define_singleton_method(m, "socket?", is_socket, 1);
  rb_define_singleton_method(m, "open?", is_open, 1);
  rb_define_singleton_method(m, "send_to_socket", send_to_socket, 2);
  rb_define_singleton_method(m, "send_to_handle", send_to_handle, 2);
  rb_define_singleton_method(m, "close_handle", close_handle, 1);
  rb_define_singleton_method(m, "wait_events", wait_events, 2);
  rb_define_singleton_method(m, "send_signal", send_signal, 2);
}
