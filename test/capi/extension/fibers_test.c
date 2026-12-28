/* For fibers_test.rb: functions that call Ruby code, which lets other Fibers run */
#include <ruby.h>

static VALUE times(VALUE self, VALUE n)
{
  for (long i = 0; i < NUM2LONG(n); i++) rb_yield(LONG2NUM(i));
  return n;
}
static VALUE call(VALUE self, VALUE f, VALUE x) { return rb_funcall(f, rb_intern("call"), 1, x); }
static VALUE plus(VALUE self, VALUE a, VALUE b) { return LONG2NUM(NUM2LONG(a) + NUM2LONG(b)); }

static VALUE body(VALUE f) { return rb_funcall(f, rb_intern("call"), 0); }
static VALUE after_error(VALUE f, VALUE e) { return rb_ary_new_from_args(2, ID2SYM(rb_intern("rescued")), rb_funcall(e, rb_intern("message"), 0)); }
static VALUE at_end(VALUE f) { return rb_funcall(f, rb_intern("call"), 0); }
static VALUE rescues(VALUE self, VALUE f) { return rb_rescue2(body, f, after_error, f, rb_eStandardError, (VALUE)0); }
static VALUE ensures(VALUE self, VALUE f, VALUE last) { return rb_ensure(body, f, at_end, last); }
static VALUE protects(VALUE self, VALUE f)
{
  int state;
  VALUE v = rb_protect(body, f, &state);
  if (!state) return v;
  rb_set_errinfo(Qnil);
  return ID2SYM(rb_intern("protected"));
}
static VALUE fails(VALUE self, VALUE message) { rb_raise(rb_eArgError, "%s", StringValueCStr(message)); }

/* Objects that only C holds while other Fibers run */
static VALUE holds(VALUE self, VALUE f)
{
  VALUE s = rb_str_new_cstr("only C has this"), a = rb_ary_new_from_args(1, rb_str_dup(s));
  body(f);
  return rb_ary_push(a, s);
}

void Init_fibers_test(void)
{
  VALUE m = rb_define_module("FibersTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(times, 1) F(call, 2) F(plus, 2) F(rescues, 1) F(ensures, 2) F(protects, 1) F(fails, 1) F(holds, 1)
}
