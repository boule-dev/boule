/* TracePoints and event hooks, which are TracePoints as well. Part of boule.c */

#include <ruby/debug.h>

static const struct { rb_event_flag_t flag; const char *name; } traced_events[] = {
  {RUBY_EVENT_LINE, "line"}, {RUBY_EVENT_CLASS, "class"}, {RUBY_EVENT_END, "end"}, {RUBY_EVENT_CALL, "call"}, {RUBY_EVENT_RETURN, "return"},
  {RUBY_EVENT_C_CALL, "c_call"}, {RUBY_EVENT_C_RETURN, "c_return"}, {RUBY_EVENT_RAISE, "raise"}, {RUBY_EVENT_B_CALL, "b_call"}, {RUBY_EVENT_B_RETURN, "b_return"},
  {RUBY_EVENT_THREAD_BEGIN, "thread_begin"}, {RUBY_EVENT_THREAD_END, "thread_end"}, {RUBY_EVENT_FIBER_SWITCH, "fiber_switch"},
  {RUBY_EVENT_SCRIPT_COMPILED, "script_compiled"}, {RUBY_EVENT_RESCUE, "rescue"}
};

#define TRACED_EVENTS ((int)(sizeof traced_events / sizeof *traced_events))

/* What a TracePoint of C runs. It lives as long as the TracePoint, which has it in a variable */
struct trace {
  rb_event_flag_t events;
  void (*f)(VALUE, void *);
  void *data;
  VALUE thread; /* the only one, or nil */
  /* of an event hook, instead of f */
  rb_event_hook_func_t hook;
  VALUE hook_data, point;
  long place; /* in hook_points */
  int raw, removed;
  struct trace *next;
};
static void mark_trace(void *p)
{
  rb_gc_mark(((struct trace *)p)->thread);
  rb_gc_mark(((struct trace *)p)->hook_data);
}
static const rb_data_type_t trace_type = {"trace", {mark_trace, RUBY_DEFAULT_FREE}};

int boule_trace_event(void);
void boule_trace_arguments(VALUE *to);
static VALUE run_trace(RB_BLOCK_CALL_FUNC_ARGLIST(point, data))
{
  struct trace *t = (struct trace *)data;
  if (!(boule_trace_event() & t->events)) return Qnil;
  if (!t->hook) t->f(point, t->data);
  else if (!t->removed && t->raw) ((void (*)(VALUE, rb_trace_arg_t *))t->hook)(t->hook_data, rb_tracearg_from_tracepoint(point));
  else if (!t->removed) {
    VALUE of[3]; /* self, ID, class */
    boule_trace_arguments(of);
    t->hook(boule_trace_event(), t->hook_data, of[0], of[1], of[2]);
  }
  return Qnil;
}

static VALUE new_trace(VALUE thread, rb_event_flag_t events, struct trace **made)
{
  VALUE names[TRACED_EVENTS];
  int n = 0;
  for (int i = 0; i < TRACED_EVENTS; i++)
    if (events & traced_events[i].flag) names[n++] = ID2SYM(rb_intern(traced_events[i].name));
  if (!n) names[n++] = ID2SYM(rb_intern("script_compiled")); /* only events that Boule does not have, such as those of new objects. run_trace leaves this one out */
  struct trace *t;
  VALUE holder = TypedData_Make_Struct(rb_cObject, struct trace, &trace_type, t);
  t->events = events;
  t->thread = thread;
  t->hook_data = Qnil;
  VALUE point = rb_block_call(rb_path2class("TracePoint"), rb_intern("new"), n, names, run_trace, (VALUE)t);
  rb_ivar_set(point, rb_intern("trace of C"), holder);
  *made = t;
  return point;
}
/* NULL for a TracePoint of Ruby */
static struct trace *trace_of(VALUE point)
{
  if (!rb_obj_is_kind_of(point, rb_path2class("TracePoint"))) rb_raise(rb_eTypeError, "wrong argument type %s (expected tracepoint)", rb_obj_classname(point));
  VALUE holder = rb_attr_get(point, rb_intern("trace of C"));
  return NIL_P(holder) ? NULL : RTYPEDDATA_DATA(holder);
}

VALUE rb_tracepoint_new(VALUE thread, rb_event_flag_t events, void (*f)(VALUE, void *), void *data)
{
  if (!RTEST(thread)) thread = Qnil;
  else if (!RTEST(rb_obj_is_kind_of(thread, rb_cThread))) rb_raise(rb_eTypeError, "wrong argument type %s (expected VM/thread)", rb_obj_classname(thread));
  struct trace *t;
  VALUE point = new_trace(thread, events, &t);
  t->f = f;
  t->data = data;
  return point;
}
VALUE rb_tracepoint_enable(VALUE point)
{
  struct trace *t = trace_of(point);
  if (RTEST(rb_tracepoint_enabled_p(point))) return Qundef;
  VALUE options = rb_hash_new();
  rb_hash_aset(options, ID2SYM(rb_intern("target_thread")), t ? t->thread : Qnil);
  rb_funcallv_kw(point, rb_intern("enable"), 1, &options, RB_PASS_KEYWORDS);
  return Qundef;
}
VALUE rb_tracepoint_disable(VALUE point)
{
  trace_of(point);
  CALL(point, "disable", 0);
  return Qundef;
}
VALUE rb_tracepoint_enabled_p(VALUE point)
{
  trace_of(point);
  return CALL(point, "enabled?", 0);
}

/* ---- an event. Its rb_trace_arg_t is the TracePoint */

rb_trace_arg_t *rb_tracearg_from_tracepoint(VALUE point)
{
  boule_trace_event(); /* or an error outside of an event */
  return (rb_trace_arg_t *)point;
}
rb_event_flag_t rb_tracearg_event_flag(rb_trace_arg_t *t) { return boule_trace_event(); }
VALUE boule_trace_value(int what);
#define TRACED_VALUE(function, what) VALUE function(rb_trace_arg_t *t) { return boule_trace_value(what); }
TRACED_VALUE(rb_tracearg_event, 0)
TRACED_VALUE(rb_tracearg_lineno, 1)
TRACED_VALUE(rb_tracearg_path, 2)
TRACED_VALUE(rb_tracearg_method_id, 3)
TRACED_VALUE(rb_tracearg_callee_id, 4)
TRACED_VALUE(rb_tracearg_defined_class, 5)
TRACED_VALUE(rb_tracearg_self, 6)
TRACED_VALUE(rb_tracearg_return_value, 7)
TRACED_VALUE(rb_tracearg_raised_exception, 8)
#define TRACED(function, name) VALUE function(rb_trace_arg_t *t) { return CALL((VALUE)t, #name, 0); }
TRACED(rb_tracearg_parameters, parameters)
TRACED(rb_tracearg_binding, binding)
TRACED(rb_tracearg_eval_script, eval_script)
TRACED(rb_tracearg_instruction_sequence, instruction_sequence)
VALUE rb_tracearg_object(rb_trace_arg_t *t) { rb_raise(rb_eRuntimeError, "not supported by this event"); }

/* ---- event hooks. Each extension knows only its own */

static struct trace *hooks;
static VALUE hook_points;
static void add_hook(VALUE thread, rb_event_hook_func_t f, rb_event_flag_t events, VALUE data, int flags)
{
  struct trace *t;
  VALUE point = new_trace(thread, events, &t);
  t->hook = f;
  t->hook_data = data;
  t->raw = flags & RUBY_EVENT_HOOK_FLAG_RAW_ARG;
  t->point = point;
  t->next = hooks;
  hooks = t;
  if (!hook_points) {
    rb_gc_register_address(&hook_points);
    hook_points = rb_ary_new();
  }
  t->place = 0;
  while (RTEST(rb_ary_entry(hook_points, t->place))) t->place++;
  rb_ary_store(hook_points, t->place, point);
  rb_tracepoint_enable(point);
}
/* thread: 0 for the hooks of any thread and of all */
static int remove_hooks(VALUE thread, rb_event_hook_func_t f, VALUE data)
{
  int n = 0;
  for (struct trace **at = &hooks; *at;) {
    struct trace *t = *at;
    if ((f && t->hook != f) || (thread && t->thread != thread) || (data != Qundef && t->hook_data != data)) {
      at = &t->next;
      continue;
    }
    *at = t->next;
    t->removed = 1;
    rb_tracepoint_disable(t->point);
    rb_ary_store(hook_points, t->place, Qnil);
    n++;
  }
  return n;
}
void rb_add_event_hook(rb_event_hook_func_t f, rb_event_flag_t events, VALUE data) { add_hook(Qnil, f, events, data, 0); }
void rb_add_event_hook2(rb_event_hook_func_t f, rb_event_flag_t events, VALUE data, rb_event_hook_flag_t flags) { add_hook(Qnil, f, events, data, flags); }
void rb_thread_add_event_hook(VALUE thread, rb_event_hook_func_t f, rb_event_flag_t events, VALUE data) { add_hook(thread, f, events, data, 0); }
void rb_thread_add_event_hook2(VALUE thread, rb_event_hook_func_t f, rb_event_flag_t events, VALUE data, rb_event_hook_flag_t flags) { add_hook(thread, f, events, data, flags); }
int rb_remove_event_hook(rb_event_hook_func_t f) { return remove_hooks(0, f, Qundef); }
int rb_remove_event_hook_with_data(rb_event_hook_func_t f, VALUE data) { return remove_hooks(0, f, data); }
int rb_thread_remove_event_hook(VALUE thread, rb_event_hook_func_t f) { return remove_hooks(thread, f, Qundef); }
int rb_thread_remove_event_hook_with_data(VALUE thread, rb_event_hook_func_t f, VALUE data) { return remove_hooks(thread, f, data); }
