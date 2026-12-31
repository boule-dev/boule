// Functions of an extension that have the names of functions of Ruby, as gems have them for versions of Ruby without these

#include <ruby.h>

VALUE rb_big_plus(VALUE a, VALUE b) { return rb_sprintf("own plus of %"PRIsVALUE" and %"PRIsVALUE, a, b); }
VALUE rb_reg_nth_match(int n, VALUE match) { return rb_sprintf("own match %d", n); }
VALUE rb_ary_rotate(VALUE a, long n) { return rb_str_new_cstr("own rotate"); }

static VALUE all(VALUE self) { return rb_ary_new_from_args(3, rb_big_plus(INT2FIX(1), INT2FIX(2)), rb_reg_nth_match(3, Qnil), rb_ary_rotate(Qnil, 1)); }

static VALUE call(VALUE self, VALUE f) { return rb_funcall(f, rb_intern("call"), 0); }

void Init_own_names_test(void)
{
  VALUE m = rb_define_module("OwnNames");
  rb_define_singleton_method(m, "all", all, 0);
  rb_define_singleton_method(m, "call", call, 1);
}
