/* An extension that shows memory and reads what others show, for memory_view_test.rb */
#include <ruby.h>
#include <ruby/memory_view.h>

struct matrix { double numbers[6]; ssize_t shape[2], strides[2]; int released; };
static struct matrix numbers = { { 1, 2, 3, 4, 5, 6.5 }, { 2, 3 }, { 24, 8 } };
static bool matrix_there(VALUE self) { return !RTEST(rb_iv_get(self, "@hidden")); }
static bool matrix_get(VALUE self, rb_memory_view_t *view, int flags)
{
  if ((flags & RUBY_MEMORY_VIEW_WRITABLE) && RTEST(rb_iv_get(self, "@readonly"))) return false;
  rb_memory_view_init_as_byte_array(view, self, numbers.numbers, sizeof numbers.numbers, false);
  view->format = "d";
  view->item_size = 8;
  view->ndim = 2;
  view->shape = numbers.shape;
  view->strides = numbers.strides;
  view->private_data = &numbers;
  return true;
}
static bool matrix_release(VALUE self, rb_memory_view_t *view)
{
  if (RTEST(rb_iv_get(self, "@kept"))) return false;
  ((struct matrix *)view->private_data)->released++;
  return true;
}
static const rb_memory_view_entry_t entry = { matrix_get, matrix_release, matrix_there };

static VALUE flag(bool b) { return b ? Qtrue : Qfalse; }
static VALUE registered(VALUE self, VALUE class) { return flag(rb_memory_view_register(class, &entry)); }
static VALUE available(VALUE self, VALUE o) { return flag(rb_memory_view_available_p(o)); }
static VALUE shown(VALUE o)
{
  st_table *all;
  st_data_t times = 0;
  if (rb_memory_view_exported_object_registry == Qundef) return Qnil;
  TypedData_Get_Struct(rb_memory_view_exported_object_registry, st_table, &rb_memory_view_exported_object_registry_data_type, all);
  return st_lookup(all, (st_data_t)o, &times) ? ULL2NUM(times) : Qnil;
}
static VALUE read_all(VALUE self, VALUE o, VALUE flags)
{
  rb_memory_view_t view, second;
  if (!rb_memory_view_get(o, &view, NUM2INT(flags))) return Qnil;
  VALUE all = rb_ary_new();
  for (ssize_t i = 0; i < view.shape[0]; i++)
    for (ssize_t j = 0; j < view.shape[1]; j++) rb_ary_push(all, rb_memory_view_get_item(&view, (ssize_t[]){ i, j }));
  rb_memory_view_get(o, &second, 0);
  rb_ary_push(all, shown(o));
  rb_ary_push(all, flag(rb_memory_view_release(&second)));
  rb_ary_push(all, shown(o));
  rb_ary_push(all, rb_ary_new_from_args(3, flag(rb_memory_view_is_row_major_contiguous(&view)), flag(rb_memory_view_is_column_major_contiguous(&view)), flag(rb_memory_view_is_contiguous(&view))));
  rb_ary_push(all, flag(rb_memory_view_release(&view)));
  rb_ary_push(all, rb_ary_new_from_args(3, shown(o), INT2NUM(numbers.released), view.obj));
  return all;
}
static VALUE parse(VALUE self, VALUE format)
{
  rb_memory_view_item_component_t *parts = NULL;
  size_t count = 0;
  const char *wrong = NULL, *text = NIL_P(format) ? NULL : StringValueCStr(format);
  ssize_t size = rb_memory_view_parse_item_format(text, &parts, &count, &wrong);
  VALUE all = rb_ary_new_from_args(3, SSIZET2NUM(size), SSIZET2NUM(rb_memory_view_item_size_from_format(text, NULL)), wrong ? rb_str_new_cstr(wrong) : Qnil);
  for (size_t i = 0; i < count; i++)
    rb_ary_push(all, rb_ary_new_from_args(6, rb_str_new(&parts[i].format, 1), flag(parts[i].native_size_p), flag(parts[i].little_endian_p), SIZET2NUM(parts[i].offset), SIZET2NUM(parts[i].size), SIZET2NUM(parts[i].repeat)));
  xfree(parts);
  return all;
}
static VALUE extract(VALUE self, VALUE bytes, VALUE format)
{
  rb_memory_view_t view = { 0 };
  view.format = StringValueCStr(format);
  rb_memory_view_prepare_item_desc(&view);
  VALUE all = rb_memory_view_extract_item_members(RSTRING_PTR(bytes), view.item_desc.components, view.item_desc.length);
  xfree((void *)view.item_desc.components);
  return all;
}
static VALUE places(VALUE self)
{
  char bytes[24];
  for (int i = 0; i < 24; i++) bytes[i] = (char)i;
  char *rows[2] = { bytes, bytes + 12 };
  ssize_t shape[3] = { 2, 3, 4 }, strides[3], outer[2] = { sizeof(char *), 2 }, inner[2] = { 1, -1 }, some[3] = { 1, 2, 3 };
  VALUE all = rb_ary_new();
  rb_memory_view_t view;
  rb_memory_view_init_as_byte_array(&view, Qnil, bytes, 24, true);
  rb_ary_push(all, rb_ary_new_from_args(4, SSIZET2NUM(view.byte_size), flag(view.readonly), SSIZET2NUM(view.ndim), SSIZET2NUM(view.item_size)));
  rb_ary_push(all, rb_memory_view_get_item(&view, some + 2));
  view.ndim = 3;
  view.shape = shape;
  rb_ary_push(all, rb_memory_view_get_item(&view, some));
  for (int i = 0; i < 2; i++) {
    rb_memory_view_fill_contiguous_strides(3, 1, shape, i, strides);
    view.strides = strides;
    rb_ary_push(all, rb_ary_new_from_args(6, SSIZET2NUM(strides[0]), SSIZET2NUM(strides[1]), SSIZET2NUM(strides[2]), rb_memory_view_get_item(&view, some),
      flag(rb_memory_view_is_row_major_contiguous(&view)), flag(rb_memory_view_is_column_major_contiguous(&view))));
  }
  view.ndim = 2;
  view.data = rows;
  view.strides = outer;
  view.sub_offsets = inner;
  rb_ary_push(all, rb_memory_view_get_item(&view, some));
  return all;
}

void Init_memory_view_test(void)
{
  VALUE m = rb_define_module("MemoryViewTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(registered, 1) F(available, 1) F(read_all, 2) F(parse, 1) F(extract, 2) F(places, 0)
}
