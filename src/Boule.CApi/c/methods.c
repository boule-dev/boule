#include <signal.h>
#ifdef _WIN32
#include <windows.h>
#else
#include <pthread.h>
#endif
#include <ruby/random.h>
#include <ruby/thread_native.h>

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
#define NEVER_RETURNS(function, name) VALUE function(int argc, const VALUE *argv) { rb_funcallv(rb_mKernel, rb_intern(name), argc, argv); UNREACHABLE_RETURN(Qnil); }
NEVER_RETURNS(rb_f_abort, "abort")
NEVER_RETURNS(rb_f_exit, "exit")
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
static VALUE boule_sym_state, boule_sym_none, boule_sym_sweeping; /* find_shared sets them */
VALUE rb_gc_latest_gc_info(VALUE key)
{
  /* stackprof asks this in the handler of a signal, during a dfree, where nothing of .NET can be called */
  if (key == boule_sym_state && key) return rb_during_gc() ? boule_sym_sweeping : boule_sym_none;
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

/* ---- file names. Windows has two separators, drives and names such as //host/share */

#ifdef _WIN32
#define SEPARATOR(c) ((c) == '/' || (c) == '\\')
static int has_drive(const char *p) { return ((p[0] | 32) >= 'a' && (p[0] | 32) <= 'z') && p[1] == ':'; }
/* the end of a name that the system leaves away: dots and spaces, or a stream after a colon */
#define TRAILING(c) ((c) == '.' || (c) == ' ')
#else
#define SEPARATOR(c) ((c) == '/')
#endif
static const char *next_character(const char *p, const char *end, rb_encoding *e) { return p + rb_enc_mbclen(p, end, e); }

int rb_is_absolute_path(const char *p)
{
#ifdef _WIN32
  return (has_drive(p) && SEPARATOR(p[2])) || (SEPARATOR(p[0]) && SEPARATOR(p[1]));
#else
  return *p == '/';
#endif
}
char *rb_enc_path_next(const char *p, const char *end, rb_encoding *e)
{
  while (p < end && !SEPARATOR(*p)) p = next_character(p, end, e);
  return (char *)p;
}
char *rb_enc_path_skip_prefix(const char *p, const char *end, rb_encoding *e)
{
#ifdef _WIN32
  if (p + 2 <= end && SEPARATOR(p[0]) && SEPARATOR(p[1])) {
    for (p += 2; p < end && SEPARATOR(*p);) p++;
    if ((p = rb_enc_path_next(p, end, e)) < end && p[0] && p[1] && !SEPARATOR(p[1])) p = rb_enc_path_next(p + 1, end, e);
  }
  else if (has_drive(p)) p += 2;
#endif
  return (char *)p;
}
/* The last separator that something follows, or NULL */
char *rb_enc_path_last_separator(const char *p, const char *end, rb_encoding *e)
{
  const char *last = NULL;
  while (p < end)
    if (SEPARATOR(*p)) {
      const char *from = p;
      while (p < end && SEPARATOR(*p)) p++;
      if (p < end) last = from;
    }
    else p = next_character(p, end, e);
  return (char *)last;
}
/* Where the separators at the end start */
static const char *without_separators(const char *p, const char *end, rb_encoding *e)
{
  while (p < end)
    if (SEPARATOR(*p)) {
      const char *from = p;
      while (p < end && SEPARATOR(*p)) p++;
      if (p >= end) return from;
    }
    else p = next_character(p, end, e);
  return p;
}
char *rb_enc_path_end(const char *p, const char *end, rb_encoding *e)
{
  if (p < end && SEPARATOR(*p)) p++;
  return (char *)without_separators(p, end, e);
}
const char *ruby_enc_find_basename(const char *name, long *base, long *all, rb_encoding *e)
{
  const char *end = name + (all ? *all : (long)strlen(name)), *p;
  name = rb_enc_path_skip_prefix(name, end, e);
#ifdef _WIN32
  const char *root = name;
#endif
  long n = -1, without = 1;
  while (name < end && SEPARATOR(*name)) name++;
  if (name >= end || !*name) { /* only a separator, or a drive */
    p = name - 1;
#ifdef _WIN32
    if (name == root) {
      if (*p == ':') p++, without = 0;
      else p = "/";
    }
#endif
  }
  else {
    p = rb_enc_path_last_separator(name, end, e);
    if (!p) p = name;
    else while (SEPARATOR(*p)) p++;
    const char *stop = without_separators(p, end, e), *dot = NULL, *q = p;
#ifdef _WIN32
    const char *first = p; /* the dots that a name starts with do not count as an ending of it */
    while (first < stop && *first == '.') first++;
    for (const char *s = first; s < stop; s = next_character(s, stop, e))
      if (*s == ':') stop = s;
    while (stop > first && TRAILING(stop[-1])) stop--;
#endif
    n = stop - p;
    while (q < stop && *q == '.') q++;
    for (; q < stop; q = next_character(q, stop, e))
      if (*q == '.') dot = q;
    without = dot ? dot - p : n;
  }
  if (base) *base = without;
  if (all) *all = n;
  return p;
}
const char *ruby_enc_find_extname(const char *name, long *n, rb_encoding *e)
{
  const char *end = name + (n ? *n : (long)strlen(name)), *p = rb_enc_path_last_separator(name, end, e), *dot = NULL;
  if (p) {
    while (SEPARATOR(*p)) p++;
    name = p;
  }
  else p = name;
  while (p < end && *p == '.') p++;
  while (p < end && *p && !SEPARATOR(*p)) {
#ifdef _WIN32
    if (*p == ':') break;
    if (TRAILING(*p)) {
      const char *last = p++, *found = last;
      for (; p < end && TRAILING(*p); p++)
        if (*p == '.') found = p;
      if (p >= end || !*p || *p == ':') { p = last; break; }
      if (*last == '.' || found > last) dot = found;
      continue;
    }
#else
    if (*p == '.') dot = p;
#endif
    p = next_character(p, end, e);
  }
  if (n) *n = !dot || dot == name ? 0 : dot + 1 == p ? 1 : p - dot;
  return dot;
}
/* Which of the endings makes it a file that can be loaded, from 1 on. The path is that of the file then */
int rb_find_file_ext(VALUE *path, const char *const *endings)
{
  StringValueCStr(*path);
  for (int i = 0; endings[i]; i++) {
    VALUE found = rb_find_file(rb_str_cat_cstr(rb_str_dup(*path), endings[i]));
    if (!found) continue;
    *path = found;
    return i + 1;
  }
  return 0;
}

/* ---- modes of files, and more of IO */

enum rb_io_mode rb_io_modestr_fmode(const char *mode)
{
  int all = *mode == 'r' ? FMODE_READABLE : *mode == 'w' ? FMODE_WRITABLE | FMODE_TRUNC | FMODE_CREATE : *mode == 'a' ? FMODE_WRITABLE | FMODE_APPEND | FMODE_CREATE : 0;
  int fine = all != 0;
  for (const char *p = mode + 1; fine && *p; p++)
    if (*p == 'b') all |= FMODE_BINMODE;
    else if (*p == 't') all |= FMODE_TEXTMODE;
    else if (*p == '+') all |= FMODE_READWRITE;
    else if (*p == 'x' && *mode == 'w') all |= FMODE_EXCL;
    else if (*p == ':') {
      if (!st_locale_insensitive_strncasecmp(p + 1, "bom|utf-", 8)) all |= FMODE_SETENC_BY_BOM;
      break;
    }
    else fine = 0;
  if (!fine || ((all & FMODE_BINMODE) && (all & FMODE_TEXTMODE))) rb_raise(rb_eArgError, "invalid access mode %s", mode);
  return all;
}
static int open_flags(int mode)
{
  int flags = (mode & FMODE_READWRITE) == FMODE_READWRITE ? O_RDWR : mode & FMODE_WRITABLE ? O_WRONLY : O_RDONLY;
#ifdef O_BINARY
  if (mode & FMODE_BINMODE) flags |= O_BINARY;
#endif
  return flags | (mode & FMODE_APPEND ? O_APPEND : 0) | (mode & FMODE_TRUNC ? O_TRUNC : 0) | (mode & FMODE_CREATE ? O_CREAT : 0) | (mode & FMODE_EXCL ? O_EXCL : 0);
}
int rb_io_modestr_oflags(const char *mode) { return open_flags(rb_io_modestr_fmode(mode)); }
int rb_io_oflags_fmode(int flags)
{
  int how = flags & (O_RDONLY | O_WRONLY | O_RDWR), mode = how == O_RDWR ? FMODE_READWRITE : how == O_WRONLY ? FMODE_WRITABLE : FMODE_READABLE;
#ifdef O_BINARY
  if (flags & O_BINARY) mode |= FMODE_BINMODE;
#endif
  return mode | (flags & O_APPEND ? FMODE_APPEND : 0) | (flags & O_TRUNC ? FMODE_TRUNC : 0) | (flags & O_CREAT ? FMODE_CREATE : 0) | (flags & O_EXCL ? FMODE_EXCL : 0);
}
VALUE rb_io_fdopen(int file, int flags, const char *path)
{
  int named = path && strcmp(path, "-");
  return rb_io_open_descriptor(named ? rb_cFile : rb_cIO, file, rb_io_oflags_fmode(flags), path ? rb_str_new_cstr(path) : Qnil, Qnil, NULL);
}
FILE *rb_fdopen(int file, const char *mode)
{
  FILE *f = fdopen(file, mode);
  if (!f) rb_syserr_fail(rb_errno(), NULL);
  return f;
}
/* Whether it says which encodings there are: from the options encoding, external_encoding and internal_encoding */
int rb_io_extract_encoding_option(VALUE options, rb_encoding **external, rb_encoding **internal, enum rb_io_mode *mode)
{
  static const char *const names[] = {"encoding", "external_encoding", "internal_encoding"};
  VALUE given = rb_hash_new(), any = rb_str_new_cstr("w"); /* w: for reading, some encodings need binmode */
  int r[5];
  for (int i = 0; i < 3 && !NIL_P(options); i++) {
    VALUE name = ID2SYM(rb_intern(names[i])), v = rb_hash_lookup2(options, name, Qundef);
    if (v != Qundef && (i == 2 || !NIL_P(v))) rb_hash_aset(given, name, v);
  }
  if (!RHASH_SIZE(given)) return 0;
  boule_open_mode(&any, given, r);
  *external = encoding(r[1]);
  *internal = encoding(r[2]);
  if (mode) *mode |= r[0] & FMODE_SETENC_BY_BOM;
  return 1;
}
VALUE rb_io_set_timeout(VALUE io, VALUE timeout) { CALL(io, "timeout=", 1, timeout); return io; }
VALUE rb_io_ascii8bit_binmode(VALUE io) { return rb_io_binmode(io); }
void (rb_io_check_initialized)(struct rb_io *file) { if (!file) rb_raise(rb_eIOError, "uninitialized stream"); }
void (rb_io_synchronized)(struct rb_io *file)
{
  (rb_io_check_initialized)(file);
  CALL(OBJECT_OF(file), "sync=", 1, Qtrue);
#ifndef BOULE_IL
  file->mode |= FMODE_SYNC;
#endif
}
int boule_io_unread(VALUE io);
int (rb_io_read_pending)(struct rb_io *file) { return boule_io_unread(OBJECT_OF(file)); }
void (rb_io_read_check)(struct rb_io *file) { if (!(rb_io_read_pending)(file)) rb_io_wait(OBJECT_OF(file), INT2FIX(RUBY_IO_READABLE), RUBY_IO_TIMEOUT_DEFAULT); }
int (rb_io_fptr_finalize)(struct rb_io *file) { return file ? rb_io_close(OBJECT_OF(file)), 1 : 0; }

/* After a call that failed: waits if that can help, and says whether to try again */
static int wait_after(int file, int events)
{
  int error = rb_errno();
  if (file < 0) rb_raise(rb_eIOError, "closed stream");
  if (error == EINTR) rb_thread_check_ints();
  else if (error == EAGAIN || error == EWOULDBLOCK) rb_wait_for_single_fd(file, events, NULL);
  else return 0;
  return 1;
}
int rb_io_wait_readable(int file) { return wait_after(file, RUBY_IO_READABLE); }
int rb_io_wait_writable(int file) { return wait_after(file, RUBY_IO_WRITABLE); }
void rb_close_before_exec(int first, int last, VALUE except)
{
#ifdef F_SETFD
  for (int all = last, file = first; file <= all; file++) {
    if (!NIL_P(except) && RTEST(rb_hash_lookup(except, INT2FIX(file)))) continue;
    int flags = fcntl(file, F_GETFD);
    if (flags == -1) continue;
    if (!(flags & FD_CLOEXEC)) fcntl(file, F_SETFD, flags | FD_CLOEXEC);
    if (all < file + 20) all = file + 20; /* there can be more */
  }
#endif
}

VALUE boule_stat_new(const long long *fields);
VALUE rb_stat_new(const struct stat *s)
{
  if (!s) return boule_stat_new(NULL);
#if defined(__APPLE__)
#define NANOSECONDS(which) s->st_##which##timespec.tv_nsec
#elif defined(_WIN32)
#define NANOSECONDS(which) s->st_##which##timensec /* ruby/win32.h has a struct of its own */
#else
#define NANOSECONDS(which) s->st_##which##tim.tv_nsec
#endif
#ifdef _WIN32
#define BLOCKS 0
#else
#define BLOCKS s->st_blocks
#endif
  long long all[] = {s->st_mode, s->st_size, s->st_nlink, s->st_uid, s->st_gid, s->st_ino, BLOCKS, s->st_atime, NANOSECONDS(a), s->st_mtime, NANOSECONDS(m), s->st_ctime, NANOSECONDS(c)};
  return boule_stat_new(all);
}
#ifndef rb_statx_new
VALUE rb_statx_new(const rb_io_stat_data *s)
{
#ifdef STATX_BASIC_STATS
  if (!s) return boule_stat_new(NULL);
  long long all[] = {s->stx_mode, s->stx_size, s->stx_nlink, s->stx_uid, s->stx_gid, s->stx_ino, s->stx_blocks, s->stx_atime.tv_sec, s->stx_atime.tv_nsec,
                     s->stx_mtime.tv_sec, s->stx_mtime.tv_nsec, s->stx_ctime.tv_sec, s->stx_ctime.tv_nsec};
  return boule_stat_new(all);
#else
  return rb_stat_new(s);
#endif
}
#endif

struct matches { ruby_glob_func *f; VALUE arg; };
static int glob_all(VALUE pattern, int flags, ruby_glob_func *f, VALUE arg)
{
  rb_enc_associate(pattern, rb_ascii8bit_encoding());
  VALUE all = CALL(rb_cDir, "glob", 2, pattern, INT2NUM(flags));
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE path = rb_ary_entry(all, i);
    int result = f(StringValueCStr(path), arg, (void *)rb_enc_get(path));
    if (result) return result;
  }
  return 0;
}
int ruby_brace_glob(const char *pattern, int flags, ruby_glob_func *f, VALUE arg) { return glob_all(rb_str_new_cstr(pattern), flags, f, arg); }
int ruby_glob(const char *pattern, int flags, ruby_glob_func *f, VALUE arg) { return ruby_brace_glob(pattern, flags, f, arg); } /* takes braces, too */

/* ---- processes, signals and the environment */

VALUE rb_process_status_wait(rb_pid_t pid, int flags) { return CALL(rb_path2class("Process::Status"), "wait", 2, PIDT2NUM(pid), INT2NUM(flags)); }
NEVER_RETURNS(rb_f_exec, "exec")
#ifdef _WIN32
static VALUE exec_shell(VALUE command) { return CALL(rb_mKernel, "exec", 1, command); }
#else
static VALUE exec_shell(VALUE command) { return CALL(rb_mKernel, "exec", 3, rb_ary_new_from_args(2, rb_str_new_cstr("/bin/sh"), rb_str_new_cstr("sh")), rb_str_new_cstr("-c"), command); }
#endif
static VALUE number_of_error(VALUE none, VALUE error) { return CALL(error, "errno", 0); }
int rb_proc_exec(const char *command)
{
  int error = ENOENT;
  if (command[strspn(command, " \t\n")]) {
    error = NUM2INT(rb_rescue2(exec_shell, rb_str_new_cstr(command), number_of_error, 0, rb_eSystemCallError, (VALUE)0));
  }
  rb_errno_set(error);
  return -1;
}
void rb_exit(int status) { rb_exc_raise(CALL(rb_eSystemExit, "new", 2, INT2NUM(status), rb_str_new_cstr("exit"))); }
void rb_interrupt(void) { rb_exc_raise(rb_exc_new_cstr(rb_eInterrupt, "")); }
void rb_thread_atfork_before_exec(void) {}
const char *ruby_signal_name(int number)
{
  VALUE name = CALL(rb_path2class("Signal"), "signame", 1, INT2NUM(number));
  return NIL_P(name) ? NULL : rb_id2name(rb_intern_str(name));
}
void ruby_default_signal(int number)
{
  signal(number, SIG_DFL);
  raise(number);
}
void ruby_setenv(const char *name, const char *value)
{
  CALL(rb_const_get(rb_cObject, rb_intern("ENV")), "[]=", 2, rb_str_new_cstr(name), text_or_nil(value));
#ifdef BOULE_IL /* C has an environment of its own */
  if (value) setenv(name, value, 1);
  else unsetenv(name);
#endif
}
void ruby_unsetenv(const char *name) { ruby_setenv(name, NULL); }
char *ruby_getcwd(void) { return ruby_strdup(RSTRING_PTR(rb_dir_getwd())); }
void ruby_each_words(const char *s, void (*f)(const char *, int, void *), void *arg)
{
  if (!s) return;
  while (*s) {
    while (ISSPACE(*s) || *s == ',') s++;
    const char *end = s;
    while (*end && !ISSPACE(*end) && *end != ',') end++;
    if (end > s) f(s, (int)(end - s), arg);
    s = end;
  }
}

/* ---- locks and conditions of the system, which know nothing of Ruby */

static void works(const char *function, int error) { if (error) rb_bug_errno(function, error); }
#ifdef _WIN32
void rb_native_mutex_initialize(rb_nativethread_lock_t *m) { InitializeCriticalSection(&m->crit); }
void rb_native_mutex_destroy(rb_nativethread_lock_t *m) { DeleteCriticalSection(&m->crit); }
void rb_native_mutex_lock(rb_nativethread_lock_t *m) { EnterCriticalSection(&m->crit); }
int rb_native_mutex_trylock(rb_nativethread_lock_t *m) { return TryEnterCriticalSection(&m->crit) ? 0 : EBUSY; }
void rb_native_mutex_unlock(rb_nativethread_lock_t *m) { LeaveCriticalSection(&m->crit); }
_Static_assert(sizeof(CONDITION_VARIABLE) <= sizeof(rb_nativethread_cond_t), "room for a condition");
#define CONDITION(c) ((CONDITION_VARIABLE *)(c))
void rb_native_cond_initialize(rb_nativethread_cond_t *c) { InitializeConditionVariable(CONDITION(c)); }
void rb_native_cond_destroy(rb_nativethread_cond_t *c) {}
void rb_native_cond_signal(rb_nativethread_cond_t *c) { WakeConditionVariable(CONDITION(c)); }
void rb_native_cond_broadcast(rb_nativethread_cond_t *c) { WakeAllConditionVariable(CONDITION(c)); }
void rb_native_cond_wait(rb_nativethread_cond_t *c, rb_nativethread_lock_t *m) { SleepConditionVariableCS(CONDITION(c), &m->crit, INFINITE); }
void rb_native_cond_timedwait(rb_nativethread_cond_t *c, rb_nativethread_lock_t *m, unsigned long ms) { SleepConditionVariableCS(CONDITION(c), &m->crit, ms); }
rb_nativethread_id_t rb_nativethread_self(void) { return GetCurrentThread(); }
#else
void rb_native_mutex_initialize(rb_nativethread_lock_t *m) { works("pthread_mutex_init", pthread_mutex_init(m, NULL)); }
void rb_native_mutex_destroy(rb_nativethread_lock_t *m) { works("pthread_mutex_destroy", pthread_mutex_destroy(m)); }
void rb_native_mutex_lock(rb_nativethread_lock_t *m) { works("pthread_mutex_lock", pthread_mutex_lock(m)); }
int rb_native_mutex_trylock(rb_nativethread_lock_t *m)
{
  int error = pthread_mutex_trylock(m);
  works("pthread_mutex_trylock", error == EBUSY ? 0 : error);
  return error;
}
void rb_native_mutex_unlock(rb_nativethread_lock_t *m) { works("pthread_mutex_unlock", pthread_mutex_unlock(m)); }
#ifdef __APPLE__ /* conditions have no other clock there */
#define CLOCK_OF_CONDITIONS CLOCK_REALTIME
#else
#define CLOCK_OF_CONDITIONS CLOCK_MONOTONIC
#endif
void rb_native_cond_initialize(rb_nativethread_cond_t *c)
{
  pthread_condattr_t how;
  pthread_condattr_init(&how);
#ifndef __APPLE__
  pthread_condattr_setclock(&how, CLOCK_OF_CONDITIONS);
#endif
  works("pthread_cond_init", pthread_cond_init(c, &how));
  pthread_condattr_destroy(&how);
}
void rb_native_cond_destroy(rb_nativethread_cond_t *c) { works("pthread_cond_destroy", pthread_cond_destroy(c)); }
void rb_native_cond_signal(rb_nativethread_cond_t *c) { works("pthread_cond_signal", pthread_cond_signal(c)); }
void rb_native_cond_broadcast(rb_nativethread_cond_t *c) { works("pthread_cond_broadcast", pthread_cond_broadcast(c)); }
void rb_native_cond_wait(rb_nativethread_cond_t *c, rb_nativethread_lock_t *m) { works("pthread_cond_wait", pthread_cond_wait(c, m)); }
void rb_native_cond_timedwait(rb_nativethread_cond_t *c, rb_nativethread_lock_t *m, unsigned long ms)
{
  struct timespec t;
  clock_gettime(CLOCK_OF_CONDITIONS, &t);
  t.tv_sec += ms / 1000;
  t.tv_nsec += ms % 1000 * 1000000;
  if (t.tv_nsec >= 1000000000) t.tv_sec++, t.tv_nsec -= 1000000000;
  int error = pthread_cond_timedwait(c, m, &t);
  works("pthread_cond_timedwait", error == ETIMEDOUT ? 0 : error);
}
rb_nativethread_id_t rb_nativethread_self(void) { return pthread_self(); }
#endif
void rb_nativethread_lock_initialize(rb_nativethread_lock_t *m) { rb_native_mutex_initialize(m); }
void rb_nativethread_lock_destroy(rb_nativethread_lock_t *m) { rb_native_mutex_destroy(m); }
void rb_nativethread_lock_lock(rb_nativethread_lock_t *m) { rb_native_mutex_lock(m); }
void rb_nativethread_lock_unlock(rb_nativethread_lock_t *m) { rb_native_mutex_unlock(m); }

/* ---- classes, constants and variables */

VALUE boule_frame_class(void);
int rb_frame_method_id_and_class(ID *name, VALUE *class)
{
  VALUE owner = boule_frame_class();
  if (!owner) return 0;
  if (name) *name = rb_frame_this_func();
  if (class) *class = owner;
  return 1;
}
void rb_freeze_singleton_class(VALUE v)
{
  if (RB_SPECIAL_CONST_P(v) || (RB_TYPE_P(v, T_CLASS) && RTEST(CALL(v, "singleton_class?", 0)))) return;
  VALUE c = rb_class_of(v); /* the singleton class only if there is one */
  if (RTEST(CALL(c, "singleton_class?", 0))) rb_obj_freeze(c);
}
void boule_class_initialize_copy(VALUE to, VALUE from);
VALUE rb_mod_init_copy(VALUE to, VALUE from) { boule_class_initialize_copy(to, from); return to; }
void rb_set_class_path(VALUE c, VALUE under, const char *name) { rb_set_class_path_string(c, under, rb_str_new_cstr(name)); }
VALUE rb_class_path_cached(VALUE c) { return rb_mod_name(c); }
void rb_clear_constant_cache_for_id(ID name) {} /* Boule notices each change itself */
VALUE rb_autoload_p(VALUE module, ID name) { return CALL(module, "autoload?", 1, ID2SYM(name)); }
VALUE rb_autoload_load(VALUE module, ID name)
{
  if (NIL_P(rb_autoload_p(module, name))) return Qfalse;
  rb_const_get(module, name);
  return Qtrue;
}
VALUE rb_cvar_find(VALUE c, ID name, VALUE *front)
{
  VALUE v = rb_cvar_get(c, name), all = rb_mod_ancestors(c);
  *front = 0;
  if (RTEST(CALL(c, "singleton_class?", 0))) all = rb_ary_plus(all, rb_mod_ancestors(CALL(c, "attached_object", 0)));
  for (long i = 0; i < RARRAY_LEN(all) && !*front; i++)
    if (RTEST(rb_ary_includes(CALL(rb_ary_entry(all, i), "class_variables", 1, Qfalse), ID2SYM(name)))) *front = rb_ary_entry(all, i);
  return v;
}
/* Tables with the names of public constants */
void *rb_mod_const_at(VALUE module, void *table)
{
  st_table *t = table ? table : st_init_numtable();
  VALUE names = CALL(module, "constants", 1, Qfalse);
  for (long i = 0; i < RARRAY_LEN(names); i++) st_insert(t, SYM2ID(rb_ary_entry(names, i)), 1);
  return t;
}
void *rb_mod_const_of(VALUE module, void *table)
{
  VALUE all = rb_mod_ancestors(module);
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE m = rb_ary_entry(all, i);
    if (m == rb_cObject && module != rb_cObject) break;
    table = rb_mod_const_at(m, table);
  }
  return table;
}
static int add_name(st_data_t name, st_data_t one, st_data_t all) { rb_ary_push((VALUE)all, ID2SYM((ID)name)); return ST_CONTINUE; }
VALUE rb_const_list(void *table)
{
  VALUE all = rb_ary_new();
  if (!table) return all;
  st_foreach(table, add_name, all);
  st_free_table(table);
  return all;
}
VALUE rb_f_trace_var(int argc, const VALUE *argv) { return rb_funcall_passing_block(rb_mKernel, rb_intern("trace_var"), argc, argv); }
VALUE rb_f_untrace_var(int argc, const VALUE *argv) { return rb_funcallv(rb_mKernel, rb_intern("untrace_var"), argc, argv); }

VALUE boule_struct_define_bare(VALUE scope, const char *name, VALUE super, int n, const char **members);
static VALUE bare_struct(VALUE scope, const char *name, VALUE super, rb_alloc_func_t allocate, int n, const char **members)
{
  VALUE c = boule_struct_define_bare(scope, name, super, n, members);
  if (allocate) rb_define_alloc_func(c, allocate);
  return c;
}
VALUE rb_struct_define_without_accessor(const char *name, VALUE super, rb_alloc_func_t allocate, ...)
{
  UNTIL_ZERO(const char *, allocate, members, n)
  return bare_struct(0, name, super, allocate, n, members);
}
VALUE rb_struct_define_without_accessor_under(VALUE scope, const char *name, VALUE super, rb_alloc_func_t allocate, ...)
{
  UNTIL_ZERO(const char *, allocate, members, n)
  return bare_struct(scope, name, super, allocate, n, members);
}

/* ---- calls */

VALUE rb_funcall_passing_block_kw(VALUE receiver, ID method, int argc, const VALUE *argv, int keywords)
{
  return boule_call(receiver, method, argc, argv, rb_block_given_p() ? rb_block_proc() : Qnil, keywords, 1);
}
VALUE boule_enumerator(VALUE v, VALUE method, int argc, const VALUE *argv, rb_enumerator_size_func *size, int keywords);
#undef rb_enumeratorize_with_size_kw
VALUE rb_enumeratorize_with_size_kw(VALUE v, VALUE method, int argc, const VALUE *argv, rb_enumerator_size_func *size, int keywords)
{
  return boule_enumerator(v, method, argc, argv, size, keywords == RB_PASS_CALLED_KEYWORDS ? rb_keyword_given_p() : keywords);
}
static VALUE at_top(VALUE code) { return CALL(CALL(rb_const_get(rb_cObject, rb_intern("TOPLEVEL_BINDING")), "dup", 0), "eval", 1, code); }
VALUE rb_eval_cmd_kw(VALUE command, VALUE arguments, int keywords)
{
  Check_Type(arguments, T_ARRAY);
  if (RB_TYPE_P(command, T_STRING)) return at_top(command);
  return rb_funcallv_kw(command, rb_intern("call"), RARRAY_LENINT(arguments), RARRAY_CONST_PTR(arguments), keywords);
}
/* The code sees a copy of main, and its constants and methods go into a module of their own */
static VALUE eval_wrapped(VALUE code)
{
  VALUE module = rb_module_new(), self = rb_obj_clone(at_top(rb_str_new_cstr("self")));
  rb_extend_object(self, module);
  VALUE scope = CALL(CALL(module, "module_eval", 1, rb_str_new_cstr("->(top) { top.instance_eval { binding } }")), "call", 1, self);
  return CALL(scope, "eval", 2, rb_str_new_cstr((const char *)code), rb_str_new_cstr("eval"));
}
VALUE rb_eval_string_wrap(const char *code, int *state)
{
  int failed;
  VALUE v = rb_protect(eval_wrapped, (VALUE)code, &failed);
  if (state) *state = failed;
  else if (failed) rb_jump_tag(failed);
  return v;
}
VALUE rb_vrescue2(VALUE (*f)(VALUE), VALUE data, VALUE (*handler)(VALUE, VALUE), VALUE more, va_list given)
{
  VALUE classes[64];
  int n = 0;
  for (VALUE c; (c = va_arg(given, VALUE)) && n < 64;) classes[n++] = c;
  return boule_rescue(f, data, handler, more, n, classes);
}
VALUE rb_f_require(VALUE self, VALUE file) { return rb_require_string(file); }

/* ---- numbers, symbols and strings */

METHOD1(rb_big_rshift, ">>")
VALUE rb_complex_polar(VALUE abs, VALUE arg) { return rb_complex_new_polar(abs, arg); }
VALUE rb_check_to_float(VALUE v)
{
  if (RB_FLOAT_TYPE_P(v)) return v;
  return RTEST(rb_obj_is_kind_of(v, rb_cNumeric)) ? rb_check_convert_type(v, T_FLOAT, "Float", "to_f") : Qnil;
}
VALUE rb_check_to_int(VALUE v) { return rb_check_to_integer(v, "to_int"); }
VALUE rb_num2fix(VALUE v)
{
  if (FIXNUM_P(v)) return v;
  long n = rb_num2long(v);
  if (!FIXABLE(n)) rb_raise(rb_eRangeError, "integer %ld out of range of fixnum", n);
  return LONG2FIX(n);
}
VALUE rb_enum_values_pack(int argc, const VALUE *argv) { return argc == 0 ? Qnil : argc == 1 ? argv[0] : rb_ary_new_from_values(argc, argv); }

static int is_operator(ID name)
{
  static const char *const all[] = {"!", "!=", "!~", "%", "&", "*", "**", "+", "+@", "-", "-@", "/", "<", "<<", "<=", "<=>", "==", "===", "=~", ">", ">=", ">>", "[]", "[]=", "^", "`", "|", "~", "&&", "||", "..", "...", "::"};
  for (int i = 0; i < (int)(sizeof all / sizeof *all); i++)
    if (!strcmp(all[i], rb_id2name(name))) return 1;
  return 0;
}
int rb_is_junk_id(ID name) { return *rb_id2name(name) && !boule_id_kind(name) && !is_operator(name); }
ID rb_id_attrset(ID name)
{
  const char *p = rb_id2name(name);
  if (!strcmp(p, "[]") || !strcmp(p, "[]=")) return rb_intern("[]=");
  if (is_operator(name)) rb_name_error(name, "cannot make operator ID :%"PRIsVALUE" attrset", rb_id2str(name));
  return *p && p[strlen(p) - 1] == '=' ? name : rb_intern_str(rb_str_cat_cstr(rb_str_dup(rb_id2str(name)), "="));
}
VALUE rb_sym_all_symbols(void) { return CALL(rb_cSymbol, "all_symbols", 0); }

/* Where m bytes are in n others, or -1. In UTF-16 and UTF-32 only between characters */
long rb_memsearch(const void *what, long m, const void *in, long n, rb_encoding *e)
{
  const char *start = in, *p = in, *end = start + n - m;
  int step = rb_enc_mbminlen(e);
  if (m > n) return -1;
  if (m < 1) return 0;
  while (p <= end && (p = memchr(p, *(const char *)what, end - p + 1))) {
    if (!((p - start) % step) && !memcmp(p, what, m)) return p - start;
    p++;
  }
  return -1;
}
long rb_str_coderange_scan_restartable(const char *p, const char *end, rb_encoding *e, int *range)
{
  const char *start = p;
  int binary = rb_enc_to_index(e) == rb_ascii8bit_encindex(), ascii = rb_enc_asciicompat(e), other = 0;
  if (*range == ENC_CODERANGE_BROKEN || (binary && *range == ENC_CODERANGE_VALID)) return end - p;
  while (p < end) {
    if (ascii && !(*p & 0x80)) { p++; continue; }
    other = 1;
    if (binary) break;
    int n = rb_enc_precise_mbclen(p, end, e);
    if (!MBCLEN_CHARFOUND_P(n)) {
      *range = MBCLEN_INVALID_P(n) ? ENC_CODERANGE_BROKEN : ENC_CODERANGE_UNKNOWN;
      return p - start;
    }
    p += MBCLEN_CHARFOUND_LEN(n);
  }
  if (binary) *range = other ? ENC_CODERANGE_VALID : ENC_CODERANGE_7BIT;
  else if (other || !ascii) *range = ENC_CODERANGE_VALID;
  else if (*range != ENC_CODERANGE_VALID) *range = ENC_CODERANGE_7BIT;
  return end - start;
}
/* What the letters after a regular expression mean. n, e, s and u: an encoding */
int rb_char_to_option_kcode(int c, int *option, int *encoding)
{
  *encoding = c == 'n' ? rb_ascii8bit_encindex() : c == 'e' ? rb_enc_find_index("EUC-JP") : c == 's' ? rb_enc_find_index("Windows-31J") : c == 'u' ? rb_utf8_encindex() : -1;
  if (*encoding < 0) return *option = c == 'i' ? ONIG_OPTION_IGNORECASE : c == 'x' ? ONIG_OPTION_EXTEND : c == 'm' ? ONIG_OPTION_MULTILINE : 0;
  if (c == 'n') return *option = 32;
  *option = 16;
  return 1;
}
int rb_enc_capable(VALUE v)
{
  if (RB_SPECIAL_CONST_P(v)) return SYMBOL_P(v);
  int type = RB_BUILTIN_TYPE(v);
  return type == T_STRING || type == T_REGEXP || type == T_FILE || type == T_SYMBOL || RTEST(rb_obj_is_kind_of(v, rb_cEncoding));
}
int boule_enc_add(const char *name, const char *original);
int rb_define_dummy_encoding(const char *name) { return boule_enc_add(name, NULL); }
int rb_enc_alias(const char *name, const char *original) { return boule_enc_add(name, original); }

/* ---- macros that are functions, too, and small things */

#undef rb_check_frozen
void rb_check_frozen(VALUE v) { rb_check_frozen_inline(v); }
#undef rb_str_buf_cat2
VALUE rb_str_buf_cat2(VALUE s, const char *p) { return rb_str_cat_cstr(s, p); }
#undef rb_str_dup_frozen
VALUE rb_str_dup_frozen(VALUE s) { return rb_str_new_frozen(s); }
void rb_ary_modify(VALUE a) { rb_check_frozen(a); }
VALUE *rb_ary_ptr_use_start(VALUE a) { return (VALUE *)RARRAY_CONST_PTR(a); }
void rb_ary_ptr_use_end(VALUE a) {}
void rb_hash_bulk_insert_into_st_table(long n, const VALUE *pairs, VALUE hash) { rb_hash_bulk_insert(n, pairs, hash); }
void rb_gc_update_tbl_refs(st_table *t) {} /* no object that C has moves */
void rb_p(VALUE v) { CALL(rb_mKernel, "p", 1, v); }
bool ruby_free_at_exit_p(void) { return false; }
void ruby_malloc_add_size_overflow(size_t a, size_t b) { rb_raise(rb_eArgError, "malloc: possible integer overflow (%"PRIuSIZE"+%"PRIuSIZE")", a, b); }
void rb_write_error(const char *text) { rb_write_error2(text, strlen(text)); }
void rb_debug_rstring_null_ptr(const char *function)
{
  fprintf(stderr, "%s is returning NULL!! SIGSEGV is highly expected to follow immediately.\n"
                  "If you could reproduce, attach your debugger here, and look at the passed string.\n", function);
}
void rb_bug_errno(const char *text, int error)
{
  if (!error) rb_bug("%s: errno == 0 (NOERROR)", text);
  VALUE name = rb_obj_class(rb_syserr_new(error, NULL));
  rb_bug("%s: %s (%s)", text, strerror(error), strrchr(rb_class2name(name), ':') + 1);
}
void rb_assert_failure_detail(const char *file, int line, const char *name, const char *text, const char *format, ...)
{
  if (!format || !*format) rb_assert_failure(file, line, name, text);
  MESSAGE(s, format)
  rb_bug("Assertion Failed: %s:%d:%s%s%s: %"PRIsVALUE, file, line, name ? name : "", name ? ":" : "", text, s);
}
void rb_category_compile_warn(rb_warning_category_t category, const char *file, int line, const char *format, ...)
{
  static const char *const names[] = {NULL, "deprecated", "experimental", "performance", "strict_unused_block"};
  if (NIL_P(rb_gv_get("$VERBOSE"))) return;
  if ((unsigned)category >= sizeof names / sizeof *names) rb_raise(rb_eArgError, "invalid category: %d", (int)category);
  MESSAGE(s, format)
  VALUE options = rb_hash_new(), a[] = {rb_sprintf("%s%s%d: warning: %"PRIsVALUE"\n", file ? file : "", file ? ":" : "", line, s), options};
  rb_hash_aset(options, ID2SYM(rb_intern("category")), names[category] ? ID2SYM(rb_intern(names[category])) : Qnil);
  rb_funcallv_kw(rb_path2class("Warning"), rb_intern("warn"), 2, a, RB_PASS_KEYWORDS);
}
/* Only for reading */
VALUE *rb_ruby_debug_ptr(void)
{
  static VALUE debug;
  debug = rb_gv_get("$DEBUG");
  return &debug;
}

/* ---- generators of random numbers in C */

void rb_random_base_init(rb_random_t *r) { r->seed = INT2FIX(0); }
void rb_random_mark(void *r) { rb_gc_mark(((rb_random_t *)r)->seed); }
void rb_rand_bytes_int32(rb_random_get_int32_func *next, rb_random_t *r, void *to, size_t n)
{
  unsigned int bits = 0;
  for (size_t i = 0; i < n; i++, bits >>= 8) {
    if (i % 4 == 0) bits = next(r);
    ((char *)to)[i] = (char)bits;
  }
}
