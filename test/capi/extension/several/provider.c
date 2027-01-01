/* Its functions are for user.c, another extension. */
#include <ruby.h>

int provider_number = 5;
int provider_went_on;

int same_name(void) { return 1; }

static VALUE call_same(VALUE self) { return INT2FIX(same_name()); }

VALUE provider_call(VALUE receiver, const char *name)
{
  VALUE r = rb_funcall(receiver, rb_intern(name), 0);
  provider_went_on++;
  return r;
}

VALUE provider_yield(int n)
{
  VALUE all = rb_ary_new();
  for (int i = 0; i < n; i++) rb_ary_push(all, rb_yield(INT2FIX(i)));
  provider_went_on++;
  return all;
}

VALUE provider_protect(VALUE (*f)(VALUE), VALUE arg)
{
  int state = 0;
  VALUE r = rb_protect(f, arg, &state);
  if (!state) return rb_ary_new_from_args(2, ID2SYM(rb_intern("fine")), r);
  VALUE error = rb_errinfo();
  rb_set_errinfo(Qnil);
  return rb_ary_new_from_args(2, ID2SYM(rb_intern("failed")), error);
}

static VALUE count(VALUE counts) { return rb_ary_push(counts, INT2FIX(1)); }

VALUE provider_ensure(VALUE (*f)(VALUE), VALUE arg, VALUE counts) { return rb_ensure(f, arg, count, counts); }

static VALUE rescued(VALUE text, VALUE error) { return rb_str_plus(text, rb_funcall(error, rb_intern("message"), 0)); }

VALUE provider_rescue(VALUE (*f)(VALUE), VALUE arg) { return rb_rescue(f, arg, rescued, rb_str_new_cstr("rescued: ")); }

static const rb_data_type_t type = {"provided", {0, RUBY_DEFAULT_FREE}};

static VALUE make(VALUE self, VALUE n)
{
  int *p;
  VALUE made = TypedData_Make_Struct(rb_path2class("Provider::Data"), int, &type, p);
  *p = NUM2INT(n);
  return made;
}

int *provider_data(VALUE v) { return rb_check_typeddata(v, &type); }

void Init_provider(void)
{
  VALUE m = rb_define_module("Provider");
  rb_undef_alloc_func(rb_define_class_under(m, "Data", rb_cObject));
  rb_define_module_function(m, "same", call_same, 0);
  rb_define_module_function(m, "make", make, 1);
}
