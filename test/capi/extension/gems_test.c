/* What rugged, rbtree, mini_racer, libxml-ruby, numo-narray and others call. See gems_test.rb */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/thread.h>
#include <ruby/util.h>
int rb_is_const_id(ID), rb_is_class_id(ID), rb_is_instance_id(ID), rb_is_global_id(ID), rb_is_attrset_id(ID), rb_is_local_id(ID);

/* classes without a name, and encodings: the macros call functions of the encoding */
static VALUE class2name(VALUE self, VALUE c) { return rb_str_new_cstr(rb_class2name(c)); }
static VALUE obj_classname(VALUE self, VALUE v) { return rb_str_new_cstr(rb_obj_classname(v)); }
static VALUE ctypes(VALUE self, VALUE code, VALUE encoding)
{
  rb_encoding *e = rb_to_encoding(encoding);
  VALUE all = rb_ary_new();
  for (int type = 0; type <= ONIGENC_MAX_STD_CTYPE; type++)
    if (ONIGENC_IS_CODE_CTYPE(e, NUM2UINT(code), type)) rb_ary_push(all, INT2FIX(type));
  return all;
}
static VALUE isalnum_isspace(VALUE self, VALUE code, VALUE encoding)
{
  rb_encoding *e = rb_to_encoding(encoding);
  return rb_assoc_new(rb_enc_isalnum(NUM2INT(code), e) ? Qtrue : Qfalse, rb_enc_isspace(NUM2INT(code), e) ? Qtrue : Qfalse);
}
static VALUE fold(VALUE self, VALUE s)
{
  rb_encoding *e = rb_enc_get(s);
  const OnigUChar *p = (const OnigUChar *)RSTRING_PTR(s), *end = p + RSTRING_LEN(s);
  VALUE all = rb_ary_new();
  while (p < end) {
    OnigUChar to[ONIGENC_MBC_CASE_FOLD_MAXLEN];
    const OnigUChar *before = p;
    int n = ONIGENC_MBC_CASE_FOLD(e, ONIGENC_CASE_FOLD_DEFAULT, &p, end, to);
    rb_ary_push(all, rb_assoc_new(rb_enc_str_new((char *)to, n, e), INT2FIX(p - before)));
  }
  return all;
}
static VALUE is_unicode(VALUE self, VALUE encoding) { return ONIGENC_IS_UNICODE(rb_to_encoding(encoding)) ? Qtrue : Qfalse; }

/* names */
static VALUE kinds(VALUE self, VALUE s)
{
  ID id = rb_sym2id(s);
  return rb_sprintf("%d%d%d%d%d%d", !!rb_is_const_id(id), !!rb_is_class_id(id), !!rb_is_instance_id(id), !!rb_is_global_id(id), !!rb_is_attrset_id(id), !!rb_is_local_id(id));
}
static VALUE module_eval(int argc, VALUE *argv, VALUE self) { return rb_mod_module_eval(argc - 1, argv + 1, argv[0]); }

static VALUE with_block(VALUE self, VALUE a, VALUE block, VALUE name) { return rb_funcall_with_block(a, SYM2ID(name), 0, 0, block); }
static VALUE passing_block(VALUE self, VALUE a, VALUE name) { return rb_funcall_passing_block(a, SYM2ID(name), 0, 0); }

/* numbers and procs */
static VALUE fix2uint(VALUE self, VALUE v) { return ULONG2NUM(rb_fix2uint(v)); }
static VALUE numwords(VALUE self, VALUE v, VALUE bits)
{
  size_t left = 99, n = rb_absint_numwords(v, NUM2SIZET(bits), &left);
  return rb_ary_new_from_args(3, SIZET2NUM(n), SIZET2NUM(left), SIZET2NUM(rb_absint_numwords(v, NUM2SIZET(bits), NULL)));
}
static VALUE arity(VALUE self, VALUE p) { return rb_assoc_new(INT2NUM(rb_proc_arity(p)), rb_proc_lambda_p(p)); }
static VALUE sequence(VALUE self, VALUE v)
{
  rb_arithmetic_sequence_components_t c;
  if (!rb_arithmetic_sequence_extract(v, &c)) return Qnil;
  return rb_ary_new_from_args(4, c.begin, c.end, c.step, c.exclude_end ? Qtrue : Qfalse);
}
static VALUE digits(VALUE self)
{
  VALUE all = rb_ary_new();
  for (int i = 0; i < 256; i++) rb_ary_push(all, INT2FIX(ruby_digit36_to_number_table[i]));
  return rb_assoc_new(rb_str_new_cstr(ruby_hexdigits), all);
}

/* IO and threads */
static VALUE bufwrite(VALUE self, VALUE io, VALUE s) { return SSIZET2NUM(rb_io_bufwrite(io, RSTRING_PTR(s), RSTRING_LEN(s))); }
static VALUE lock_thread(VALUE self) { return rb_thread_lock_native_thread() ? Qtrue : Qfalse; }

/* recursion */
static VALUE show(VALUE v, VALUE argument, int again)
{
  if (again) return rb_str_new_cstr("again");
  if (!RB_TYPE_P(v, T_ARRAY)) return rb_inspect(v);
  VALUE all = rb_str_new_cstr("<");
  for (long i = 0; i < RARRAY_LEN(v); i++) {
    if (RARRAY_AREF(v, i) == argument) rb_raise(rb_eArgError, "found");
    rb_str_append(all, rb_exec_recursive(show, RARRAY_AREF(v, i), argument));
  }
  return rb_str_cat_cstr(all, ">");
}
static VALUE other(VALUE v, VALUE argument, int again) { return again ? ID2SYM(rb_intern("other")) : rb_exec_recursive(show, v, argument); }
static VALUE recursive(VALUE self, VALUE v, VALUE argument) { return rb_exec_recursive(show, v, argument); }
static VALUE recursive_other(VALUE self, VALUE v) { return rb_exec_recursive(other, v, Qnil); }
static VALUE yield_again(VALUE v, VALUE argument, int again) { return again ? ID2SYM(rb_intern("again")) : rb_yield(v); }
static VALUE recursive_block(VALUE self, VALUE v) { return rb_exec_recursive(yield_again, v, Qnil); }
static VALUE same(VALUE a, VALUE b, int again);
static VALUE same_part(VALUE a, VALUE b)
{
  if (!RB_TYPE_P(a, T_ARRAY) || !RB_TYPE_P(b, T_ARRAY)) return rb_equal(a, b);
  return rb_exec_recursive_paired(same, a, b, b);
}
static VALUE same(VALUE a, VALUE b, int again)
{
  if (again) return Qtrue;
  if (RARRAY_LEN(a) != RARRAY_LEN(b)) return Qfalse;
  for (long i = 0; i < RARRAY_LEN(a); i++)
    if (!RTEST(same_part(RARRAY_AREF(a, i), RARRAY_AREF(b, i)))) return Qfalse;
  return Qtrue;
}
static VALUE paired(VALUE self, VALUE a, VALUE b) { return same_part(a, b); }

static VALUE const_from(VALUE self, VALUE k, VALUE name)
{
  VALUE known = rb_const_defined_from(k, SYM2ID(name)) ? Qtrue : Qfalse;
  return rb_ary_new_from_args(2, known, rb_const_get_from(k, SYM2ID(name)));
}
static VALUE finalizer(VALUE self, VALUE v, VALUE block) { return rb_define_finalizer(v, block); }
static VALUE no_finalizer(VALUE self, VALUE v) { return rb_undefine_finalizer(v); }

/* what the crates for Rust use */
static VALUE known(VALUE self, VALUE name)
{
  VALUE a = name, b = name;
  ID id = rb_check_id(&a);
  VALUE s = rb_check_symbol(&b);
  ID other = RB_TYPE_P(b, T_STRING) ? rb_check_id_cstr(RSTRING_PTR(b), RSTRING_LEN(b), rb_enc_get(b)) : id;
  return rb_ary_new_from_args(5, id ? ID2SYM(id) : Qfalse, s, id == other ? Qtrue : Qfalse, a, b);
}
static VALUE twice(VALUE self, VALUE v) { return rb_funcall(v, '*', 1, INT2FIX(2)); }
static VALUE define_id(VALUE self, VALUE k, VALUE name)
{
  VALUE m = rb_define_module_id_under(k, rb_intern("Crate"));
  rb_define_method_id(m, SYM2ID(name), twice, 1);
  return m;
}
static VALUE eval_protect(VALUE self, VALUE code)
{
  int state = 0;
  VALUE v = rb_eval_string_protect(StringValueCStr(code), &state);
  VALUE error = rb_errinfo();
  rb_set_errinfo(Qnil);
  return rb_ary_new_from_args(3, v, state ? Qtrue : Qfalse, error);
}
static VALUE call_kw(VALUE self, VALUE block, VALUE all, VALUE keywords) { return rb_proc_call_kw(block, all, RTEST(keywords) ? RB_PASS_KEYWORDS : RB_NO_KEYWORDS); }
static VALUE fatal(VALUE self) { return rb_ary_new_from_args(2, rb_class_name(rb_eFatal), rb_class_superclass(rb_eFatal)); }
static VALUE exc_fatal(VALUE self, VALUE e) { rb_exc_fatal(e); }

void Init_gems_test(void)
{
  VALUE t = rb_define_module("GemsTest");
#define F(name, n) rb_define_singleton_method(t, #name, name, n);
  F(class2name, 1) F(obj_classname, 1) F(ctypes, 2) F(isalnum_isspace, 2) F(fold, 1) F(is_unicode, 1)
  F(kinds, 1) F(module_eval, -1) F(with_block, 3) F(passing_block, 2)
  F(fix2uint, 1) F(numwords, 2) F(arity, 1) F(sequence, 1) F(digits, 0) F(bufwrite, 2) F(lock_thread, 0)
  F(recursive, 2) F(recursive_other, 1) F(recursive_block, 1) F(paired, 2)
  rb_define_const(t, "SHOWN", rb_exec_recursive(show, rb_ary_new_from_args(1, INT2FIX(1)), Qnil)); /* outside of a method */
  F(const_from, 2) F(finalizer, 2) F(no_finalizer, 1)
  F(known, 1) F(define_id, 2) F(eval_protect, 1) F(call_kw, 3) F(fatal, 0) F(exc_fatal, 1)
}
