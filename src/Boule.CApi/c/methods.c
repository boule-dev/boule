/* Functions of the API that are methods of Ruby or little more. Part of boule.c */

static VALUE yes_or_no(VALUE v) { return RTEST(v) ? Qtrue : Qfalse; }

/* ---- one method each */

#define METHOD0(function, name) VALUE function(VALUE v) { return CALL(v, name, 0); }
#define METHOD1(function, name) VALUE function(VALUE v, VALUE x) { return CALL(v, name, 1, x); }
#define METHOD_WITH_BLOCK(function, name) VALUE function(VALUE v) { return rb_funcall_passing_block(v, rb_intern(name), 0, NULL); }
#define METHOD_ANY(function, name) VALUE function(int argc, const VALUE *argv, VALUE v) { return rb_funcall_passing_block(v, rb_intern(name), argc, argv); }
#define FUNCTION_ANY(function, module, name) VALUE function(int argc, const VALUE *argv) { return rb_funcallv(module, rb_intern(name), argc, argv); }

METHOD0(rb_ary_sort_bang, "sort!")
METHOD1(rb_ary_assoc, "assoc")
METHOD1(rb_ary_rassoc, "rassoc")
METHOD1(rb_ary_plus, "+")
METHOD1(rb_ary_cmp, "<=>")
METHOD0(rb_ary_to_s, "to_s")

METHOD1(rb_big_plus, "+")
METHOD1(rb_big_minus, "-")
METHOD1(rb_big_mul, "*")
METHOD1(rb_big_div, "/")
METHOD1(rb_big_idiv, "div")
METHOD1(rb_big_modulo, "%")
METHOD1(rb_big_divmod, "divmod")
METHOD1(rb_big_pow, "**")
METHOD1(rb_big_and, "&")
METHOD1(rb_big_or, "|")
METHOD1(rb_big_xor, "^")
METHOD1(rb_big_lshift, "<<")
METHOD1(rb_big_eq, "==")
METHOD1(rb_big_eql, "eql?")

METHOD0(rb_complex_real, "real")
METHOD0(rb_complex_imag, "imaginary")
METHOD0(rb_complex_abs, "abs")
METHOD0(rb_complex_arg, "arg")
METHOD0(rb_complex_uminus, "-@")
METHOD0(rb_complex_conjugate, "conjugate")
METHOD1(rb_complex_plus, "+")
METHOD1(rb_complex_minus, "-")
METHOD1(rb_complex_mul, "*")
METHOD1(rb_complex_div, "/")
METHOD1(rb_complex_pow, "**")
METHOD0(rb_flt_rationalize, "rationalize")
METHOD1(rb_flt_rationalize_with_prec, "rationalize")

METHOD_ANY(rb_class_instance_methods, "instance_methods")
METHOD_ANY(rb_class_public_instance_methods, "public_instance_methods")
METHOD_ANY(rb_class_protected_instance_methods, "protected_instance_methods")
METHOD_ANY(rb_class_private_instance_methods, "private_instance_methods")
METHOD_ANY(rb_obj_singleton_methods, "singleton_methods")
METHOD_ANY(rb_mod_constants, "constants")
METHOD_ANY(rb_mod_class_variables, "class_variables")
METHOD_ANY(rb_obj_instance_eval, "instance_eval")
METHOD_ANY(rb_obj_instance_exec, "instance_exec")
METHOD_ANY(rb_mod_module_exec, "module_exec")
METHOD0(rb_mod_included_modules, "included_modules")
METHOD1(rb_mod_include_p, "include?")
METHOD1(rb_mod_remove_cvar, "remove_class_variable")
METHOD0(rb_class_subclasses, "subclasses")
METHOD0(rb_class_attached_object, "attached_object")
METHOD1(rb_obj_remove_instance_variable, "remove_instance_variable")

METHOD_WITH_BLOCK(rb_hash_delete_if, "delete_if")
METHOD0(rb_io_binmode, "binmode")
METHOD0(rb_io_eof, "eof?")
METHOD0(rb_io_getbyte, "getbyte")
METHOD0(rb_io_gets, "gets")
METHOD1(rb_io_ungetbyte, "ungetbyte")
METHOD1(rb_io_ungetc, "ungetc")
METHOD0(rb_str_dump, "dump")
METHOD0(rb_str_succ, "succ")
METHOD0(rb_set_clear, "clear")
METHOD0(rb_thread_run, "run")
METHOD0(rb_thread_kill, "kill")
METHOD0(rb_thread_wakeup, "wakeup")

FUNCTION_ANY(rb_f_kill, rb_mProcess, "kill")
FUNCTION_ANY(rb_f_abort, rb_mKernel, "abort")
FUNCTION_ANY(rb_f_exit, rb_mKernel, "exit")
FUNCTION_ANY(rb_file_s_expand_path, rb_cFile, "expand_path")
FUNCTION_ANY(rb_file_s_absolute_path, rb_cFile, "absolute_path")
VALUE rb_f_global_variables(void) { return CALL(rb_mKernel, "global_variables", 0); }
VALUE rb_proc_times(VALUE none) { return CALL(rb_mProcess, "times", 0); }
VALUE rb_env_clear(void) { return CALL(rb_const_get(rb_cObject, rb_intern("ENV")), "clear", 0); }
VALUE rb_get_argv(void) { return rb_const_get(rb_cObject, rb_intern("ARGV")); }
VALUE rb_gets(void) { return CALL(rb_mKernel, "gets", 0); }
VALUE rb_dir_getwd(void) { return CALL(rb_cDir, "pwd", 0); }
struct thread { VALUE (*f)(void *); void *data; };
static VALUE run_thread(RB_BLOCK_CALL_FUNC_ARGLIST(yielded, data))
{
  struct thread t = *(struct thread *)data;
  xfree((void *)data);
  return t.f(t.data);
}
VALUE rb_thread_create(VALUE (*f)(void *), void *data)
{
  struct thread *t = ALLOC(struct thread);
  t->f = f, t->data = data;
  return rb_block_call(rb_cThread, rb_intern("new"), 0, NULL, run_thread, (VALUE)t);
}
VALUE rb_thread_main(void) { return CALL(rb_cThread, "main", 0); }
VALUE rb_thread_stop(void) { return CALL(rb_cThread, "stop", 0); }
void rb_thread_sleep_deadly(void) { CALL(rb_mKernel, "sleep", 0); }
VALUE rb_locale_charmap(VALUE none) { return CALL(rb_cEncoding, "locale_charmap", 0); }
VALUE rb_make_backtrace(void) { return CALL(rb_mKernel, "caller", 1, INT2FIX(0)); }

/* ---- calls with keywords, and with a block */

VALUE boule_call(VALUE receiver, ID method, int argc, const VALUE *argv, VALUE block, int keywords, int only_public);
VALUE rb_funcall_with_block_kw(VALUE receiver, ID method, int argc, const VALUE *argv, VALUE block, int keywords) { return boule_call(receiver, method, argc, argv, block, keywords, 1); }
VALUE rb_funcallv_public_kw(VALUE receiver, ID method, int argc, const VALUE *argv, int keywords) { return boule_call(receiver, method, argc, argv, Qnil, keywords, 1); }
VALUE rb_proc_call_with_block_kw(VALUE p, int argc, const VALUE *argv, VALUE block, int keywords) { return boule_call(p, rb_intern("call"), argc, argv, block, keywords, 0); }
VALUE rb_check_funcall_kw(VALUE receiver, ID method, int argc, const VALUE *argv, int keywords)
{
  if (!keywords || !rb_obj_respond_to(receiver, method, 1)) return rb_check_funcall(receiver, method, argc, argv);
  return rb_funcallv_kw(receiver, method, argc, argv, keywords);
}
static VALUE method_object(VALUE m)
{
  static const rb_data_type_t type = {"method"};
  if (RTEST(rb_obj_is_kind_of(m, rb_cUnboundMethod))) rb_raise(rb_eTypeError, "can't call unbound method; bind first");
  if (!RTEST(rb_obj_is_method(m))) rb_check_typeddata(m, &type);
  return m;
}
VALUE rb_obj_is_method(VALUE v) { return yes_or_no(rb_obj_is_kind_of(v, rb_cMethod)); }
VALUE rb_method_call_with_block_kw(int argc, const VALUE *argv, VALUE m, VALUE block, int keywords) { return boule_call(method_object(m), rb_intern("call"), argc, argv, block, keywords, 0); }
VALUE rb_method_call_with_block(int argc, const VALUE *argv, VALUE m, VALUE block) { return rb_method_call_with_block_kw(argc, argv, m, block, RB_NO_KEYWORDS); }
VALUE rb_method_call_kw(int argc, const VALUE *argv, VALUE m, int keywords)
{
  return rb_method_call_with_block_kw(argc, argv, m, rb_block_given_p() ? rb_block_proc() : Qnil, keywords);
}
VALUE rb_method_call(int argc, const VALUE *argv, VALUE m) { return rb_method_call_kw(argc, argv, m, RB_NO_KEYWORDS); }
VALUE rb_yield_splat_kw(VALUE a, int keywords)
{
  a = rb_convert_type(a, T_ARRAY, "Array", "to_a");
  return rb_yield_values_kw((int)RARRAY_LEN(a), RARRAY_CONST_PTR(a), keywords);
}
VALUE rb_yield_block(RB_BLOCK_CALL_FUNC_ARGLIST(yielded, data))
{
  return boule_call(rb_block_proc(), rb_intern("yield"), argc, argv, blockarg, rb_keyword_given_p(), 0);
}
VALUE rb_class_new_instance_pass_kw(int argc, const VALUE *argv, VALUE c)
{
  VALUE v = rb_obj_alloc(c);
  rb_obj_call_init_kw(v, argc, argv, RB_PASS_CALLED_KEYWORDS);
  return v;
}
VALUE rb_each(VALUE v) { return rb_funcall_passing_block(v, rb_intern("each"), 0, NULL); }

/* A method that calls f, so that f has a block */
static VALUE call_iterator(VALUE self, VALUE f, VALUE data) { return ((VALUE (*)(VALUE))(uintptr_t)NUM2ULL(f))((VALUE)NUM2ULL(data)); }
VALUE rb_iterate(VALUE (*f)(VALUE), VALUE data, rb_block_call_func_t block, VALUE block_data)
{
  static VALUE caller;
  if (!caller) {
    rb_gc_register_address(&caller);
    caller = rb_obj_alloc(rb_cObject);
    rb_define_singleton_method(caller, "iterate", (VALUE (*)(ANYARGS))call_iterator, 2);
  }
  VALUE a[] = {ULL2NUM((uintptr_t)f), ULL2NUM(data)}; /* data may be a pointer */
  return rb_block_call(caller, rb_intern("iterate"), 2, a, block, block_data);
}

/* ---- Array and Hash */

void rb_mem_clear(VALUE *p, long n) { while (n-- > 0) *p++ = Qnil; }
VALUE rb_ary_delete(VALUE a, VALUE v) { return rb_funcall_passing_block(a, rb_intern("delete"), 1, &v); }
VALUE rb_ary_sort(VALUE a) { return rb_ary_sort_bang(rb_ary_dup(a)); }
VALUE rb_ary_rotate(VALUE a, long n) { rb_check_frozen(a); return RARRAY_LEN(a) > 1 && n % RARRAY_LEN(a) ? CALL(a, "rotate!", 1, LONG2NUM(n)) : Qnil; }
VALUE rb_ary_hidden_new(long n) { return rb_ary_new_capa(n); }
VALUE rb_ary_resurrect(VALUE a) { return rb_ary_dup(a); }
VALUE rb_ary_shared_with_p(VALUE a, VALUE b) { return Qfalse; }
void rb_ary_free(VALUE a) {}
VALUE rb_get_values_at(VALUE v, long length, int argc, const VALUE *argv, VALUE (*f)(VALUE, long))
{
  VALUE all = rb_ary_new_capa(argc);
  for (int i = 0; i < argc; i++) {
    long first, n;
    if (RB_FIXNUM_P(argv[i]) || !RTEST(rb_range_beg_len(argv[i], &first, &n, length, 1))) rb_ary_push(all, f(v, NUM2LONG(argv[i])));
    else for (long j = first; j < first + n; j++) rb_ary_push(all, j < length ? f(v, j) : Qnil);
  }
  return all;
}

HIDDEN VALUE rb_ident_hash_new(void) { return CALL(rb_hash_new(), "compare_by_identity", 0); }
struct update { VALUE hash; rb_hash_update_func *f; };
static int update_one(VALUE k, VALUE v, VALUE p)
{
  struct update *u = (struct update *)p;
  VALUE old = u->f ? rb_hash_lookup2(u->hash, k, Qundef) : Qundef;
  rb_hash_aset(u->hash, k, old == Qundef ? v : u->f(k, old, v));
  return ST_CONTINUE;
}
VALUE rb_hash_update_by(VALUE hash, VALUE from, rb_hash_update_func *f)
{
  struct update u = {hash, f};
  rb_check_frozen(hash);
  rb_hash_foreach(rb_convert_type(from, T_HASH, "Hash", "to_hash"), update_one, (VALUE)&u);
  return hash;
}

size_t rb_set_size(VALUE set) { return NUM2SIZET(CALL(set, "size", 0)); }
bool rb_set_lookup(VALUE set, VALUE v) { return RTEST(CALL(set, "include?", 1, v)); }
bool rb_set_delete(VALUE set, VALUE v) { return !NIL_P(CALL(set, "delete?", 1, v)); }
void rb_set_foreach(VALUE set, int (*f)(VALUE v, VALUE data), VALUE data)
{
  VALUE all = CALL(set, "to_a", 0);
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE v = rb_ary_entry(all, i);
    int next = f(v, data);
    if (next == ST_DELETE) rb_set_delete(set, v);
    if (next == ST_STOP) return;
  }
}

/* ---- numbers */

void rb_num_zerodiv(void) { rb_raise(rb_eZeroDivError, "divided by 0"); }
short rb_num2short(VALUE v) { return to_short(LONG2NUM(rb_num2long(v)), SHRT_MIN, SHRT_MAX, "short"); }
short rb_fix2short(VALUE v) { return rb_num2short(v); }
unsigned short rb_fix2ushort(VALUE v) { return rb_num2ushort(v); }
long rb_big2long(VALUE v) { return rb_num2long(v); }
unsigned long rb_big2ulong(VALUE v) { return rb_num2ulong(v); }
double rb_big2dbl(VALUE v)
{
  double d = RFLOAT_VALUE(CALL(v, "to_f", 0));
  if (isinf(d)) rb_warning("out of Float range");
  return d;
}
#define PACKED (INTEGER_PACK_LSWORD_FIRST | INTEGER_PACK_NATIVE_BYTE_ORDER | INTEGER_PACK_2COMP)
void rb_big_pack(VALUE v, unsigned long *to, long n) { rb_integer_pack(v, to, n, sizeof(long), 0, PACKED); }
VALUE rb_big_unpack(unsigned long *from, long n) { return rb_integer_unpack(from, n, sizeof(long), 0, PACKED); }
int rb_bigzero_p(VALUE v) { return RTEST(rb_equal(v, INT2FIX(0))); }
VALUE rb_big_clone(VALUE v) { return v; } /* they never change */
VALUE rb_dbl_cmp(double a, double b) { return isnan(a) || isnan(b) ? Qnil : INT2FIX((a > b) - (a < b)); }
VALUE rb_num_coerce_bit(VALUE x, VALUE y, ID operator) { return rb_num_coerce_bin(x, y, operator); }
VALUE rb_check_to_integer(VALUE v, const char *method)
{
  if (RB_INTEGER_TYPE_P(v)) return v;
  v = rb_check_funcall(v, rb_intern(method), 0, NULL);
  return v != Qundef && RB_INTEGER_TYPE_P(v) ? v : Qnil;
}
VALUE rb_to_float(VALUE v)
{
  if (RB_FLOAT_TYPE_P(v)) return v;
  if (!RTEST(rb_obj_is_kind_of(v, rb_cNumeric))) rb_raise(rb_eTypeError, "can't convert %"PRIsVALUE" into Float", label(v));
  return rb_convert_type(v, T_FLOAT, "Float", "to_f");
}
#undef rb_complex_raw
#undef rb_rational_raw
VALUE rb_complex_raw(VALUE a, VALUE b) { return rb_complex_new(a, b); }
VALUE rb_rational_raw(VALUE a, VALUE b) { return rb_rational_new(a, b); }
VALUE rb_complex_new_polar(VALUE abs, VALUE arg) { return CALL(rb_cComplex, "polar", 2, abs, arg); }
VALUE rb_dbl_complex_new(double a, double b) { return rb_complex_new(DBL2NUM(a), DBL2NUM(b)); }
#undef rb_Complex
VALUE rb_Complex(VALUE a, VALUE b) { return CALL(rb_mKernel, "Complex", 2, a, b); }

/* Like rb_range_beg_len, but nil instead of an error. error: 1 if the start may be after the end */
static VALUE beg_len(rb_arithmetic_sequence_components_t *c, long *first, long *n, long length, int error)
{
  long begin = NIL_P(c->begin) ? 0 : NUM2LONG(c->begin), end = NIL_P(c->end) ? -1 : NUM2LONG(c->end);
  if (begin < 0 && (begin += length) < 0) return Qnil;
  if (end < 0) end += length;
  if (!c->exclude_end || NIL_P(c->end)) end++;
  if (error != 1) {
    if (begin > length) return Qnil;
    if (end > length) end = length;
  }
  *first = begin, *n = end > begin ? end - begin : 0;
  return Qtrue;
}
VALUE rb_arithmetic_sequence_beg_len_step(VALUE v, long *first, long *n, long *step, long length, int error)
{
  rb_arithmetic_sequence_components_t c;
  if (!rb_arithmetic_sequence_extract(v, &c)) return Qfalse;
  *step = NIL_P(c.step) ? 1 : NUM2LONG(c.step);
  if (*step < 0) {
    if (c.exclude_end && !NIL_P(c.end)) c.end = LONG2NUM(NUM2LONG(c.end) + 1), c.exclude_end = 0;
    VALUE begin = c.begin;
    c.begin = c.end, c.end = begin;
  }
  if (error || (*step >= -1 && *step <= 1)) return beg_len(&c, first, n, length, error);
  if (beg_len(&c, first, n, length, 1) != Qtrue || *first > length || *n > length) rb_raise(rb_eRangeError, "%+"PRIsVALUE" out of range", v);
  return Qtrue;
}

/* ---- random numbers, from a Random or something else with its methods */

VALUE rb_random_bytes(VALUE r, long n) { return CALL(r, "bytes", 1, LONG2NUM(n)); }
unsigned int rb_random_int32(VALUE r)
{
  unsigned int n;
  VALUE s = rb_random_bytes(r, sizeof(n));
  if (RSTRING_LEN(s) < (long)sizeof(n)) rb_raise(rb_eRangeError, "random data too short %ld", RSTRING_LEN(s));
  memcpy(&n, RSTRING_PTR(s), sizeof(n));
  return n;
}
double rb_random_real(VALUE r)
{
  double d = NUM2DBL(CALL(r, "rand", 0));
  if (d < 0) rb_raise(rb_eRangeError, "random number too small %g", d);
  if (d >= 1) rb_raise(rb_eRangeError, "random number too big %g", d);
  return d;
}
unsigned long rb_random_ulong_limited(VALUE r, unsigned long limit)
{
  if (!limit) return 0;
  VALUE v = rb_to_int(CALL(r, "rand", 1, CALL(ULONG2NUM(limit), "+", 1, INT2FIX(1))));
  unsigned long n = NUM2ULONG(v);
  if (RTEST(CALL(v, "<", 1, INT2FIX(0)))) rb_raise(rb_eRangeError, "random number too small %ld", n);
  if (n > limit) rb_raise(rb_eRangeError, "random number too big %ld", n);
  return n;
}
unsigned int rb_genrand_int32(void) { return rb_random_int32(rb_cRandom); }
double rb_genrand_real(void) { return rb_random_real(rb_cRandom); }
unsigned long rb_genrand_ulong_limited(unsigned long limit) { return rb_random_ulong_limited(rb_cRandom, limit); }
void rb_reset_random_seed(void) { CALL(rb_mKernel, "srand", 0); }
HIDDEN double rb_int_pair_to_real(uint32_t a, uint32_t b, int exclusive)
{
  const double scale = 1.0 / (1ull << 53);
  if (exclusive) return ((a >> 5) * 67108864.0 + (b >> 6)) * scale;
  return (double)(((uint64_t)a << 21) + (((uint64_t)b + (a >> 21)) >> 11)) * scale;
}

/* ---- strings and their encodings */

#undef rb_str_buf_cat
#undef rb_str_buf_new_cstr
VALUE rb_str_buf_cat(VALUE s, const char *p, long n) { return rb_str_cat(s, p, n); }
VALUE rb_str_buf_new_cstr(const char *p) { return rb_str_new_cstr(p); }
void rb_str_free(VALUE s) {}
long rb_str_strlen(VALUE s) { return NUM2LONG(CALL(s, "length", 0)); }
char *rb_enc_nth(const char *p, const char *end, long n, rb_encoding *e)
{
  int wide = rb_enc_mbmaxlen(e);
  if (wide == rb_enc_mbminlen(e)) return (char *)(n > (end - p) / wide ? end : p + n * wide);
  while (n-- > 0 && p < end) p += rb_enc_mbclen(p, end, e);
  return (char *)(p > end ? end : p);
}
long rb_str_sublen(VALUE s, long at)
{
  const char *p = RSTRING_PTR(s);
  return at < 0 ? at : rb_enc_strlen(p, p + at, rb_enc_get(s));
}
long rb_str_offset(VALUE s, long at) { return rb_enc_nth(RSTRING_PTR(s), RSTRING_END(s), at, rb_enc_get(s)) - RSTRING_PTR(s); }
char *rb_str_subpos(VALUE s, long first, long *n)
{
  long all = rb_str_strlen(s);
  if (*n < 0 || first > all || first < -all) return 0;
  char *from = RSTRING_PTR(s) + rb_str_offset(s, first < 0 ? first + all : first);
  *n = rb_enc_nth(from, RSTRING_END(s), *n, rb_enc_get(s)) - from;
  return from;
}
VALUE rb_str_times(VALUE s, VALUE n) { return CALL(s, "*", 1, n); }
void rb_str_update(VALUE s, long first, long n, VALUE v) { CALL(s, "[]=", 3, LONG2NUM(first), LONG2NUM(n), rb_str_to_str(v)); }
void rb_str_shared_replace(VALUE s, VALUE from) { if (s != from) rb_str_replace(s, from); }
VALUE rb_str_scrub(VALUE s, VALUE by)
{
  if (RTEST(CALL(s, "valid_encoding?", 0))) return Qnil;
  return NIL_P(by) ? rb_funcall_passing_block(s, rb_intern("scrub"), 0, NULL) : CALL(s, "scrub", 1, by);
}
VALUE rb_str_ellipsize(VALUE s, long n)
{
  if (n < 0) rb_raise(rb_eIndexError, "negative length %ld", n);
  if (rb_str_strlen(s) <= n) return s;
  VALUE dots = rb_str_encode(rb_usascii_str_new("...", n < 3 ? n : 3), rb_enc_from_encoding(rb_enc_get(s)), 0, Qnil);
  return n <= 3 ? dots : rb_str_append(rb_str_subseq(s, 0, rb_str_offset(s, n - 3)), dots);
}
int rb_str_comparable(VALUE a, VALUE b)
{
  return !RSTRING_LEN(a) || !RSTRING_LEN(b) || rb_enc_get_index(a) == rb_enc_get_index(b) || rb_enc_compatible(a, b) != NULL;
}
int rb_str_hash_cmp(VALUE a, VALUE b)
{
  return RSTRING_LEN(a) != RSTRING_LEN(b) || !rb_str_comparable(a, b) || memcmp(RSTRING_PTR(a), RSTRING_PTR(b), RSTRING_LEN(a));
}
st_index_t rb_str_hash(VALUE s)
{
  int e = rb_enc_str_coderange(s) == ENC_CODERANGE_7BIT ? 0 : rb_enc_get_index(s);
  return rb_memhash(RSTRING_PTR(s), RSTRING_LEN(s)) ^ (st_index_t)e;
}
VALUE rb_str_export(VALUE s) { return rb_str_conv_enc(s, rb_enc_get(s), rb_default_external_encoding()); }
VALUE rb_str_export_locale(VALUE s) { return rb_str_conv_enc(s, rb_enc_get(s), rb_locale_encoding()); }
struct conversion { VALUE text, options; rb_encoding *to; int flags; };
static VALUE convert(VALUE p)
{
  struct conversion *c = (struct conversion *)p;
  return rb_str_encode(c->text, rb_enc_from_encoding(c->to), c->flags, c->options);
}
static VALUE give_original(VALUE p, VALUE error) { return Qnil; }
VALUE rb_str_conv_enc_opts(VALUE s, rb_encoding *from, rb_encoding *to, int flags, VALUE options)
{
  if (!to || (!flags && NIL_P(options))) return rb_str_conv_enc(s, from, to);
  if (!from) from = rb_enc_get(s);
  if (from == to) return s;
  if (rb_enc_to_index(to) == rb_ascii8bit_encindex() || (rb_enc_asciicompat(to) && rb_enc_asciicompat(from) && rb_enc_str_coderange(s) == ENC_CODERANGE_7BIT))
    return rb_str_conv_enc(s, from, to);
  struct conversion c = {rb_enc_associate(rb_str_dup(s), from), options, to, flags};
  VALUE made = rb_rescue2(convert, (VALUE)&c, give_original, 0, rb_eEncodingError, (VALUE)0);
  return NIL_P(made) ? s : made;
}
int rb_uv_to_utf8(char to[6], unsigned long c)
{
  static const unsigned long limits[] = {0x7f, 0x7ff, 0xffff, 0x1fffff, 0x3ffffff, 0x7fffffff};
  int n = 0;
  while (n < 6 && c > limits[n]) n++;
  if (n == 6) rb_raise(rb_eRangeError, "pack(U): value out of range");
  if (!n) return to[0] = (char)c, 1;
  for (int i = n; i > 0; i--, c >>= 6) to[i] = (char)(0x80 | (c & 0x3f));
  to[0] = (char)((0xff00 >> (n + 1)) | c);
  return n + 1;
}
int rb_enc_ascget(const char *p, const char *end, int *n, rb_encoding *e)
{
  if (p >= end) return -1;
  int wide = 1;
  unsigned int c = (unsigned char)*p;
  if (!rb_enc_asciicompat(e)) {
    int found = rb_enc_precise_mbclen(p, end, e);
    if (!MBCLEN_CHARFOUND_P(found)) return -1;
    c = rb_enc_mbc_to_codepoint(p, end, e);
    wide = MBCLEN_CHARFOUND_LEN(found);
  }
  if (c > 127) return -1;
  if (n) *n = wide;
  return c;
}
int rb_enc_fast_mbclen(const char *p, const char *end, rb_encoding *e) { return rb_enc_mbclen(p, end, e); }
int rb_enc_toupper(int c, rb_encoding *e) { return c >= 'a' && c <= 'z' ? c - 32 : c; }
int rb_enc_tolower(int c, rb_encoding *e) { return c >= 'A' && c <= 'Z' ? c + 32 : c; }
int rb_enc_unicode_p(rb_encoding *e) { return ONIGENC_IS_UNICODE(e); }
void rb_enc_set_default_external(VALUE e) { CALL(rb_cEncoding, "default_external=", 1, e); }
void rb_enc_set_default_internal(VALUE e) { CALL(rb_cEncoding, "default_internal=", 1, e); }
/* Whether a symbol with this name needs no quotes */
int rb_enc_symname2_p(const char *p, long n, rb_encoding *e)
{
  VALUE s = rb_enc_str_new(p, n, e);
  return RTEST(CALL(s, "valid_encoding?", 0)) && RSTRING_PTR(rb_inspect(rb_str_intern(s)))[1] != '"';
}
#undef rb_enc_symname_p
int rb_enc_symname_p(const char *p, rb_encoding *e) { return rb_enc_symname2_p(p, strlen(p), e); }
int rb_symname_p(const char *p) { return rb_enc_symname_p(p, rb_ascii8bit_encoding()); }
int rb_memcicmp(const void *a, const void *b, long n)
{
  const unsigned char *p = a, *q = b;
  for (; n-- > 0; p++, q++) {
    int more = rb_enc_tolower(*p, 0) - rb_enc_tolower(*q, 0);
    if (more) return more;
  }
  return 0;
}

/* ---- Regexp and MatchData */

VALUE rb_reg_regcomp(VALUE source) { return rb_reg_new_str(source, 0); }
int rb_reg_options(VALUE r) { return NUM2INT(CALL(r, "options", 0)); }
VALUE rb_reg_quote(VALUE s) { return CALL(rb_cRegexp, "escape", 1, s); }
VALUE rb_reg_alloc(void) { return rb_obj_alloc(rb_cRegexp); }
VALUE rb_reg_init_str(VALUE r, VALUE source, int options) { CALL(r, "initialize", 2, source, INT2FIX(options)); return r; }
VALUE boule_search(VALUE r, VALUE s, long from, int reverse);
/* The place in bytes, or -1 */
long rb_reg_search(VALUE r, VALUE s, long from, int reverse)
{
  long n = RSTRING_LEN(s);
  if (from < 0 || from > n) return rb_backref_set(Qnil), -1;
  if (from && from < n) { /* it may be inside a character */
    const char *start = RSTRING_PTR(s), *at = start + from, *end = start + n;
    from = (reverse ? rb_enc_left_char_head(start, at, end, rb_enc_get(s)) : rb_enc_right_char_head(start, at, end, rb_enc_get(s))) - start;
  }
  VALUE at = boule_search(r, s, from, reverse);
  return NIL_P(at) ? -1 : NUM2LONG(at);
}
VALUE rb_reg_match(VALUE r, VALUE s)
{
  if (NIL_P(s)) return rb_backref_set(Qnil), Qnil;
  s = SYMBOL_P(s) ? rb_sym2str(s) : rb_str_to_str(s);
  long at = rb_reg_search(r, s, 0, 0);
  return at < 0 ? Qnil : LONG2FIX(rb_str_sublen(s, at));
}
VALUE rb_reg_match2(VALUE r)
{
  VALUE line = rb_lastline_get();
  return RB_TYPE_P(line, T_STRING) ? rb_reg_match(r, line) : (rb_backref_set(Qnil), Qnil);
}
VALUE rb_reg_last_match(VALUE m) { return rb_reg_nth_match(0, m); }
VALUE rb_reg_match_pre(VALUE m) { return NIL_P(m) ? Qnil : CALL(m, "pre_match", 0); }
VALUE rb_reg_match_post(VALUE m) { return NIL_P(m) ? Qnil : CALL(m, "post_match", 0); }
static int groups(VALUE m) { return NUM2INT(CALL(m, "size", 0)); }
VALUE rb_reg_match_last(VALUE m)
{
  VALUE v = Qnil;
  for (int i = NIL_P(m) ? 0 : groups(m) - 1; i > 0 && NIL_P(v); i--) v = rb_reg_nth_match(i, m);
  return v;
}
VALUE rb_reg_nth_defined(int n, VALUE m)
{
  if (NIL_P(m)) return Qnil;
  int all = groups(m);
  if (n < 0 && (n += all) <= 0) return Qnil;
  return n >= all ? Qnil : NIL_P(rb_reg_nth_match(n, m)) ? Qfalse : Qtrue;
}
int rb_reg_backref_number(VALUE m, VALUE group)
{
  if (!SYMBOL_P(group) && !RB_TYPE_P(group, T_STRING)) return NUM2INT(group);
  VALUE name = SYMBOL_P(group) ? rb_sym2str(group) : group, all = rb_hash_aref(CALL(CALL(m, "regexp", 0), "named_captures", 0), name);
  if (NIL_P(all)) rb_raise(rb_eIndexError, "undefined group name reference: %"PRIsVALUE, name);
  int last = 0; /* of several groups with the name, the last one that took part */
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    int n = NUM2INT(rb_ary_entry(all, i));
    if (!last || !NIL_P(rb_reg_nth_match(n, m))) last = n;
  }
  return last;
}

/* ---- classes and objects */

VALUE rb_class_get_superclass(VALUE c) { return !RB_TYPE_P(c, T_CLASS) || c == rb_cBasicObject ? Qfalse : CALL(c, "superclass", 0); }
VALUE rb_class_real(VALUE c)
{
  while (c && RB_TYPE_P(c, T_CLASS) && RTEST(CALL(c, "singleton_class?", 0))) c = rb_class_get_superclass(c);
  return c;
}

intptr_t boule_get_allocator(VALUE c);
VALUE boule_allocate(VALUE c);
rb_alloc_func_t rb_get_alloc_func(VALUE c)
{
  intptr_t f = boule_get_allocator(c);
  return f == 1 ? boule_allocate : (rb_alloc_func_t)f;
}
void rb_deprecate_constant(VALUE m, const char *name) { CALL(m, "deprecate_constant", 1, ID2SYM(rb_intern(name))); }
void rb_remove_method_id(VALUE c, ID name) { CALL(c, "remove_method", 1, ID2SYM(name)); }
void rb_remove_method(VALUE c, const char *name) { rb_remove_method_id(c, rb_intern(name)); }
int rb_mod_method_arity(VALUE c, ID name)
{
  if (!RTEST(CALL(c, "method_defined?", 1, ID2SYM(name))) && !RTEST(CALL(c, "private_method_defined?", 1, ID2SYM(name)))) return 0;
  return NUM2INT(CALL(CALL(c, "instance_method", 1, ID2SYM(name)), "arity", 0));
}
ID rb_frame_callee(void) { return rb_frame_this_func(); }
void rb_free_generic_ivar(VALUE v)
{
  VALUE names = rb_obj_instance_variables(v);
  for (long i = 0; i < RARRAY_LEN(names); i++) rb_obj_remove_instance_variable(v, rb_ary_entry(names, i));
}
VALUE rb_obj_reveal(VALUE v, VALUE c) { return v; }
VALUE rb_memory_id(VALUE v) { return rb_obj_id(v); }
void rb_check_copyable(VALUE v, VALUE from) { if (!RB_SPECIAL_CONST_P(v)) rb_check_frozen(v); }
void rb_check_inheritable(VALUE super)
{
  if (!RB_TYPE_P(super, T_CLASS)) rb_raise(rb_eTypeError, "superclass must be an instance of Class (given an instance of %"PRIsVALUE")", rb_obj_class(super));
  if (RTEST(CALL(super, "singleton_class?", 0))) rb_raise(rb_eTypeError, "can't make subclass of singleton class");
  if (super == rb_cClass) rb_raise(rb_eTypeError, "can't make subclass of Class");
}

VALUE rb_data_define(VALUE super, ...)
{
  VALUE names = rb_ary_new();
  va_list l;
  va_start(l, super);
  for (const char *name; (name = va_arg(l, const char *));) rb_ary_push(names, ID2SYM(rb_intern(name)));
  va_end(l);
  if (super) Check_Type(super, T_CLASS);
  VALUE c = rb_apply(super ? super : rb_path2class("Data"), rb_intern("define"), names);
  rb_gc_register_mark_object(c);
  return c;
}
VALUE rb_struct_initialize(VALUE v, VALUE values)
{
  VALUE data = rb_path2class("Data");
  if (!RTEST(rb_obj_is_kind_of(v, data))) return rb_apply(CALL(CALL(rb_cStruct, "instance_method", 1, ID2SYM(rb_intern("initialize"))), "bind", 1, v), rb_intern("call"), values), Qnil;
  VALUE names = CALL(rb_obj_class(v), "members", 0), all = rb_hash_new();
  if (RARRAY_LEN(values) > RARRAY_LEN(names)) rb_raise(rb_eArgError, "struct size differs");
  for (long i = 0; i < RARRAY_LEN(names); i++) rb_hash_aset(all, rb_ary_entry(names, i), rb_ary_entry(values, i));
  boule_call(CALL(CALL(data, "instance_method", 1, ID2SYM(rb_intern("initialize"))), "bind", 1, v), rb_intern("call"), 1, &all, Qnil, RB_PASS_KEYWORDS, 0);
  return Qnil;
}

/* ---- Fibers and Threads */

static VALUE fiber_class(void) { return rb_path2class("Fiber"); }
VALUE rb_obj_is_fiber(VALUE v) { return yes_or_no(rb_obj_is_kind_of(v, fiber_class())); }
static VALUE fiber(VALUE v)
{
  static const rb_data_type_t type = {"fiber"};
  if (!RTEST(rb_obj_is_fiber(v))) rb_check_typeddata(v, &type);
  return v;
}
void boule_own_stack(VALUE fiber);
VALUE rb_fiber_new_storage(rb_block_call_func_t f, VALUE data, VALUE storage)
{
  VALUE options = rb_hash_new();
  rb_hash_aset(options, ID2SYM(rb_intern("storage")), storage);
  VALUE made = boule_call(fiber_class(), rb_intern("new"), 1, &options, rb_proc_new(f, data), RB_PASS_KEYWORDS, 0);
  boule_own_stack(made);
  return made;
}
VALUE rb_fiber_new(rb_block_call_func_t f, VALUE data) { return rb_fiber_new_storage(f, data, Qtrue); }
VALUE rb_fiber_alive_p(VALUE v) { return CALL(fiber(v), "alive?", 0); }
VALUE rb_fiber_resume_kw(VALUE v, int argc, const VALUE *argv, int keywords) { return boule_call(fiber(v), rb_intern("resume"), argc, argv, Qnil, keywords, 0); }
VALUE rb_fiber_transfer_kw(VALUE v, int argc, const VALUE *argv, int keywords) { return boule_call(fiber(v), rb_intern("transfer"), argc, argv, Qnil, keywords, 0); }
VALUE rb_fiber_yield_kw(int argc, const VALUE *argv, int keywords) { return boule_call(fiber_class(), rb_intern("yield"), argc, argv, Qnil, keywords, 0); }
VALUE rb_fiber_resume(VALUE v, int argc, const VALUE *argv) { return rb_fiber_resume_kw(v, argc, argv, RB_NO_KEYWORDS); }
VALUE rb_fiber_transfer(VALUE v, int argc, const VALUE *argv) { return rb_fiber_transfer_kw(v, argc, argv, RB_NO_KEYWORDS); }
VALUE rb_fiber_yield(int argc, const VALUE *argv) { return rb_fiber_yield_kw(argc, argv, RB_NO_KEYWORDS); }
VALUE rb_fiber_raise(VALUE v, int argc, VALUE *argv) { return rb_funcallv(fiber(v), rb_intern("raise"), argc, argv); }

VALUE rb_thread_wakeup_alive(VALUE t) { return RTEST(CALL(t, "alive?", 0)) ? CALL(t, "wakeup", 0) : Qnil; }
int rb_thread_interrupted(VALUE t) { return RTEST(CALL(t, "pending_interrupt?", 0)); }
void rb_thread_atfork(void) {}
VALUE rb_mutex_sleep(VALUE m, VALUE time) { return CALL(mutex(m), "sleep", 1, time); }

/* ---- errors and warnings */

VALUE rb_make_exception(int argc, const VALUE *argv)
{
  rb_check_arity(argc, 0, 3);
  if (!argc) return Qnil;
  if (argc == 1) {
    VALUE text = rb_check_string_type(argv[0]);
    if (!NIL_P(text)) return rb_exc_new_str(rb_eRuntimeError, text);
  }
  VALUE e = rb_check_funcall(argv[0], rb_intern("exception"), argc != 1, argv + 1);
  if (e == Qundef) rb_raise(rb_eTypeError, "exception class/object expected");
  if (!RTEST(rb_obj_is_kind_of(e, rb_eException))) rb_raise(rb_eTypeError, "exception object expected");
  if (argc == 3) CALL(e, "set_backtrace", 1, argv[2]);
  return e;
}
void rb_frozen_error_raise(VALUE v, const char *format, ...)
{
  MESSAGE(s, format)
  VALUE a[] = {s, rb_hash_new()};
  rb_hash_aset(a[1], ID2SYM(rb_intern("receiver")), v);
  rb_exc_raise(rb_funcallv_kw(rb_eFrozenError, rb_intern("new"), 2, a, RB_PASS_KEYWORDS));
}
void rb_error_frozen(const char *what) { rb_raise(rb_eFrozenError, "can't modify frozen %s", what); }
void rb_name_error_str(VALUE name, const char *format, ...) { MESSAGE(s, format) rb_exc_raise(CALL(rb_eNameError, "new", 2, s, name)); }
void rb_loaderror(const char *format, ...) { MESSAGE(s, format) rb_exc_raise(rb_exc_new_str(rb_eLoadError, s)); }
void rb_loaderror_with_path(VALUE path, const char *format, ...)
{
  MESSAGE(s, format)
  VALUE e = rb_exc_new_str(rb_eLoadError, s);
  rb_ivar_set(e, rb_intern("@path"), path);
  rb_exc_raise(e);
}
void rb_mod_syserr_fail_str(VALUE module, int error, VALUE text)
{
  VALUE e = rb_syserr_new_str(error, text);
  rb_extend_object(e, module);
  rb_exc_raise(e);
}
static VALUE text_or_nil(const char *p) { return p ? rb_str_new_cstr(p) : Qnil; }
void rb_mod_syserr_fail(VALUE module, int error, const char *text) { rb_mod_syserr_fail_str(module, error, text_or_nil(text)); }
void rb_mod_sys_fail_str(VALUE module, VALUE text) { rb_mod_syserr_fail_str(module, last_error("rb_mod_sys_fail"), text); }
void rb_mod_sys_fail(VALUE module, const char *text) { rb_mod_sys_fail_str(module, text_or_nil(text)); }
void rb_readwrite_syserr_fail(enum rb_io_wait_readwrite how, int error, const char *text)
{
  const char *what = how == RB_IO_WAIT_READABLE ? "Readable" : "Writable", *name = error == EAGAIN ? "EAGAIN" : error == EINPROGRESS ? "EINPROGRESS" : NULL;
  if (!name) rb_mod_syserr_fail(how == RB_IO_WAIT_READABLE ? rb_mWaitReadable : rb_mWaitWritable, error, text);
  rb_exc_raise(CALL(rb_path2class(RSTRING_PTR(rb_sprintf("IO::%sWait%s", name, what))), "new", 1, text_or_nil(text)));
}
void rb_readwrite_sys_fail(enum rb_io_wait_readwrite how, const char *text) { rb_readwrite_syserr_fail(how, last_error("rb_readwrite_sys_fail"), text); }
void rb_invalid_str(const char *text, const char *type) { rb_raise(rb_eArgError, "invalid value for %s: %+"PRIsVALUE, type, rb_str_new_cstr(text)); }
void rb_sys_warning(const char *format, ...)
{
  int error = rb_errno();
  if (!RTEST(rb_gv_get("$VERBOSE"))) return;
  MESSAGE(s, format)
  rb_warn("%"PRIsVALUE": %s", s, strerror(error));
  rb_errno_set(error);
}
static void warn_at(const char *file, int line, VALUE text) { CALL(rb_path2class("Warning"), "warn", 1, rb_sprintf("%s%s%d: warning: %"PRIsVALUE"\n", file ? file : "", file ? ":" : "", line, text)); }
void rb_compile_warn(const char *file, int line, const char *format, ...)
{
  if (NIL_P(rb_gv_get("$VERBOSE"))) return;
  MESSAGE(s, format)
  warn_at(file, line, s);
}
void rb_compile_warning(const char *file, int line, const char *format, ...)
{
  if (!RTEST(rb_gv_get("$VERBOSE"))) return;
  MESSAGE(s, format)
  warn_at(file, line, s);
}
void rb_write_error2(const char *p, long n) { CALL(rb_gv_get("$stderr"), "write", 1, rb_str_new(p, n)); }
void rb_backtrace(void)
{
  VALUE all = rb_make_backtrace();
  ID function = rb_frame_this_func();
  for (long i = RARRAY_LEN(all) - 1; i >= 0; i--) { /* the last call comes last, and without classes: in 'x' for 'A#x' */
    VALUE line = RARRAY_CONST_PTR(all)[i];
    const char *text = StringValueCStr(line), *label = strstr(text, ":in '"), *name = label ? label + 5 : text;
    if (!label) label = text + strlen(text);
    for (const char *p = name; label < name && *p && p[1] != '\''; p++)
      if (*p == '#' || *p == '.') name = p + 1;
    fprintf(stderr, "\tfrom %.*s%s%s\n", (int)(label - text), text, *label ? ":in '" : "", *label ? name : "");
    if (i == 0 && function) fprintf(stderr, "\tfrom %.*s:in '%s'\n", (int)(label - text), text, rb_id2name(function));
  }
}
static VALUE place(void) { return rb_ary_entry(CALL(rb_mKernel, "caller_locations", 2, INT2FIX(0), INT2FIX(1)), 0); }
const char *rb_sourcefile(void)
{
  VALUE at = place();
  return NIL_P(at) ? NULL : rb_id2name(rb_intern_str(CALL(at, "path", 0))); /* that stays */
}
int rb_sourceline(void)
{
  VALUE at = place();
  return NIL_P(at) ? 0 : NUM2INT(CALL(at, "lineno", 0));
}

/* ---- files, programs and the time */

VALUE rb_file_open_str(VALUE path, const char *mode) { return CALL(rb_cFile, "open", 2, rb_get_path(path), rb_str_new_cstr(mode)); }
VALUE rb_file_open(const char *path, const char *mode) { return rb_file_open_str(rb_str_new_cstr(path), mode); }
VALUE rb_file_expand_path(VALUE path, VALUE from) { return CALL(rb_cFile, "expand_path", 2, path, from); }
VALUE rb_file_absolute_path(VALUE path, VALUE from) { return CALL(rb_cFile, "absolute_path", 2, path, from); }
VALUE rb_file_dirname(VALUE path) { return CALL(rb_cFile, "dirname", 1, path); }
VALUE rb_file_directory_p(VALUE none, VALUE path) { return CALL(rb_cFile, "directory?", 1, path); }
rb_off_t rb_file_size(VALUE file) { return NUM2OFFT(RB_TYPE_P(file, T_FILE) ? CALL(file, "size", 0) : CALL(rb_cFile, "size", 1, file)); }
VALUE rb_find_file(VALUE path)
{
  const char *p = StringValueCStr(path);
  VALUE all = rb_gv_get("$LOAD_PATH");
  if (*p == '~' || *p == '/' || !strncmp(p, "./", 2) || !strncmp(p, "../", 3)) all = rb_ary_new_from_args(1, Qnil);
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE found = CALL(rb_cFile, "expand_path", 2, path, rb_ary_entry(all, i));
    if (RTEST(CALL(rb_cFile, "file?", 1, found)) && RTEST(CALL(rb_cFile, "readable?", 1, found))) return found;
  }
  return 0;
}
VALUE rb_io_open_descriptor(VALUE c, int file, int mode, VALUE path, VALUE timeout, struct rb_io_encoding *encodings)
{
  VALUE a[] = {INT2NUM(file), rb_str_new_cstr((mode & FMODE_READWRITE) == FMODE_READWRITE ? "r+" : mode & FMODE_WRITABLE ? "w" : "r"), rb_hash_new()};
  if (!NIL_P(path)) rb_hash_aset(a[2], ID2SYM(rb_intern("path")), path);
  if (mode & FMODE_EXTERNAL) rb_hash_aset(a[2], ID2SYM(rb_intern("autoclose")), Qfalse);
  VALUE io = rb_funcallv_kw(c, rb_intern("for_fd"), 3, a, RB_PASS_KEYWORDS);
  if (mode & FMODE_BINMODE) rb_io_binmode(io);
  if (mode & FMODE_SYNC) CALL(io, "sync=", 1, Qtrue);
  if (!NIL_P(timeout)) CALL(io, "timeout=", 1, timeout);
  return io;
}

VALUE rb_require_string(VALUE file) { return CALL(rb_mKernel, "require", 1, file); }
void rb_load(VALUE path, int wrap) { CALL(rb_mKernel, "load", 2, path, wrap ? Qtrue : Qfalse); }
struct file_to_load { VALUE path; int wrap; };
static VALUE load_file(VALUE p) { rb_load(((struct file_to_load *)p)->path, ((struct file_to_load *)p)->wrap); return Qnil; }
void rb_load_protect(VALUE path, int wrap, int *state)
{
  struct file_to_load f = {path, wrap};
  rb_protect(load_file, (VALUE)&f, state);
}
/* Like CRuby, knows a file by its whole name, or by what require takes: without the directory in $LOAD_PATH and the end */
int rb_provided(const char *feature)
{
  VALUE all = rb_gv_get("$LOADED_FEATURES"), path = rb_gv_get("$LOAD_PATH");
  long n = strlen(feature);
  int ends = strrchr(feature, '.') != NULL;
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE v = rb_ary_entry(all, i);
    const char *known = StringValueCStr(v), *at = strstr(known, feature);
    while (at && strstr(at + 1, feature)) at = strstr(at + 1, feature);
    if (at && (!at[n] || (!ends && at[n] == '.' && !strchr(at + n, '/')))
      && (at == known || (at[-1] == '/' && RTEST(rb_ary_includes(path, rb_str_new(known, at - 1 - known)))))) return 1;
  }
  return 0;
}
int rb_feature_provided(const char *feature, const char **loading) { return rb_provided(feature); }
void rb_provide(const char *feature) { rb_ary_push(rb_gv_get("$LOADED_FEATURES"), rb_obj_freeze(rb_str_new_cstr(feature))); }
void ruby_set_script_name(VALUE name) { rb_gv_set("$0", name); }
void ruby_script(const char *name) { if (name) ruby_set_script_name(rb_str_new_cstr(name)); }

/* -1 and errno instead of an error of the system */
static VALUE keep_errno(VALUE p, VALUE error)
{
  int number = NUM2INT(CALL(error, "errno", 0));
  /* C in IL has the numbers of Linux, and Ruby those of the system: the number that makes the same error */
  if (rb_obj_class(rb_syserr_new(number, NULL)) != rb_obj_class(error))
    for (int i = 1; i < 134; i++)
      if (rb_obj_class(rb_syserr_new(i, NULL)) == rb_obj_class(error)) {
        number = i;
        break;
      }
  *(int *)p = number;
  return Qnil;
}
static VALUE without_raise(VALUE (*f)(VALUE), VALUE data)
{
  int error = 0;
  VALUE v = rb_rescue2(f, data, keep_errno, (VALUE)&error, rb_eSystemCallError, (VALUE)0);
  if (!error) return v;
  rb_errno_set(error);
  return Qundef;
}
struct arguments { int argc; const VALUE *argv; };
static VALUE start(VALUE p) { return rb_funcallv(rb_mProcess, rb_intern("spawn"), ((struct arguments *)p)->argc, ((struct arguments *)p)->argv); }
rb_pid_t rb_spawn(int argc, const VALUE *argv)
{
  struct arguments a = {argc, argv};
  VALUE pid = without_raise(start, (VALUE)&a);
  return pid == Qundef ? -1 : NUM2PIDT(pid);
}
rb_pid_t rb_spawn_err(int argc, const VALUE *argv, char *text, size_t n)
{
  if (n) *text = 0;
  return rb_spawn(argc, argv);
}
static VALUE wait_for(VALUE p) { return rb_funcallv(rb_mProcess, rb_intern("wait2"), 2, (const VALUE *)p); }
rb_pid_t rb_waitpid(rb_pid_t pid, int *status, int flags)
{
  VALUE a[] = {PIDT2NUM(pid), INT2FIX(flags)}, both = without_raise(wait_for, (VALUE)a);
  if (both == Qundef) return -1;
  if (NIL_P(both)) return 0;
  if (status) *status = NUM2INT(CALL(rb_ary_entry(both, 1), "to_i", 0));
  return NUM2PIDT(rb_ary_entry(both, 0));
}
void rb_syswait(rb_pid_t pid) { rb_waitpid(pid, NULL, 0); }
VALUE rb_last_status_get(void) { return rb_gv_get("$?"); }
VALUE rb_detach_process(rb_pid_t pid) { return CALL(rb_mProcess, "detach", 1, PIDT2NUM(pid)); }
void rb_timespec_now(struct timespec *t) { clock_gettime(CLOCK_REALTIME, t); }

/* ---- memory */

size_t rb_gc_count(void) { return NUM2SIZET(CALL(rb_mGC, "count", 0)); }
size_t rb_gc_stat(VALUE key)
{
  if (!SYMBOL_P(key) && !RB_TYPE_P(key, T_HASH)) rb_raise(rb_eTypeError, "non-hash or symbol given");
  VALUE v = CALL(rb_mGC, "stat", 1, key);
  return SYMBOL_P(key) ? NUM2SIZET(v) : 0;
}
VALUE rb_gc_latest_gc_info(VALUE key)
{
  if (!SYMBOL_P(key) && !RB_TYPE_P(key, T_HASH)) rb_raise(rb_eTypeError, "non-hash or symbol given");
  /* .NET says nothing of these */
  static const char *const names[] = {"major_by", "need_major_by", "gc_by", "have_finalizer", "immediate_sweep", "state", "weak_references_count", "retained_weak_references_count"};
  for (int i = 0; i < (int)(sizeof names / sizeof *names); i++) {
    VALUE name = ID2SYM(rb_intern(names[i]));
    VALUE v = i == 5 ? ID2SYM(rb_intern("none")) : Qnil;
    if (key == name) return v;
    if (!SYMBOL_P(key)) rb_hash_aset(key, name, v);
  }
  if (SYMBOL_P(key)) rb_raise(rb_eArgError, "unknown key: %"PRIsVALUE, rb_sym2str(key));
  return key;
}
void rb_gc_mark_locations(const VALUE *p, const VALUE *end) { while (p < end) rb_gc_mark_maybe(*p++); }
static int mark_value(st_data_t k, st_data_t v, st_data_t both)
{
  if (both) rb_gc_mark((VALUE)k);
  rb_gc_mark((VALUE)v);
  return ST_CONTINUE;
}
static int mark_key(st_data_t k, st_data_t v, st_data_t none) { rb_gc_mark((VALUE)k); return ST_CONTINUE; }
void rb_mark_hash(st_table *t) { if (t) st_foreach(t, mark_value, 1); }
void rb_mark_tbl(st_table *t) { if (t) st_foreach(t, mark_value, 0); }
void rb_mark_tbl_no_pin(st_table *t) { rb_mark_tbl(t); }
void rb_mark_set(st_table *t) { if (t) st_foreach(t, mark_key, 0); }

/* ---- global variables that are variables of C, or functions */

struct variable { ID name; VALUE *at; rb_gvar_getter_t *get; rb_gvar_setter_t *set; };
static const rb_data_type_t variable_type = {"global variable", {0, RUBY_DEFAULT_FREE}};
void boule_define_variable(const char *name, VALUE get, VALUE set);
void boule_alias_variable(const char *name, const char *old);

VALUE rb_gvar_var_getter(ID name, VALUE *at) { return at ? *at : Qnil; }
void rb_gvar_var_setter(VALUE v, ID name, VALUE *at) { *at = v; }
VALUE rb_gvar_val_getter(ID name, VALUE *at) { return (VALUE)at; }
VALUE rb_gvar_undef_getter(ID name, VALUE *at) { return Qnil; }
void rb_gvar_readonly_setter(VALUE v, ID name, VALUE *at) { rb_name_error(name, "%"PRIsVALUE" is a read-only variable", rb_id2str(name)); }

static VALUE get_variable(RB_BLOCK_CALL_FUNC_ARGLIST(none, data))
{
  struct variable *x = RTYPEDDATA_GET_DATA(data);
  if (boule_same_type(x->get, rb_gvar_var_getter)) return x->get(x->name, x->at);
  VALUE a[] = {x->name, (VALUE)x->at};
  return boule_call_any(x->get, 2, a);
}
static VALUE set_variable(RB_BLOCK_CALL_FUNC_ARGLIST(v, data))
{
  struct variable *x = RTYPEDDATA_GET_DATA(data);
  VALUE a[] = {v, x->name, (VALUE)x->at};
  if (boule_same_type(x->set, rb_gvar_var_setter)) x->set(v, x->name, x->at);
  else boule_call_any(x->set, 3, a);
  return Qnil;
}
void rb_define_hooked_variable(const char *name, VALUE *at, rb_gvar_getter_t *get, rb_gvar_setter_t *set)
{
  struct variable *x;
  VALUE data = TypedData_Make_Struct(0, struct variable, &variable_type, x);
  if (at) rb_gc_register_address(at);
  x->name = rb_intern_str(rb_sprintf("%s%s", *name == '$' ? "" : "$", name));
  x->at = at;
  x->get = get ? get : rb_gvar_var_getter;
  x->set = set ? set : rb_gvar_var_setter;
  boule_define_variable(name, rb_proc_new(get_variable, data), rb_proc_new(set_variable, data));
}
void rb_define_variable(const char *name, VALUE *at) { rb_define_hooked_variable(name, at, 0, 0); }
void rb_define_readonly_variable(const char *name, const VALUE *at) { rb_define_hooked_variable(name, (VALUE *)at, 0, rb_gvar_readonly_setter); }
void rb_define_virtual_variable(const char *name, rb_gvar_getter_t *get, rb_gvar_setter_t *set)
{
  rb_define_hooked_variable(name, 0, get ? get : rb_gvar_val_getter, set ? set : rb_gvar_readonly_setter);
}
void rb_alias_variable(ID name, ID old) { boule_alias_variable(rb_id2name(name), rb_id2name(old)); }
