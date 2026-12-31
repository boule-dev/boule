/* Conversions between encodings in steps, as in zlib and other extensions that read and write in pieces. conversions_test.rb calls it */
#include <ruby.h>
#include <ruby/encoding.h>

static const char *text(VALUE s) { return NIL_P(s) ? "" : StringValueCStr(s); }
static rb_econv_t *opened(VALUE from, VALUE to, VALUE flags)
{
  rb_econv_t *c = rb_econv_open(text(from), text(to), NUM2INT(flags));
  if (!c) rb_exc_raise(rb_econv_open_exc(text(from), text(to), NUM2INT(flags)));
  return c;
}
static VALUE name_of(rb_econv_result_t r)
{
  static const char *const names[] = {"invalid", "undefined", "full", "empty", "finished", "after_output", "incomplete"};
  return rb_str_new_cstr(names[r]);
}

/* Converts with room for `room` bytes at a time, given `step` bytes at a time. Says what came out and each different result */
static VALUE steps(VALUE self, VALUE from, VALUE to, VALUE flags, VALUE input, VALUE step, VALUE room)
{
  rb_econv_t *c = opened(from, to, flags);
  VALUE out = rb_str_new(NULL, 0), results = rb_ary_new();
  const unsigned char *p = (const unsigned char *)RSTRING_PTR(input), *end = p + RSTRING_LEN(input);
  unsigned char buffer[64];
  for (int i = 0; i < 1000; i++) {
    const unsigned char *stop = end - p > NUM2LONG(step) ? p + NUM2LONG(step) : end;
    unsigned char *q = buffer;
    rb_econv_result_t r = rb_econv_convert(c, &p, stop, &q, buffer + NUM2INT(room), stop < end ? ECONV_PARTIAL_INPUT : 0);
    rb_str_cat(out, (char *)buffer, q - buffer);
    VALUE name = name_of(r);
    if (!rb_equal(rb_ary_entry(results, -1), name)) rb_ary_push(results, name);
    if (r == econv_invalid_byte_sequence || r == econv_undefined_conversion || r == econv_incomplete_input) {
      VALUE e = rb_econv_make_exception(c);
      rb_ary_push(results, rb_ary_new_from_args(2, rb_obj_class(e), rb_funcall(e, rb_intern("message"), 0)));
      rb_ary_push(results, INT2NUM(rb_econv_putbackable(c)));
      rb_ary_push(results, INT2NUM(rb_econv_insert_output(c, (const unsigned char *)"<?>", 3, "US-ASCII")));
    }
    if (r == econv_finished) break;
  }
  rb_econv_close(c);
  return rb_ary_new_from_args(2, out, results);
}
static VALUE whole(VALUE self, VALUE from, VALUE to, VALUE flags, VALUE input)
{
  rb_econv_t *c = opened(from, to, flags);
  VALUE first = rb_econv_str_convert(c, input, ECONV_PARTIAL_INPUT);
  first = rb_econv_str_append(c, input, first, ECONV_PARTIAL_INPUT);
  first = rb_econv_append(c, "end", 3, first, 0);
  rb_econv_close(c);
  return first;
}
static VALUE part(VALUE self, VALUE from, VALUE to, VALUE input, VALUE start, VALUE n)
{
  rb_econv_t *c = opened(from, to, INT2FIX(0));
  VALUE s = rb_econv_substr_convert(c, input, NUM2LONG(start), NUM2LONG(n), ECONV_PARTIAL_INPUT);
  s = rb_econv_substr_append(c, input, NUM2LONG(start), NUM2LONG(n), s, 0);
  rb_econv_close(c);
  return s;
}
static VALUE with_options(VALUE self, VALUE from, VALUE to, VALUE options, VALUE input)
{
  VALUE others = Qnil;
  int flags = rb_econv_prepare_opts(options, &others);
  VALUE all = rb_ary_new_from_args(2, INT2NUM(flags), others);
  rb_econv_t *c = rb_econv_open_opts(text(from), text(to), flags, others);
  if (!c) return rb_ary_push(all, Qnil);
  rb_ary_push(all, rb_econv_str_convert(c, input, 0));
  rb_econv_close(c);
  return all;
}
static VALUE replaced(VALUE self, VALUE from, VALUE to, VALUE flags, VALUE input, VALUE by)
{
  rb_econv_t *c = opened(from, to, flags);
  int result = rb_econv_set_replacement(c, (const unsigned char *)RSTRING_PTR(by), RSTRING_LEN(by), rb_enc_name(rb_enc_get(by)));
  VALUE all = rb_ary_new_from_args(2, INT2NUM(result), rb_econv_str_convert(c, input, 0));
  rb_econv_close(c);
  return all;
}
static VALUE decorated(VALUE self, VALUE from, VALUE to, VALUE first, VALUE last, VALUE input)
{
  rb_econv_t *c = opened(from, to, INT2FIX(0));
  VALUE all = rb_ary_new();
  if (!NIL_P(first)) rb_ary_push(all, INT2NUM(rb_econv_decorate_at_first(c, text(first))));
  if (!NIL_P(last)) rb_ary_push(all, INT2NUM(rb_econv_decorate_at_last(c, text(last))));
  rb_ary_push(all, rb_str_new_cstr(rb_econv_encoding_to_insert_output(c)));
  rb_ary_push(all, rb_econv_str_convert(c, input, 0));
  rb_econv_close(c);
  return all;
}
static VALUE put_back(VALUE self, VALUE from, VALUE to, VALUE input)
{
  rb_econv_t *c = opened(from, to, INT2FIX(0));
  const unsigned char *p = (const unsigned char *)RSTRING_PTR(input), *start = p, *end = p + RSTRING_LEN(input);
  unsigned char buffer[64], back[16], *q = buffer;
  VALUE all = rb_ary_new();
  rb_econv_result_t r = rb_econv_convert(c, &p, end, &q, buffer + sizeof buffer, 0);
  rb_ary_push(all, name_of(r));
  rb_ary_push(all, INT2NUM((int)(p - start)));
  int n = rb_econv_putbackable(c);
  rb_ary_push(all, INT2NUM(n));
  rb_econv_putback(c, back, n);
  rb_ary_push(all, rb_str_new((char *)back, n));
  rb_ary_push(all, INT2NUM(rb_econv_putbackable(c)));
  rb_econv_close(c);
  return all;
}
static VALUE binmode(VALUE self, VALUE from, VALUE to, VALUE flags, VALUE input)
{
  rb_econv_t *c = opened(from, to, flags);
  rb_econv_binmode(c);
  VALUE s = rb_econv_str_convert(c, input, 0);
  rb_econv_close(c);
  return s;
}
static VALUE check(VALUE self, VALUE from, VALUE to, VALUE input)
{
  rb_econv_t *c = opened(from, to, INT2FIX(0));
  rb_econv_check_error(c);
  const unsigned char *p = (const unsigned char *)RSTRING_PTR(input);
  unsigned char buffer[64], *q = buffer;
  rb_econv_convert(c, &p, p + RSTRING_LEN(input), &q, buffer + sizeof buffer, 0);
  rb_econv_check_error(c);
  rb_econv_close(c);
  return Qtrue;
}
static VALUE path(VALUE self, VALUE from, VALUE to) { return rb_econv_has_convpath_p(text(from), text(to)) ? Qtrue : Qfalse; }
static VALUE compatible(VALUE self, VALUE name)
{
  const char *p = rb_econv_asciicompat_encoding(text(name));
  return p ? rb_str_new_cstr(p) : Qnil;
}

void Init_conversions_test(void)
{
  VALUE m = rb_define_module("ConversionsTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(steps, 6) F(whole, 4) F(part, 5) F(with_options, 4) F(replaced, 5) F(decorated, 5) F(put_back, 3) F(binmode, 4) F(check, 3) F(path, 2) F(compatible, 1)
}
