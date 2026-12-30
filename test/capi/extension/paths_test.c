/* Paths, and the encodings of the system. See paths_test.rb */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>

static VALUE path(VALUE self, VALUE v) { FilePathValue(v); return v; }
static VALUE old_path(VALUE self, VALUE v) { return rb_get_path_no_checksafe(v); }
static VALUE same(VALUE self, VALUE v) { return rb_get_path(v) == v ? Qtrue : Qfalse; }
static VALUE text(VALUE self, VALUE v) { FilePathStringValue(v); return rb_str_new_cstr(RSTRING_PTR(v)); }
static VALUE os_path(VALUE self, VALUE v) { return rb_str_encode_ospath(v); }
static VALUE encodings(VALUE self)
{
  return rb_ary_new_from_args(3, rb_enc_from_encoding(rb_filesystem_encoding()), rb_enc_from_encoding(rb_locale_encoding()),
                              rb_filesystem_encindex() == rb_enc_to_index(rb_filesystem_encoding()) ? Qtrue : Qfalse);
}
static VALUE strings(VALUE self)
{
  return rb_ary_new_from_args(4, rb_filesystem_str_new("a\xc3\xa9z", 3), rb_filesystem_str_new_cstr("a\xc3\xa9"), rb_locale_str_new("a\xc3\xa9z", 3), rb_locale_str_new_cstr("a\xc3\xa9"));
}
static void found(const char *name, VALUE all, void *encoding) { rb_ary_push(all, rb_str_new_cstr(name)); }
static VALUE files(VALUE self, VALUE pattern)
{
  VALUE all = rb_ary_new();
  rb_glob(StringValueCStr(pattern), found, all);
  return all;
}
static VALUE get_io(VALUE self, VALUE v) { return rb_io_get_io(v); }
static VALUE check_io(VALUE self, VALUE v) { return rb_io_check_io(v); }
static VALUE close_io(VALUE self, VALUE v) { rb_update_max_fd(3); return rb_io_close(v); }

void Init_paths_test(void)
{
  VALUE t = rb_define_module("PathsTest");
#define F(name, n) rb_define_singleton_method(t, #name, name, n);
  F(path, 1) F(old_path, 1) F(same, 1) F(text, 1) F(os_path, 1) F(encodings, 0) F(strings, 0) F(files, 1) F(get_io, 1) F(check_io, 1) F(close_io, 1)
}
