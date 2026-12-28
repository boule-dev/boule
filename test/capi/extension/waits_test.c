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
static void tell(void *c) { if (write(ends[1], c, 1)) return; }
static VALUE wait_with_function(VALUE self)
{
  waits = 0;
  void *r = rb_thread_call_without_gvl(until_told, "told", tell, "x");
  return r ? rb_str_new_cstr(r) : Qnil;
}
static VALUE wait_without_check(VALUE self)
{
  waits = 0;
  void *r = rb_thread_call_without_gvl2(until_told, "told", tell, "x");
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
  void *r = rb_thread_call_without_gvl(back_and_forth, (void *)NUM2LONG(n), tell, "x");
  return r ? rb_str_new_cstr(r) : Qnil;
}

static void *fails(void *x) { return (void *)(long)close(-1); }
static VALUE keeps_errno(VALUE self) { errno = 0; rb_thread_call_without_gvl(fails, 0, 0, 0); return INT2NUM(errno); }

static VALUE busy(VALUE self)
{
  waits = 1;
  for (long i = 0; i < 100000; i++) {
    rb_thread_check_ints();
    usleep(100);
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
  while (!done && ++n < 1000) rb_thread_call_without_gvl2(sets, &done, tell, "y");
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
  F(attributes, 1) F(eval_string, 1) F(each_of, 1) F(concat, 2) F(ancestors, 1) F(copy, 1) F(method_of, 2) F(sym_to_s, 1) F(big_cmp, 2) F(single_bit, 1)
  F(known_symbol, 1) F(locale, 0) F(fiber, 0) F(memory, 0) F(capacity, 2) F(timespec_of, 1) F(time_of, 3) F(error_of, 1)
}
