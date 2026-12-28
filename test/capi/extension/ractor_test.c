/* Functions for values of each Ractor, beside those of openssl_test: two extensions must not get those of each other. */
#include <ruby.h>
#include <ruby/ractor.h>

static const struct rb_ractor_local_storage_type type = {0, 0};
static rb_ractor_local_key_t pointer, value;
static VALUE keep(VALUE self, VALUE n)
{
  intptr_t before = (intptr_t)rb_ractor_local_storage_ptr(pointer);
  rb_ractor_local_storage_ptr_set(pointer, (void *)(intptr_t)NUM2LONG(n));
  return LONG2NUM((long)before);
}
static VALUE keep_value(VALUE self, VALUE v)
{
  VALUE before = rb_ractor_local_storage_value(value);
  rb_ractor_local_storage_value_set(value, v);
  return before;
}

void Init_ractor_test(void)
{
  rb_ext_ractor_safe(true);
  VALUE m = rb_define_module("RactorTest");
  rb_define_module_function(m, "keep", keep, 1);
  rb_define_module_function(m, "keep_value", keep_value, 1);
  pointer = rb_ractor_local_storage_ptr_newkey(&type);
  value = rb_ractor_local_storage_value_newkey();
}
