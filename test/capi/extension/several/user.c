/* Calls functions of provider.c, and of later.c, which is not loaded yet when this one is. */
#include <ruby.h>

extern int provider_number, provider_went_on;
VALUE provider_call(VALUE receiver, const char *name);
VALUE provider_yield(int n);
VALUE provider_protect(VALUE (*f)(VALUE), VALUE arg);
VALUE provider_ensure(VALUE (*f)(VALUE), VALUE arg, VALUE counts);
VALUE provider_rescue(VALUE (*f)(VALUE), VALUE arg);
int *provider_data(VALUE v);
VALUE later_raise(VALUE text);
void nobody_has_this(void);

static int went_on;

int same_name(void) { return 2; }

static VALUE call_same(VALUE self) { return INT2FIX(same_name()); }
static VALUE number(VALUE self) { return INT2FIX(provider_number++); }
static VALUE went(VALUE self) { return rb_ary_new_from_args(2, INT2FIX(provider_went_on), INT2FIX(went_on)); }
static VALUE data(VALUE self, VALUE v) { return INT2FIX(*provider_data(v)); }

static VALUE call(VALUE self, VALUE receiver)
{
  VALUE r = provider_call(receiver, "run");
  went_on++;
  return r;
}

static VALUE yields(VALUE self, VALUE n)
{
  VALUE r = provider_yield(NUM2INT(n));
  went_on++;
  return r;
}

static VALUE run(VALUE receiver)
{
  VALUE r = provider_call(receiver, "run"); /* through this extension, the other one, and this one again */
  went_on++;
  return r;
}

static VALUE protects(VALUE self, VALUE receiver) { return provider_protect(run, receiver); }
static VALUE ensures(VALUE self, VALUE receiver, VALUE counts) { return provider_ensure(run, receiver, counts); }
static VALUE rescues(VALUE self, VALUE receiver) { return provider_rescue(run, receiver); }
static VALUE later(VALUE self, VALUE text) { return later_raise(text); }
static VALUE nobody(VALUE self) { nobody_has_this(); return Qnil; } /* is not called: that ends the process */

void Init_user(void)
{
  VALUE m = rb_define_module("User");
  rb_define_module_function(m, "same", call_same, 0);
  rb_define_module_function(m, "number", number, 0);
  rb_define_module_function(m, "went", went, 0);
  rb_define_module_function(m, "data", data, 1);
  rb_define_module_function(m, "call", call, 1);
  rb_define_module_function(m, "yields", yields, 1);
  rb_define_module_function(m, "protects", protects, 1);
  rb_define_module_function(m, "ensures", ensures, 2);
  rb_define_module_function(m, "rescues", rescues, 1);
  rb_define_module_function(m, "later", later, 1);
  rb_define_module_function(m, "nobody", nobody, 0);
}
