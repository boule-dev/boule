#include <math.h>
#include <ruby.h>
#include <ruby/encoding.h>
#include <stdarg.h>

/* The formats of printf: rb_sprintf, all others that take one, and snprintf, which ruby.h defines as ruby_snprintf */

static VALUE in_c(int n, const char *text) { return rb_sprintf("%d %s", n, text); }

/* %s after it shows if the argument was taken */
#define ALL(x) do { \
  char text[2000]; \
  int n = snprintf(text, sizeof text, f, x, 7, "x"); \
  VALUE all = rb_ary_new_from_args(2, rb_sprintf(f, x, 7, "x"), in_c(n, text)); \
  char few[6]; \
  n = snprintf(few, sizeof few, f, x, 7, "x"); \
  return rb_ary_push(all, in_c(n, few)); \
} while (0)

static VALUE one(VALUE self, VALUE format, VALUE type, VALUE v)
{
  const char *f = StringValueCStr(format);
  switch (*StringValueCStr(type)) {
    case 'i': ALL(NUM2INT(v));
    case 'l': ALL(NUM2LONG(v));
    case 'q': ALL(NUM2LL(v));
    case 'z': ALL((size_t)NUM2ULL(v));
    case 't': ALL((ptrdiff_t)NUM2LL(v));
    case 'p': ALL((void *)(uintptr_t)NUM2ULL(v));
    case 's': ALL(NIL_P(v) ? NULL : StringValueCStr(v));
    case 'd': ALL(NUM2DBL(v));
    case 'L': ALL((long double)NUM2DBL(v));
  }
  return Qnil;
}

/* rb_sprintf only, since a format of C knows no objects */
static VALUE object(VALUE self, VALUE format, VALUE v) { return rb_sprintf(StringValueCStr(format), v, 7, "x"); }
static VALUE object_mark(VALUE self, VALUE v) { return rb_sprintf("%"PRIsVALUE"|%+"PRIsVALUE"|% "PRIsVALUE"|%05"PRIsVALUE"|%-5"PRIsVALUE"|%-05.1"PRIsVALUE"|%05.1"PRIsVALUE"|%d", v, v, v, v, v, v, v, 7); }
static VALUE stars(VALUE self, VALUE width, VALUE most)
{
  int w = NUM2INT(width), m = NUM2INT(most);
  return rb_sprintf("%*d|%.*d|%0*d|%-*d|%*.*s|%*.*f|%d", w, 5, m, 5, w, 5, w, 5, w, m, "abc", w, m, 1.25, 7);
}
static VALUE counts(VALUE self)
{
  int i = 0; short h = 0; long l = 0; long long q = 0;
  VALUE s = rb_sprintf("ab%n%d%hn%s%ln%5d%lln|%s", &i, 12, &h, "xyz", &l, 3, &q, "end");
  char few[3];
  int j = 0, n = snprintf(few, sizeof few, "%s%n%d", "abcdef", &j, 5);
  return rb_ary_new_from_args(8, s, INT2FIX(i), INT2FIX(h), LONG2NUM(l), LL2NUM(q), rb_str_new_cstr(few), INT2FIX(j), INT2FIX(n));
}
static VALUE rooms(VALUE self)
{
  char text[4] = "zzz";
  VALUE all = rb_ary_new();
  rb_ary_push(all, INT2FIX(snprintf(text, 0, "%d", 12345)));
  rb_ary_push(all, rb_str_new_cstr(text));
  rb_ary_push(all, INT2FIX(snprintf(NULL, 0, "%d%300d", 12345, 1)));
  rb_ary_push(all, INT2FIX(snprintf(text, 1, "%d", 12345)));
  rb_ary_push(all, rb_str_new_cstr(text));
  rb_ary_push(all, INT2FIX(snprintf(text, 4, "%d", 123)));
  return rb_ary_push(all, rb_str_new_cstr(text));
}

/* %n counts what an object adds, too */
static VALUE count_after(VALUE self, VALUE v)
{
  int first, second;
  VALUE s = rb_sprintf("ab%"PRIsVALUE"%n|%6"PRIsVALUE"%n", v, &first, v, &second);
  return rb_ary_new_from_args(3, s, INT2NUM(first), INT2NUM(second));
}

/* Long doubles among other arguments, which have to stay in their places. CRuby takes a double for them */
#define LONGS "%Lf %d %s %.3Lg %f %Le %*.*Lf|%-9.1Lf|%09.1Lf|%+Lg|%La %d", 1.5L, 7, "x", 2.25L, 3.5, -4.5L, 9, 2, 5.125L, 6.25L, -7.75L, 8.0L, 1.5L, 9
static int with_list(char *to, size_t n, const char *f, ...)
{
  va_list l;
  va_start(l, f);
  int all = vsnprintf(to, n, f, l);
  va_end(l);
  return all;
}
static VALUE vsprintf_of(const char *f, ...)
{
  va_list l;
  va_start(l, f);
  VALUE s = rb_vsprintf(f, l);
  va_end(l);
  return s;
}
static VALUE raises(VALUE x) { rb_raise(rb_eArgError, LONGS); return x; }
static VALUE raises_encoded(VALUE x) { rb_enc_raise(rb_utf8_encoding(), rb_eArgError, LONGS); return x; }
static VALUE message(VALUE (*f)(VALUE))
{
  int state = 0;
  rb_protect(f, Qnil, &state);
  VALUE e = rb_errinfo();
  rb_set_errinfo(Qnil);
  return rb_funcall(e, rb_intern("message"), 0);
}
static VALUE longs(VALUE self)
{
  char text[300];
  VALUE all = rb_ary_new();
  rb_ary_push(all, rb_sprintf(LONGS));
  rb_ary_push(all, rb_enc_sprintf(rb_utf8_encoding(), LONGS));
  rb_ary_push(all, vsprintf_of(LONGS));
  rb_ary_push(all, rb_str_catf(rb_str_new_cstr(""), LONGS));
  rb_ary_push(all, message(raises));
  rb_ary_push(all, message(raises_encoded));
  snprintf(text, sizeof text, LONGS);
  rb_ary_push(all, rb_str_new_cstr(text));
  with_list(text, sizeof text, LONGS);
  return rb_ary_push(all, rb_str_new_cstr(text));
}
static VALUE long_warning(VALUE self) { rb_warn(LONGS); return Qnil; }
static VALUE long_infinite(VALUE self) { return rb_sprintf("%Lf %Lf %06Lf %d", (long double)HUGE_VAL, -(long double)HUGE_VAL, (long double)NAN, 7); }
static VALUE long_large(VALUE self) { return rb_sprintf("%.1Lf|%d", ldexpl(1, 500), 7); }

void Init_formats_test(void)
{
  VALUE m = rb_define_module("FormatsTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(one, 3) F(object, 2) F(object_mark, 1) F(stars, 2) F(counts, 0) F(count_after, 1) F(rooms, 0) F(longs, 0) F(long_warning, 0) F(long_infinite, 0) F(long_large, 0)
}
