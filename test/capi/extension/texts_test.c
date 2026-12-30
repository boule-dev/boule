/* Characters, modes of IO, errors of the system, $~ and numbers: what date and stringio need in addition to arguments_test.c. texts_test.rb calls it */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/re.h>
#include <ruby/util.h>
#include <errno.h>
#include <fcntl.h>

#define RBOOL(x) ((x) ? Qtrue : Qfalse)

VALUE rb_int_positive_pow(long x, unsigned long y);
unsigned long ruby_scan_digits(const char *p, ssize_t n, int base, size_t *length, int *overflow);
VALUE rb_num_coerce_relop(VALUE, VALUE, ID);
VALUE rb_enc_uint_chr(unsigned int code, rb_encoding *e);

/* ---- characters */

/* for each byte: where its character starts, where the next one does, and the length from there on */
static VALUE heads(VALUE self, VALUE s)
{
  rb_encoding *e = rb_enc_get(s);
  char *p = RSTRING_PTR(s), *end = RSTRING_END(s);
  VALUE all = rb_ary_new();
  for (char *q = p; q <= end; q++)
    rb_ary_push(all, rb_sprintf("%d %d %d %d", (int)(rb_enc_left_char_head(p, q, end, e) - p), (int)(rb_enc_right_char_head(p, q, end, e) - p),
      rb_enc_precise_mbclen(q, end, e), q < end ? rb_enc_mbclen(q, end, e) : 0));
  return all;
}
static VALUE codes(VALUE self, VALUE s)
{
  rb_encoding *e = rb_enc_get(s);
  VALUE all = rb_ary_new();
  for (char *p = RSTRING_PTR(s), *end = RSTRING_END(s); p < end;) {
    int n;
    unsigned int code = rb_enc_codepoint_len(p, end, &n, e);
    char to[8];
    int written = rb_enc_mbcput(code, to, e);
    rb_ary_push(all, rb_ary_new_from_args(5, UINT2NUM(code), INT2FIX(n), INT2FIX(rb_enc_codelen(code, e)), rb_str_equal(rb_str_new(p, n), rb_str_new(to, written)),
      INT2FIX(rb_enc_codepoint(p, end, e) == code)));
    p += n;
  }
  return all;
}
static VALUE nothing(VALUE self, VALUE s) { return UINT2NUM(rb_enc_codepoint_len(RSTRING_PTR(s), RSTRING_PTR(s), 0, rb_enc_get(s))); }
static VALUE code_length(VALUE self, VALUE code, VALUE e) { return INT2FIX(rb_enc_codelen(NUM2UINT(code), rb_to_encoding(e))); }
static VALUE character(VALUE self, VALUE code, VALUE e) { return rb_enc_uint_chr(NUM2UINT(code), rb_to_encoding(e)); }
static VALUE encodings(VALUE self, VALUE e)
{
  rb_encoding *found = rb_find_encoding(e);
  return found ? rb_ary_new_from_args(3, rb_enc_from_encoding(found), RBOOL(rb_enc_dummy_p(found)), RBOOL(rb_enc_asciicompat(found))) : Qnil;
}
static VALUE compatible(VALUE self, VALUE a, VALUE b) { return rb_enc_from_encoding(rb_enc_compatible(a, b)); }
static VALUE check(VALUE self, VALUE a, VALUE b) { return rb_enc_from_encoding(rb_enc_check(a, b)); }
static VALUE copies_encoding(VALUE self, VALUE to, VALUE from) { rb_enc_copy(to, from); return rb_enc_from_encoding(rb_enc_get(to)); }
static VALUE part(VALUE self, VALUE s, VALUE at, VALUE n) { return rb_str_subseq(s, NUM2LONG(at), NUM2LONG(n)); }
static VALUE adds_ascii(VALUE self, VALUE s) { return rb_str_buf_cat_ascii(s, "ab~"); }
static VALUE strings(VALUE self)
{
  return rb_ary_new_from_args(6, rb_usascii_str_new("abc", 2), rb_usascii_str_new_cstr("abc"), rb_usascii_str_new_static("abc", 1),
    rb_enc_str_new_cstr("abc", rb_utf8_encoding()), rb_str_export_to_enc(rb_utf8_str_new_cstr("\xC3\xA9"), rb_enc_find("ISO-8859-1")),
    rb_str_export_to_enc(rb_utf8_str_new_cstr("a"), rb_enc_find("no")));
}
static VALUE wide(VALUE self) { return rb_enc_str_new_cstr("abc", rb_enc_find("UTF-16LE")); }

/* ---- regexps, $~ and $_ */

static VALUE match_with(VALUE pattern, VALUE s) { return rb_funcall(pattern, rb_intern("match"), 1, s); }
static VALUE matches(VALUE self, VALUE pattern, VALUE s) { match_with(pattern, s); return rb_backref_get(); }
/* as date does it: nobody notices */
static VALUE matches_alone(VALUE self, VALUE pattern, VALUE s)
{
  VALUE before = rb_backref_get();
  rb_match_busy(before);
  VALUE m = match_with(pattern, s);
  rb_backref_set(before);
  return m;
}
static VALUE calls(VALUE self, VALUE o, VALUE method) { rb_funcall(o, rb_to_id(method), 0); return rb_backref_get(); }
static VALUE replaces(VALUE self, VALUE s, VALUE pattern) { VALUE t = rb_funcall(s, rb_intern("gsub"), 2, pattern, rb_str_new_cstr("-")); return rb_ary_new_from_args(2, t, rb_backref_get()); }
static VALUE yields(VALUE self, VALUE v) { rb_yield(v); return rb_backref_get(); }
static VALUE block_matches(RB_BLOCK_CALL_FUNC_ARGLIST(x, pattern)) { return match_with(pattern, x); }
static VALUE each_matches(VALUE self, VALUE all, VALUE pattern) { rb_block_call(all, rb_intern("each"), 0, 0, block_matches, pattern); return rb_backref_get(); }
static VALUE line(VALUE self, VALUE v) { VALUE before = rb_lastline_get(); rb_lastline_set(v); return before; }
static VALUE groups(VALUE self, VALUE match)
{
  VALUE all = rb_ary_new();
  for (int i = -3; i < 4; i++) rb_ary_push(all, rb_reg_nth_match(i, match));
  return all;
}
static VALUE regexps(VALUE self, VALUE s, VALUE options)
{
  return rb_ary_new_from_args(3, rb_reg_new(RSTRING_PTR(s), RSTRING_LEN(s), NUM2INT(options)), rb_enc_reg_new(RSTRING_PTR(s), RSTRING_LEN(s), rb_enc_get(s), NUM2INT(options)),
    rb_reg_new_str(s, NUM2INT(options)));
}

static VALUE formats_letter(VALUE self, VALUE code) { return rb_sprintf("%lc|%c", NUM2INT(code), NUM2INT(code)); }
static VALUE formats_float(VALUE self, VALUE format, VALUE x) { return rb_sprintf(StringValueCStr(format), NUM2DBL(x)); }

/* ---- IO */

static VALUE name_of(rb_encoding *e) { return e ? rb_str_new_cstr(rb_enc_name(e)) : Qnil; }
/* The numbers are not the same on all systems, and those of IL are always Linux's */
static VALUE names_of(int flags)
{
  VALUE all = rb_str_new_cstr((flags & O_ACCMODE) == O_RDWR ? "RDWR" : (flags & O_ACCMODE) == O_WRONLY ? "WRONLY" : "RDONLY");
  if (flags & O_APPEND) rb_str_cat_cstr(all, " APPEND");
  if (flags & O_CREAT) rb_str_cat_cstr(all, " CREAT");
  if (flags & O_TRUNC) rb_str_cat_cstr(all, " TRUNC");
  if (flags & O_EXCL) rb_str_cat_cstr(all, " EXCL");
  int rest = flags & ~(O_ACCMODE | O_APPEND | O_CREAT | O_TRUNC | O_EXCL | O_CLOEXEC);
  return rest ? rb_sprintf("%s and %x", StringValueCStr(all), rest) : all;
}
static VALUE mode(VALUE self, VALUE given, VALUE options)
{
  VALUE original = given;
  int flags;
  enum rb_io_mode how;
  struct rb_io_encoding e = {0};
  VALUE permissions = Qnil;
  rb_io_extract_modeenc(&given, &permissions, options, &flags, &how, &e);
  if (FIXNUM_P(given)) given = given == original || FIX2INT(given) == flags ? ID2SYM(rb_intern("the_flags")) : rb_str_append(rb_str_new_cstr("other flags: "), names_of(FIX2INT(given)));
  return rb_ary_new_from_args(8, given, permissions, names_of(flags), rb_sprintf("%x", (int)how), name_of(e.enc), name_of(e.enc2), rb_sprintf("%x", e.ecflags), e.ecopts);
}
static VALUE writes(VALUE self, VALUE io, VALUE all)
{
  int n = (int)RARRAY_LEN(all);
  VALUE *a = ALLOCA_N(VALUE, n + 1);
  for (int i = 0; i < n; i++) a[i] = rb_ary_entry(all, i);
  VALUE first = rb_io_puts(n, a, io);
  return rb_ary_new_from_args(2, first, rb_io_print(n, a, io));
}
static VALUE formats(int argc, VALUE *argv, VALUE self) { VALUE none = rb_io_printf(argc - 1, argv + 1, argv[0]); return rb_ary_new_from_args(2, none, rb_str_format(argc - 2, argv + 2, argv[1])); }
static VALUE adds(VALUE self, VALUE io, VALUE s) { return RBOOL(rb_io_addstr(rb_io_taint_check(io), s) == io); }
static VALUE separators(VALUE self) { return rb_ary_new_from_args(5, rb_rs, rb_default_rs, rb_output_rs, rb_output_fs, RBOOL(rb_rs == rb_default_rs)); }
static VALUE at_end(VALUE self) { rb_eof_error(); return Qnil; }
static VALUE is_frozen(VALUE self, VALUE s, VALUE proc) { VALUE before = RBOOL(OBJ_FROZEN(s)); rb_proc_call(proc, rb_ary_new()); return rb_ary_new_from_args(3, before, RBOOL(OBJ_FROZEN(s)), RBOOL(SPECIAL_CONST_P(s) || OBJ_FROZEN_RAW(s))); }
static VALUE kept;
static VALUE keeps(VALUE self, VALUE v) { return kept = v; }
static VALUE kept_frozen(VALUE self) { return RBOOL(OBJ_FROZEN(kept)); }

/* ---- errors of the system */

static VALUE fails(VALUE self, VALUE how, VALUE number, VALUE text)
{
  const char *p = NIL_P(text) ? 0 : StringValueCStr(text);
  static const int numbers[] = {ENOENT, EINVAL, EACCES, EAGAIN, EDEADLK, ECONNREFUSED, ETIMEDOUT, ENOTEMPTY, ENAMETOOLONG};
  int n = numbers[NUM2INT(number)];
  switch (FIX2INT(how)) {
    case 0: rb_syserr_fail(n, p);
    case 1: rb_syserr_fail_str(n, text);
    case 2: errno = n; rb_sys_fail(p);
    case 3: errno = n; rb_sys_fail_str(text);
  }
  return rb_syserr_new(n, p);
}
static VALUE unopened(VALUE self) { if (open("/no/such/file", O_RDONLY) < 0) rb_sys_fail("open"); return Qnil; }
static VALUE unknown(VALUE self) { rb_notimplement(); return Qnil; }
static VALUE warns(VALUE self, VALUE category) { rb_category_warn(FIX2INT(category), "number %d", 1); rb_category_warning(FIX2INT(category), "number %d", 2); return Qnil; }

/* ---- numbers */

static VALUE compares(VALUE self, VALUE result) { return INT2FIX(rb_cmpint(result, INT2FIX(1), rb_str_new_cstr("b"))); }
static VALUE coerces(VALUE self, VALUE x, VALUE y, VALUE op, VALUE how)
{
  switch (FIX2INT(how)) {
    case 0: return rb_num_coerce_bin(x, y, rb_to_id(op));
    case 1: return rb_num_coerce_cmp(x, y, rb_to_id(op));
  }
  return rb_num_coerce_relop(x, y, rb_to_id(op));
}
static VALUE rational(VALUE self, VALUE a, VALUE b) { VALUE r = rb_rational_new(a, b); return rb_ary_new_from_args(3, r, rb_rational_num(r), rb_rational_den(r)); }
static VALUE power(VALUE self, VALUE x, VALUE n) { return rb_int_positive_pow(NUM2LONG(x), NUM2ULONG(n)); }
static VALUE digits(VALUE self, VALUE s, VALUE n, VALUE base)
{
  size_t length;
  int overflow;
  unsigned long v = ruby_scan_digits(StringValueCStr(s), NUM2LONG(n), NUM2INT(base), &length, &overflow);
  return rb_ary_new_from_args(3, overflow ? Qnil : ULONG2NUM(v), SIZET2NUM(length), INT2FIX(overflow));
}
static VALUE number(VALUE self, VALUE s, VALUE base)
{
  char *p = StringValueCStr(s), *end = 0;
  errno = 0;
  unsigned long v = ruby_strtoul(p, &end, NUM2INT(base));
  int error = errno;
  size_t hex, octal;
  unsigned long h = ruby_scan_hex(p, 3, &hex), o = ruby_scan_oct(p, 3, &octal);
  return rb_ary_new_from_args(7, ULONG2NUM(v), end ? INT2FIX(end - p) : Qnil, INT2FIX(error), ULONG2NUM(h), SIZET2NUM(hex), ULONG2NUM(o), SIZET2NUM(octal));
}
static VALUE prints(VALUE self)
{
  char small[8], large[64];
  int n = snprintf(small, sizeof small, "%05d|%s", 42, "long text"), m = ruby_snprintf(large, sizeof large, "%c%02ld.%%m %.3f %lx", 'H', 7L, 1.5, 255L);
  return rb_ary_new_from_args(4, INT2FIX(n), rb_str_new_cstr(small), INT2FIX(m), rb_str_new_cstr(large));
}
static VALUE hashes(VALUE self, VALUE v) { return rb_hash(v); }
static VALUE same_hash(VALUE self, VALUE a, VALUE b) { return RBOOL(rb_memhash(RSTRING_PTR(a), RSTRING_LEN(a)) == rb_memhash(RSTRING_PTR(b), RSTRING_LEN(b))); }

/* ---- the rest */

static VALUE copies_variables(VALUE self, VALUE to, VALUE from) { rb_copy_generic_ivar(to, from); return to; }
static VALUE marshals(VALUE self, VALUE v) { return rb_marshal_load(rb_marshal_dump(v, Qnil)); }
static VALUE global(VALUE self, VALUE v) { VALUE before = rb_gv_get("$texts_test"); rb_gv_set("texts_test", v); return rb_ary_new_from_args(2, before, rb_gv_get("texts_test")); }
static VALUE freezes(VALUE self, VALUE a) { return rb_ary_freeze(a); }
static VALUE hidden(VALUE self)
{
  VALUE m = rb_define_module_under(self, "only_in_c");
  return rb_ary_new_from_args(4, m, RBOOL(m == rb_define_module_under(self, "only_in_c")), RBOOL(rb_const_defined(self, rb_intern("only_in_c"))), rb_const_get(self, rb_intern("only_in_c")));
}
static VALUE count(int argc, VALUE *argv, VALUE self) { RETURN_ENUMERATOR(self, argc, argv); rb_yield(rb_ary_new_from_values(argc, argv)); return INT2FIX(rb_keyword_given_p()); }
static VALUE passes_keywords(int argc, VALUE *argv, VALUE self) { return rb_funcallv_kw(argv[0], rb_intern("call"), argc - 1, argv + 1, RB_PASS_CALLED_KEYWORDS); }
static VALUE as_keywords(int argc, VALUE *argv, VALUE self) { return rb_funcallv_kw(argv[1], rb_intern("call"), argc - 2, argv + 2, FIX2INT(argv[0])); }

/* flags that an extension has for its own objects */
static const rb_data_type_t marked_type = {"marked", {0}};
static VALUE marked_new(VALUE self) { VALUE v = TypedData_Wrap_Struct(rb_cObject, &marked_type, 0); FL_SET_RAW(v, FL_USER4 | FL_USER6); return v; }
static VALUE marked(VALUE self, VALUE v) { VALUE all = rb_ary_new_from_args(4, RBOOL(FL_TEST_RAW(v, FL_USER4)), RBOOL(FL_TEST_RAW(v, FL_USER5)), RBOOL(FL_TEST_RAW(v, FL_USER6)), RBOOL(OBJ_FROZEN(v))); FL_UNSET_RAW(v, FL_USER6); return all; }

/* ---- bytes that C writes in several steps */

static VALUE value_cstr(VALUE self, VALUE s);

static VALUE in_steps(VALUE self, VALUE start, VALUE encoding)
{
  VALUE s = rb_str_buf_new(10);
  rb_str_cat(s, RSTRING_PTR(start), RSTRING_LEN(start));
  rb_str_modify_expand(s, 100);
  long n = RSTRING_LEN(s);
  memcpy(RSTRING_PTR(s) + n, "abc", 3);
  if (!NIL_P(encoding)) rb_enc_associate(s, rb_to_encoding(encoding));
  memcpy(RSTRING_PTR(s) + n + 3, "def", 3);
  VALUE seen = rb_str_new(RSTRING_PTR(s), n); /* the length is still the old one */
  rb_str_set_len(s, n + 5);
  VALUE ended = RBOOL(RSTRING_PTR(s)[n + 5] == 0);
  rb_str_modify_expand(s, 1000);
  memcpy(RSTRING_END(s), "ghijklmnopqrstuvwxyz", 20);
  rb_str_modify_expand(s, 100000);
  if (RSTRING_PTR(s)[n + 5 + 19] == 'z') rb_str_set_len(s, n + 5 + 20);
  return rb_ary_new_from_args(3, seen, ended, s);
}

/* C writes after the end, and something that changes nothing there happens before C sets the length */
static VALUE ahead(VALUE self, VALUE s, VALUE what, VALUE encoding)
{
  rb_str_modify_expand(s, 100);
  long n = RSTRING_LEN(s);
  memcpy(RSTRING_PTR(s) + n, "abcdefgh", 8);
  switch (FIX2INT(what)) {
    case 0: rb_str_cat(s, "", 0); break;
    case 1: rb_str_append(s, rb_str_new(0, 0)); break;
    case 2: rb_enc_associate(s, rb_to_encoding(encoding)); break;
    case 3: ENCODING_SET(s, rb_to_encoding_index(encoding)); break;
  }
  (void)RSTRING_PTR(s);
  rb_str_set_len(s, n + 8);
  return s;
}

/* C writes over the zero and never sets a length */
static VALUE cstr_again(VALUE self, VALUE s)
{
  rb_str_modify_expand(s, 100);
  memcpy(RSTRING_END(s), "XYXYXYXY\0\0\0", 12);
  return value_cstr(self, s);
}

static VALUE cstr_frozen(VALUE self, VALUE s, VALUE encoding)
{
  rb_str_modify_expand(s, 100);
  memcpy(RSTRING_END(s), "XYXYXYXY\0\0\0", 12);
  ENCODING_SET(s, rb_to_encoding_index(encoding));
  return value_cstr(self, rb_obj_freeze(s));
}

static VALUE new_array(VALUE self, VALUE n) { return rb_ary_new_capa(NUM2LONG(n)); }

/* the zeros after the bytes, at most as many as a character has */
static VALUE zeros(VALUE self, VALUE s)
{
  int n = 0, wide = rb_enc_mbminlen(rb_enc_get(s));
  while (n < wide && !RSTRING_END(s)[n]) n++;
  return INT2FIX(n);
}

/* Ruby code changes the string in between */
static VALUE zeros_around(VALUE self, VALUE s)
{
  VALUE before = zeros(self, s);
  rb_yield(s);
  VALUE after = zeros(self, s);
  return rb_ary_new_from_args(3, before, after, rb_str_new(RSTRING_PTR(s), RSTRING_LEN(s)));
}

static VALUE set_inlined(VALUE self, VALUE s, VALUE encoding)
{
  ENCODING_SET_INLINED(s, rb_to_encoding_index(encoding));
  int first = ENCODING_GET(s);
  RB_ENCODING_SET_INLINED(s, first);
  return rb_ary_new_from_args(2, rb_enc_from_encoding(rb_enc_from_index(first)), s);
}

static VALUE value_cstr(VALUE self, VALUE s)
{
  const char *p = StringValueCStr(s);
  long n = 0, wide = rb_enc_mbminlen(rb_enc_get(s));
  while (memcmp(p + n, "\0\0\0", wide)) n += wide;
  return rb_str_new(p, n);
}

static VALUE expand(VALUE self, VALUE s, VALUE n) { rb_str_modify_expand(s, NUM2LONG(n)); return s; }

void Init_texts_test(void)
{
  VALUE t = rb_define_module("TextsTest");
#define F(name, n) rb_define_singleton_method(t, #name, name, n);
  F(heads, 1) F(codes, 1) F(nothing, 1) F(code_length, 2) F(character, 2) F(encodings, 1) F(compatible, 2) F(check, 2) F(copies_encoding, 2) F(part, 3) F(adds_ascii, 1)
  F(strings, 0) F(wide, 0) F(matches, 2) F(matches_alone, 2) F(calls, 2) F(replaces, 2) F(yields, 1) F(each_matches, 2) F(line, 1) F(groups, 1) F(regexps, 2)
  F(formats_letter, 1) F(formats_float, 2) F(mode, 2) F(writes, 2) F(formats, -1) F(adds, 2) F(separators, 0) F(at_end, 0) F(is_frozen, 2) F(keeps, 1) F(kept_frozen, 0) F(fails, 3) F(unopened, 0) F(unknown, 0) F(warns, 1)
  F(compares, 1) F(coerces, 4) F(rational, 2) F(power, 2) F(digits, 3) F(number, 2) F(prints, 0) F(hashes, 1) F(same_hash, 2)
  F(copies_variables, 2) F(marshals, 1) F(global, 1) F(freezes, 1) F(hidden, 0) F(count, -1) F(passes_keywords, -1) F(as_keywords, -1) F(marked_new, 0) F(marked, 1)
  rb_define_global_const("TEXTS_TEST", INT2FIX(5));
  F(in_steps, 2) F(zeros, 1) F(zeros_around, 1) F(set_inlined, 2) F(value_cstr, 1) F(expand, 2)
  F(ahead, 3) F(cstr_again, 1) F(cstr_frozen, 2) F(new_array, 1)
  rb_gc_register_address(&kept);
}
