/* Functions that wait, and how other threads end them, and what pg and mysql2 need in addition to the other tests. waits_test.rb calls it */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/thread.h>
#include <errno.h>
#include <limits.h>
#include <time.h>
#include <unistd.h>

int rb_absint_singlebit_p(VALUE);

/* ---- without the GVL */

static int ends[2]; /* a pipe */
static int waits; /* whether a function has started */

static void *until_told(void *result)
{
  char c;
  waits = 1;
  return read(ends[0], &c, 1) == 1 && c == 'x' ? result : NULL;
}
static void tell_ruby(void *c) { if (write(ends[1], c, 1)) return; }
static VALUE wait_with_function(VALUE self)
{
  waits = 0;
  void *r = rb_thread_call_without_gvl(until_told, "told", tell_ruby, "x");
  return r ? rb_str_new_cstr(r) : Qnil;
}
static VALUE wait_without_check(VALUE self)
{
  waits = 0;
  void *r = rb_thread_call_without_gvl2(until_told, "told", tell_ruby, "x");
  return r ? rb_str_new_cstr(r) : Qnil;
}

static VALUE has_started(VALUE self) { return waits ? Qtrue : Qfalse; }

static void *in_ruby(void *n) { rb_yield(LONG2NUM((long)n)); return n; }
static void *back_and_forth(void *n)
{
  rb_thread_call_with_gvl(in_ruby, n);
  usleep(1000);
  rb_thread_call_with_gvl(in_ruby, (void *)((long)n + 1));
  return until_told("after");
}
static VALUE nested(VALUE self, VALUE n)
{
  void *r = rb_thread_call_without_gvl(back_and_forth, (void *)NUM2LONG(n), tell_ruby, "x");
  return r ? rb_str_new_cstr(r) : Qnil;
}

static void *fails(void *x) { return (void *)(long)close(-1); }
static VALUE keeps_errno(VALUE self) { errno = 0; rb_thread_call_without_gvl(fails, 0, 0, 0); return INT2NUM(errno); }

static VALUE busy(VALUE self)
{
  waits = 1;
  for (long i = 0; i < 10000; i++) {
    rb_thread_check_ints();
    usleep(1000);
  }
  return Qnil;
}

static VALUE start_over(VALUE self) { waits = 0; return Qnil; }

/* As a function that has to run, whatever is pending. Returns how often it was tried, up to 1000 */
static void *sets(void *c) { *(char *)c = 1; return NULL; }
static VALUE until_run(VALUE self)
{
  char done = 0;
  int n = 0;
  while (!done && ++n < 1000) rb_thread_call_without_gvl2(sets, &done, tell_ruby, "y");
  return done ? Qtrue : INT2NUM(n);
}
/* Does not let other threads run */
static VALUE hold(VALUE self, VALUE ms)
{
  waits = 1;
  struct timespec start, now;
  clock_gettime(CLOCK_MONOTONIC, &start);
  do clock_gettime(CLOCK_MONOTONIC, &now);
  while ((now.tv_sec - start.tv_sec) * 1000 + (now.tv_nsec - start.tv_nsec) / 1000000 < NUM2LONG(ms));
  return ID2SYM(rb_intern("result"));
}

/* ---- files */

static VALUE wait_for(VALUE self, VALUE io, VALUE events, VALUE timeout) { return rb_io_wait(io, events, timeout); }
static VALUE wait_for_descriptor(VALUE self, VALUE io, VALUE events, VALUE ms)
{
  struct timeval t = {NUM2LONG(ms) / 1000, NUM2LONG(ms) % 1000 * 1000};
  return INT2NUM(rb_wait_for_single_fd(rb_io_descriptor(io), NUM2INT(events), &t));
}

static VALUE wait_for_number(VALUE self, VALUE file, VALUE events, VALUE ms)
{
  struct timeval t = {0, NUM2LONG(ms) * 1000};
  errno = 0;
  int result = rb_wait_for_single_fd(NUM2INT(file), NUM2INT(events), &t);
  return rb_ary_new_from_args(2, INT2NUM(result), INT2NUM(result < 0 ? errno : 0));
}

/* ---- select. The numbers of files in three arrays or nil, and milliseconds or nil */

static int fill(rb_fdset_t *set, VALUE files, int max)
{
  rb_fd_init(set);
  for (long i = 0; !NIL_P(files) && i < RARRAY_LEN(files); i++) {
    int file = NUM2INT(rb_ary_entry(files, i));
    rb_fd_set(file, set);
    if (file >= max) max = file + 1;
  }
  return max;
}
static VALUE left(rb_fdset_t *set, VALUE files, int max)
{
  if (NIL_P(files)) return Qnil;
  VALUE a = rb_ary_new();
  for (int i = 0; i < max + 100; i++) if (rb_fd_isset(i, set)) rb_ary_push(a, INT2NUM(i));
  return a;
}
struct selecting { rb_fdset_t r, w, e; VALUE files[3]; int max; struct timeval t, *timeout; };
static VALUE selects(VALUE p)
{
  struct selecting *s = (struct selecting *)p;
  waits = 1;
  errno = 0;
  int n = rb_thread_fd_select(s->max, NIL_P(s->files[0]) ? NULL : &s->r, NIL_P(s->files[1]) ? NULL : &s->w, NIL_P(s->files[2]) ? NULL : &s->e, s->timeout);
  if (n < 0) return rb_ary_new_from_args(2, INT2NUM(n), INT2NUM(errno));
  return rb_ary_new_from_args(4, INT2NUM(n), left(&s->r, s->files[0], s->max), left(&s->w, s->files[1], s->max), left(&s->e, s->files[2], s->max));
}
static VALUE select_ends(VALUE p)
{
  struct selecting *s = (struct selecting *)p;
  rb_fd_term(&s->r);
  rb_fd_term(&s->w);
  rb_fd_term(&s->e);
  return Qnil;
}
static VALUE select_files(VALUE self, VALUE r, VALUE w, VALUE e, VALUE ms)
{
  struct selecting s = {.files = {r, w, e}};
  waits = 0;
  s.max = fill(&s.e, e, fill(&s.w, w, fill(&s.r, r, 0)));
  if (!NIL_P(ms)) {
    s.t.tv_sec = NUM2LONG(ms) / 1000;
    s.t.tv_usec = NUM2LONG(ms) % 1000 * 1000;
    s.timeout = &s.t;
  }
  return rb_ensure(selects, (VALUE)&s, select_ends, (VALUE)&s);
}
/* What the functions for sets do, without waiting */
static VALUE all_sets(VALUE self)
{
  static const int some[] = {0, 1, 31, 32, 63, 64, 1000, 1023, 1024, 1025, 5000, 70000};
  enum { count = sizeof(some) / sizeof(*some) };
  VALUE all = rb_ary_new();
  rb_fdset_t a, b;
  rb_fd_init(&a);
  rb_fd_init(&b);
#define SEE(set) rb_ary_push(all, rb_ary_new_from_args(2, INT2NUM(rb_fd_max(&set)), left(&set, Qtrue, 70100)))
  SEE(a);
  for (int i = 0; i < count; i++) rb_fd_set(some[i], &a);
  SEE(a);
  rb_fd_dup(&b, &a);
  for (int i = 0; i < count; i += 2) rb_fd_clr(some[i], &a);
  rb_fd_clr(100000, &a);
  SEE(a);
  SEE(b);
  rb_fd_copy(&b, rb_fd_ptr(&a), 1024);
  SEE(b);
  rb_fd_set(2000, &b);
  SEE(b);
  rb_fd_zero(&a);
  SEE(a);
  rb_fd_term(&a);
  rb_ary_push(all, INT2NUM(rb_fd_max(&a)));
  rb_ary_push(all, rb_fd_ptr(&a) ? Qfalse : Qtrue);
  rb_fd_term(&b);
  return all;
}
static VALUE select_none(VALUE self, VALUE n) { errno = 0; rb_fdset_t r; rb_fd_init(&r); struct timeval t = {0, 1000}; int v = rb_thread_fd_select(NUM2INT(n), &r, NULL, NULL, &t); int e = errno; rb_fd_term(&r); return rb_ary_new_from_args(2, INT2NUM(v), INT2NUM(v < 0 ? e : 0)); }
static VALUE wait_seconds(VALUE self, VALUE s) { waits = 1; rb_thread_wait_for(rb_time_timeval(s)); return Qnil; }
static VALUE sleep_seconds(VALUE self, VALUE s) { waits = 1; rb_thread_sleep(NUM2INT(s)); return Qnil; }
static VALUE sleep_forever(VALUE self) { waits = 1; rb_thread_sleep_forever(); return Qtrue; }

/* ---- the others */

static VALUE attributes(VALUE self, VALUE c) { rb_define_attr(c, "both", 1, 1); rb_define_attr(c, "reads", 1, 0); rb_define_attr(c, "writes", 0, 1); return c; }
static VALUE eval_string(VALUE self, VALUE s) { return rb_eval_string(StringValueCStr(s)); }
static VALUE each_of(VALUE self, VALUE a) { return rb_ary_each(a); }
static VALUE concat(VALUE self, VALUE a, VALUE b) { return rb_ary_concat(a, b); }
static VALUE ancestors(VALUE self, VALUE c) { return rb_mod_ancestors(c); }
static VALUE copy(VALUE self, VALUE o) { return rb_obj_dup(o); }
static VALUE method_of(VALUE self, VALUE o, VALUE name) { return rb_ary_new_from_args(2, rb_obj_method(o, name), INT2NUM(rb_obj_method_arity(o, rb_sym2id(name)))); }
static VALUE sym_to_s(VALUE self, VALUE s) { return rb_sym_to_s(s); }
static VALUE big_cmp(VALUE self, VALUE a, VALUE b) { return rb_big_cmp(a, b); }
static VALUE to_symbol(VALUE self, VALUE o) { return rb_to_symbol(o); }
static VALUE set_ivar(VALUE self, VALUE o) { return rb_ivar_set(o, rb_intern("@a"), INT2FIX(1)); }
static VALUE set_cvar(VALUE self, VALUE c) { rb_cvar_set(c, rb_intern("@@a"), INT2FIX(1)); return c; }
static VALUE with_keywords(VALUE self, VALUE o, VALUE h) { return rb_funcallv_kw(o, rb_intern("call"), 1, &h, RB_PASS_KEYWORDS); }
// Its free function calls Ruby
static void tells(void *p) { rb_funcall(rb_gv_get("$freed"), rb_intern("call"), 0); xfree(p); }
static const rb_data_type_t telling_type = {"telling", {0, tells, 0}, 0, 0, 0};
static VALUE telling(VALUE self) { return TypedData_Wrap_Struct(rb_cObject, &telling_type, xmalloc(8)); }
static VALUE yields(VALUE self) { VALUE v = rb_yield(Qnil); rb_str_new_cstr("x"); return v; }
static VALUE single_bit(VALUE self, VALUE n) { return rb_absint_singlebit_p(n) ? Qtrue : Qfalse; }
static VALUE known_symbol(VALUE self, VALUE s) { return rb_check_symbol_cstr(RSTRING_PTR(s), RSTRING_LEN(s), rb_enc_get(s)); }
static VALUE locale(VALUE self) { return rb_enc_from_encoding(rb_enc_from_index(rb_locale_encindex())); }
static VALUE fiber(VALUE self) { return rb_fiber_current(); }
static VALUE memory(VALUE self) { rb_gc_adjust_memory_usage(1000); rb_gc_adjust_memory_usage(-1000); return Qnil; }
static VALUE capacity(VALUE self, VALUE s, VALUE more)
{
  long n = NUM2LONG(more);
  rb_str_modify_expand(s, n);
  long room = rb_str_capacity(s);
  if (room < RSTRING_LEN(s) + n) return LONG2NUM(room);
  memset(RSTRING_PTR(s) + RSTRING_LEN(s), 'x', n);
  rb_str_set_len(s, RSTRING_LEN(s) + n);
  return s;
}
static VALUE timespec_of(VALUE self, VALUE t) { struct timespec s = rb_time_timespec(t); return rb_ary_new_from_args(2, LONG2NUM(s.tv_sec), LONG2NUM(s.tv_nsec)); }
static VALUE time_of(VALUE self, VALUE s, VALUE ns, VALUE offset)
{
  struct timespec t = {NUM2LONG(s), NUM2LONG(ns)};
  return rb_time_timespec_new(&t, NUM2INT(offset));
}
static VALUE error_of(VALUE self, VALUE s) { char *p = StringValueCStr(s); return rb_exc_new_cstr(rb_eArgError, p); }

void Init_waits_test(void)
{
  VALUE m = rb_define_module("WaitsTest");
  if (pipe(ends)) rb_sys_fail("pipe");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(wait_with_function, 0) F(wait_without_check, 0) F(has_started, 0) F(nested, 1) F(keeps_errno, 0) F(busy, 0) F(hold, 1) F(start_over, 0) F(until_run, 0)
  F(wait_for, 3) F(wait_for_descriptor, 3) F(wait_for_number, 3)
  F(select_files, 4) F(all_sets, 0) F(select_none, 1) F(wait_seconds, 1) F(sleep_seconds, 1) F(sleep_forever, 0)
  F(attributes, 1) F(eval_string, 1) F(each_of, 1) F(concat, 2) F(ancestors, 1) F(copy, 1) F(method_of, 2) F(sym_to_s, 1) F(big_cmp, 2) F(single_bit, 1)
  F(to_symbol, 1) F(set_ivar, 1) F(set_cvar, 1) F(with_keywords, 2) F(telling, 0) F(yields, 0)
  F(known_symbol, 1) F(locale, 0) F(fiber, 0) F(memory, 0) F(capacity, 2) F(timespec_of, 1) F(time_of, 3) F(error_of, 1)
}
