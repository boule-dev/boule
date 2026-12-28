#include <ruby.h>

/* Mark and free functions that raise. They run after the last C function has returned */

static void frees(void *p) { xfree(p); rb_raise(rb_eArgError, "in free"); }
static void marks(void *p) { rb_raise(rb_eArgError, "in mark"); }

static const rb_data_type_t free_type = { "Free", { 0, frees, 0 }, 0, 0, RUBY_TYPED_FREE_IMMEDIATELY };
static const rb_data_type_t mark_type = { "Mark", { marks, RUBY_DEFAULT_FREE, 0 }, 0, 0, RUBY_TYPED_FREE_IMMEDIATELY };

static VALUE free_fails(VALUE self) { return TypedData_Wrap_Struct(rb_cObject, &free_type, xmalloc(100)); }
static VALUE mark_fails(VALUE self) { return TypedData_Wrap_Struct(rb_cObject, &mark_type, xmalloc(100)); }

void Init_gc_errors_test(void)
{
  VALUE module = rb_define_module("GcErrorsTest");
  rb_define_module_function(module, "free_fails", free_fails, 0);
  rb_define_module_function(module, "mark_fails", mark_fails, 0);
}
