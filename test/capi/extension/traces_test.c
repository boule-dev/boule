// TracePoints and event hooks of C, and threads that C starts
#include <ruby.h>
#include <ruby/debug.h>
#include <ruby/thread.h>

static VALUE seen;
static VALUE only; // the path whose events count

static VALUE get(VALUE (*f)(rb_trace_arg_t *), rb_trace_arg_t *t)
{
  int state = 0;
  VALUE v = rb_protect((VALUE (*)(VALUE))f, (VALUE)t, &state);
  if (!state) return v;
  v = rb_funcall(rb_errinfo(), rb_intern("message"), 0);
  rb_set_errinfo(Qnil);
  return v;
}

static void on_event(VALUE point, void *data)
{
  rb_trace_arg_t *t = rb_tracearg_from_tracepoint(point);
  VALUE path = rb_tracearg_path(t);
  if (NIL_P(path) || !RTEST(rb_str_equal(path, only))) return;
  VALUE e = rb_ary_new3(6, (VALUE)data, rb_tracearg_event(t), UINT2NUM(rb_tracearg_event_flag(t)), rb_tracearg_lineno(t), rb_tracearg_method_id(t), rb_tracearg_callee_id(t));
  rb_ary_push(e, rb_tracearg_defined_class(t));
  VALUE self = rb_tracearg_self(t); // nil in Boule while an error is raised, but asking must not raise another
  if (!(rb_tracearg_event_flag(t) & (RUBY_EVENT_RAISE | RUBY_EVENT_RESCUE))) rb_ary_push(e, rb_funcall(self, rb_intern("class"), 0));
  rb_ary_push(e, get(rb_tracearg_return_value, t));
  rb_ary_push(e, get(rb_tracearg_raised_exception, t));
  rb_ary_push(e, get(rb_tracearg_object, t));
  rb_ary_push(seen, e);
}
static VALUE new_point(VALUE s, VALUE events, VALUE data, VALUE thread) { return rb_tracepoint_new(thread, NUM2UINT(events), on_event, (void *)data); }
static VALUE enable(VALUE s, VALUE p) { return rb_tracepoint_enable(p) == Qundef ? ID2SYM(rb_intern("undef")) : Qtrue; }
static VALUE disable(VALUE s, VALUE p) { return rb_tracepoint_disable(p) == Qundef ? ID2SYM(rb_intern("undef")) : Qtrue; }
static VALUE enabled(VALUE s, VALUE p) { return rb_tracepoint_enabled_p(p); }
static VALUE outside(VALUE s, VALUE p) { return rb_tracearg_event(rb_tracearg_from_tracepoint(p)); }
static VALUE seen_now(VALUE s) { VALUE v = seen; seen = rb_ary_new(); return v; }
static VALUE set_path(VALUE s, VALUE path) { return only = path; }

static void on_hook(rb_event_flag_t event, VALUE data, VALUE self, ID method, VALUE c)
{
  VALUE e = rb_ary_new3(3, data, UINT2NUM(event), rb_obj_class(self));
  if (event & (RUBY_EVENT_C_CALL | RUBY_EVENT_C_RETURN)) {
    rb_ary_push(e, method ? ID2SYM(method) : Qnil);
    rb_ary_push(e, c ? c : Qnil);
  }
  rb_ary_push(seen, e);
}
static void on_raw_hook(VALUE data, rb_trace_arg_t *t) { rb_ary_push(seen, rb_ary_new3(3, data, rb_tracearg_event(t), rb_tracearg_method_id(t))); }
static VALUE hook(VALUE s, VALUE events, VALUE data) { rb_add_event_hook(on_hook, NUM2UINT(events), data); return Qnil; }
static VALUE raw_hook(VALUE s, VALUE events, VALUE data) { rb_add_event_hook2((rb_event_hook_func_t)on_raw_hook, NUM2UINT(events), data, RUBY_EVENT_HOOK_FLAG_SAFE | RUBY_EVENT_HOOK_FLAG_RAW_ARG); return Qnil; }
static VALUE thread_hook(VALUE s, VALUE thread, VALUE events, VALUE data) { rb_thread_add_event_hook(thread, on_hook, NUM2UINT(events), data); return Qnil; }
static VALUE unhook(VALUE s) { return INT2FIX(rb_remove_event_hook(on_hook)); }
static VALUE unhook_raw(VALUE s) { return INT2FIX(rb_remove_event_hook((rb_event_hook_func_t)on_raw_hook)); }
static VALUE unhook_data(VALUE s, VALUE data) { return INT2FIX(rb_remove_event_hook_with_data(on_hook, data)); }
static VALUE unhook_thread(VALUE s, VALUE thread) { return INT2FIX(rb_thread_remove_event_hook(thread, on_hook)); }

struct work { long n; VALUE to; };
static VALUE in_thread(void *p)
{
  struct work *w = p;
  long sum = 0;
  for (long i = 1; i <= w->n; i++) sum += i;
  if (w->n < 0) rb_raise(rb_eArgError, "negative");
  rb_ary_push(w->to, LONG2NUM(sum));
  rb_thread_wait_for((struct timeval){0, 1000});
  VALUE to = w->to;
  xfree(w);
  return rb_ary_new3(2, rb_thread_current(), to);
}
static VALUE thread(VALUE s, VALUE n, VALUE to)
{
  struct work *w = ALLOC(struct work);
  w->n = NUM2LONG(n), w->to = to;
  return rb_thread_create(in_thread, w);
}

static VALUE is_singleton(VALUE s, VALUE c) { return RB_FL_TEST(c, RUBY_FL_SINGLETON) ? Qtrue : Qfalse; }

void Init_traces_test(void)
{
  VALUE m = rb_define_module("TracesTest");
  rb_gc_register_address(&seen);
  rb_gc_register_address(&only);
  seen = rb_ary_new();
#define D(name, f, n) rb_define_module_function(m, name, f, n);
  D("new", new_point, 3) D("enable", enable, 1) D("disable", disable, 1) D("enabled", enabled, 1) D("outside", outside, 1) D("seen", seen_now, 0) D("path=", set_path, 1)
  D("hook", hook, 2) D("raw_hook", raw_hook, 2) D("thread_hook", thread_hook, 3) D("unhook", unhook, 0) D("unhook_raw", unhook_raw, 0) D("unhook_data", unhook_data, 1)
  D("unhook_thread", unhook_thread, 1) D("thread", thread, 2) D("singleton", is_singleton, 1)
}
