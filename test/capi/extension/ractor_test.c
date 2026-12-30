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

/* ---- structs with one VALUE, whose types say different things about sharing */

#ifndef RUBY_TYPED_FROZEN_SHAREABLE_NO_REC
#define RUBY_TYPED_FROZEN_SHAREABLE_NO_REC RUBY_FL_FINALIZE /* as in ractor_core.h of CRuby */
#endif
struct box { VALUE v; long n; };
static void mark_box(void *p) { rb_gc_mark(((struct box *)p)->v); }
static const size_t places[] = {RUBY_REF_EDGE(struct box, v), RUBY_REF_END};
#define TYPE(name, more, mark) static const rb_data_type_t name = {#name, {mark, RUBY_DEFAULT_FREE}, 0, 0, RUBY_TYPED_FREE_IMMEDIATELY | (more)}
TYPE(plain_box, 0, mark_box);
TYPE(shared_box, RUBY_TYPED_FROZEN_SHAREABLE, mark_box);
TYPE(alone_box, RUBY_TYPED_FROZEN_SHAREABLE_NO_REC, mark_box);
TYPE(both_box, RUBY_TYPED_FROZEN_SHAREABLE | RUBY_TYPED_FROZEN_SHAREABLE_NO_REC, mark_box);
TYPE(silent_box, RUBY_TYPED_FROZEN_SHAREABLE, 0);
TYPE(placed_box, RUBY_TYPED_FROZEN_SHAREABLE | RUBY_TYPED_DECL_MARKING, RUBY_REFS_LIST_PTR(places));
#define ALLOC_BOX(name) \
  static VALUE name##_alloc(VALUE c) { struct box *b; VALUE v = TypedData_Make_Struct(c, struct box, &name, b); b->v = Qnil; return v; }
ALLOC_BOX(plain_box) ALLOC_BOX(shared_box) ALLOC_BOX(alone_box) ALLOC_BOX(both_box) ALLOC_BOX(silent_box) ALLOC_BOX(placed_box)
static VALUE untyped_box_alloc(VALUE c) { struct box *b; VALUE v = Data_Make_Struct(c, struct box, mark_box, RUBY_DEFAULT_FREE, b); b->v = Qnil; return v; }
static struct box *box(VALUE self) { return RTYPEDDATA_P(self) ? RTYPEDDATA_GET_DATA(self) : DATA_PTR(self); }
static VALUE box_get(VALUE self) { return box(self)->v; }
static VALUE box_set(VALUE self, VALUE v) { rb_check_frozen(self); RB_OBJ_WRITE(self, &box(self)->v, v); return self; }
static VALUE box_how(VALUE self, VALUE n) { box(self)->n = NUM2LONG(n); return self; }
static VALUE box_copy(VALUE self, VALUE from)
{
  *box(self) = *box(from);
  switch (box(from)->n) {
  case 1: RB_OBJ_WRITE(self, &box(self)->v, rb_ary_new()); break;
  case 2: box(self)->v = Qnil; break;
  case 3: RB_OBJ_WRITE(self, &box(self)->v, from); break;
  case 4: RB_OBJ_WRITE(self, &box(self)->v, self); break;
  }
  return self;
}

static VALUE make(VALUE self, VALUE v) { return rb_ractor_make_shareable(v); }
static VALUE make_copy(VALUE self, VALUE v) { return rb_ractor_make_shareable_copy(v); }
static VALUE is_shareable(VALUE self, VALUE v) { return rb_ractor_shareable_p(v) ? Qtrue : Qfalse; }
static VALUE flag(VALUE self, VALUE v) { return RB_OBJ_SHAREABLE_P(v) ? Qtrue : Qfalse; }
static VALUE flag_after(VALUE self, VALUE v) { rb_ractor_make_shareable(v); return flag(self, v); }

void Init_ractor_test(void)
{
  rb_ext_ractor_safe(true);
  VALUE m = rb_define_module("RactorTest");
  rb_define_module_function(m, "keep", keep, 1);
  rb_define_module_function(m, "keep_value", keep_value, 1);
#define F(name) rb_define_module_function(m, #name, name, 1);
  F(make) F(make_copy) F(is_shareable) F(flag) F(flag_after)
#define CLASS(name, label) { \
    VALUE c = rb_define_class_under(m, label, rb_cObject); \
    rb_define_alloc_func(c, name##_alloc); \
    rb_define_method(c, "v", box_get, 0); \
    rb_define_method(c, "v=", box_set, 1); \
    rb_define_method(c, "how=", box_how, 1); \
    rb_define_method(c, "initialize_copy", box_copy, 1); \
  }
  CLASS(plain_box, "Plain") CLASS(shared_box, "Shared") CLASS(alone_box, "Alone") CLASS(both_box, "Both") CLASS(silent_box, "Silent")
  CLASS(placed_box, "Placed") CLASS(untyped_box, "Untyped")
  pointer = rb_ractor_local_storage_ptr_newkey(&type);
  value = rb_ractor_local_storage_value_newkey();
}
