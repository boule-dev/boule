/* Conversions between encodings in steps. An rb_econv_t is an Encoding::Converter. Part of boule.c */

VALUE boule_econv_open(const char *from, const char *to, int flags);
VALUE boule_econv_unknown(const char *from, const char *to, int flags);
VALUE boule_econv_error(VALUE converter);
int boule_econv_convert(VALUE converter, const unsigned char **places, const unsigned char *input_end, unsigned char *output_end, int flags);
VALUE boule_econv_insert_encoding(VALUE converter);
int boule_econv_insert(VALUE converter, const unsigned char *p, long n, const char *encoding, int as_replacement);
int boule_econv_decorate(VALUE converter, const char *name, int first);
void boule_econv_leave_newlines(VALUE converter);
int boule_econv_put_back(VALUE converter, unsigned char *p, int n);

struct rb_econv_t { VALUE converter; };

rb_econv_t *rb_econv_open(const char *from, const char *to, int flags)
{
  VALUE converter = boule_econv_open(from, to, flags);
  if (NIL_P(converter)) return NULL;
  rb_econv_t *c = ALLOC(rb_econv_t);
  c->converter = converter;
  rb_gc_register_address(&c->converter);
  return c;
}
void rb_econv_close(rb_econv_t *c)
{
  rb_gc_unregister_address(&c->converter);
  xfree(c);
}
VALUE rb_econv_open_exc(const char *from, const char *to, int flags) { return boule_econv_unknown(from, to, flags); }
int rb_econv_has_convpath_p(const char *from, const char *to) { return st_locale_insensitive_strcasecmp(from, to) && !NIL_P(boule_econv_open(from, to, 0)); }

int rb_econv_prepare_opts(VALUE options, VALUE *others) { return rb_econv_prepare_options(options, others, 0); }
int rb_econv_set_replacement(rb_econv_t *c, const unsigned char *p, size_t n, const char *encoding) { return boule_econv_insert(c->converter, p, n, encoding, 1); }
rb_econv_t *rb_econv_open_opts(const char *from, const char *to, int flags, VALUE options)
{
  if (!NIL_P(options) && !(RB_TYPE_P(options, T_HASH) && OBJ_FROZEN(options))) rb_bug("rb_econv_open_opts called with invalid opthash");
  VALUE replacement = NIL_P(options) ? Qnil : rb_hash_aref(options, ID2SYM(rb_intern("replace")));
  rb_econv_t *c = rb_econv_open(from, to, flags);
  if (!c || NIL_P(replacement)) return c;
  if (!rb_econv_set_replacement(c, (const unsigned char *)RSTRING_PTR(replacement), RSTRING_LEN(replacement), rb_enc_name(rb_enc_get(replacement)))) return c;
  rb_econv_close(c);
  return NULL;
}

rb_econv_result_t rb_econv_convert(rb_econv_t *c, const unsigned char **input, const unsigned char *input_end, unsigned char **output, unsigned char *output_end, int flags)
{
  const unsigned char *places[] = {input ? *input : NULL, output ? *output : NULL};
  int result = boule_econv_convert(c->converter, places, input ? input_end : NULL, output ? output_end : NULL, flags);
  if (input) *input = places[0];
  if (output) *output = (unsigned char *)places[1];
  return result;
}
VALUE rb_econv_make_exception(rb_econv_t *c) { return boule_econv_error(c->converter); }
void rb_econv_check_error(rb_econv_t *c)
{
  VALUE error = rb_econv_make_exception(c);
  if (!NIL_P(error)) rb_exc_raise(error);
}

VALUE rb_econv_append(rb_econv_t *c, const char *p, long n, VALUE to, int flags)
{
  const unsigned char *at = (const unsigned char *)p, *end = at + n;
  rb_econv_result_t result;
  if (NIL_P(to)) to = rb_str_buf_new(n);
  do {
    long length = RSTRING_LEN(to), room = (end - at) + 64;
    rb_str_modify_expand(to, room);
    unsigned char *start = (unsigned char *)RSTRING_PTR(to) + length, *made = start;
    result = rb_econv_convert(c, &at, end, &made, start + room, flags);
    rb_str_set_len(to, length + (made - start));
    rb_econv_check_error(c);
  } while (result == econv_destination_buffer_full);
  return to;
}
VALUE rb_econv_substr_append(rb_econv_t *c, VALUE from, long start, long n, VALUE to, int flags)
{
  from = rb_str_new_frozen(from);
  to = rb_econv_append(c, RSTRING_PTR(from) + start, n, to, flags);
  RB_GC_GUARD(from);
  return to;
}
VALUE rb_econv_str_append(rb_econv_t *c, VALUE from, VALUE to, int flags) { return rb_econv_substr_append(c, from, 0, RSTRING_LEN(from), to, flags); }
VALUE rb_econv_substr_convert(rb_econv_t *c, VALUE from, long start, long n, int flags) { return rb_econv_substr_append(c, from, start, n, Qnil, flags); }
VALUE rb_econv_str_convert(rb_econv_t *c, VALUE from, int flags) { return rb_econv_str_append(c, from, Qnil, flags); }

/* A name that stays: symbols are never freed */
static const char *kept_name(VALUE name) { return RSTRING_LEN(name) ? rb_id2name(rb_intern_str(name)) : ""; }
const char *rb_econv_encoding_to_insert_output(rb_econv_t *c) { return kept_name(boule_econv_insert_encoding(c->converter)); }
int rb_econv_insert_output(rb_econv_t *c, const unsigned char *p, size_t n, const char *encoding) { return boule_econv_insert(c->converter, p, n, encoding, 0); }
const char *rb_econv_asciicompat_encoding(const char *name)
{
  VALUE e = CALL(rb_path2class("Encoding::Converter"), "asciicompat_encoding", 1, rb_str_new_cstr(name));
  return NIL_P(e) ? NULL : kept_name(CALL(e, "name", 0));
}
int rb_econv_decorate_at_first(rb_econv_t *c, const char *name) { return boule_econv_decorate(c->converter, name, 1); }
int rb_econv_decorate_at_last(rb_econv_t *c, const char *name) { return boule_econv_decorate(c->converter, name, 0); }
void rb_econv_binmode(rb_econv_t *c) { boule_econv_leave_newlines(c->converter); }
int rb_econv_putbackable(rb_econv_t *c) { return boule_econv_put_back(c->converter, NULL, 0); }
void rb_econv_putback(rb_econv_t *c, unsigned char *p, int n) { if (n) boule_econv_put_back(c->converter, p, n); }
