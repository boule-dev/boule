// Functions of c/methods.c. Those that ruby/spec has (test/capi/specs.py) are here only if more is to be said about them
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/random.h>
#include <ruby/re.h>
#include <ruby/thread.h>

#define NO_ARGUMENT(F) \
  F(rb_complex_real) F(rb_complex_imag) F(rb_complex_abs) F(rb_complex_arg) F(rb_complex_uminus) F(rb_complex_conjugate) F(rb_flt_rationalize) \
  F(rb_mod_included_modules) F(rb_class_attached_object) F(rb_class_subclasses) F(rb_str_dump) F(rb_str_succ) F(rb_reg_match_last) F(rb_reg_match_pre) \
  F(rb_reg_match_post) F(rb_file_size) F(rb_find_file) F(rb_io_eof) F(rb_io_getbyte) F(rb_io_gets) F(rb_to_float) F(rb_reg_quote) \
  F(rb_obj_is_method) F(rb_obj_is_fiber) F(rb_proc_times) F(rb_thread_run) F(rb_thread_kill) F(rb_thread_wakeup_alive) F(rb_require_string) F(rb_file_dirname)
#define ONE_ARGUMENT(F) \
  F(rb_ary_assoc) F(rb_ary_rassoc) F(rb_ary_cmp) F(rb_ary_shared_with_p) F(rb_big_plus) F(rb_big_minus) F(rb_big_mul) F(rb_big_div) F(rb_big_idiv) \
  F(rb_big_modulo) F(rb_big_divmod) F(rb_big_pow) F(rb_big_and) F(rb_big_or) F(rb_big_xor) F(rb_big_lshift) F(rb_big_eq) F(rb_big_eql) F(rb_complex_plus) \
  F(rb_complex_minus) F(rb_complex_mul) F(rb_complex_div) F(rb_complex_pow) F(rb_flt_rationalize_with_prec) F(rb_mod_include_p) F(rb_str_replace) \
  F(rb_io_ungetbyte) F(rb_io_ungetc) F(rb_obj_remove_instance_variable) F(rb_mod_remove_cvar) F(rb_file_directory_p) F(rb_file_expand_path) F(rb_file_absolute_path)
#define ANY_ARGUMENTS(F) \
  F(rb_obj_singleton_methods) F(rb_mod_constants) F(rb_mod_class_variables) F(rb_obj_instance_exec) F(rb_mod_module_exec) F(rb_class_new_instance_pass_kw)

#define CALL0(f) static VALUE t_##f(VALUE s, VALUE v) { return f(v); }
#define CALL1(f) static VALUE t_##f(VALUE s, VALUE v, VALUE x) { return f(v, x); }
#define CALLN(f) static VALUE t_##f(int argc, VALUE *argv, VALUE s) { return f(argc - 1, argv + 1, argv[0]); }
NO_ARGUMENT(CALL0) ONE_ARGUMENT(CALL1) ANY_ARGUMENTS(CALLN)

#define T(name, params, ...) static VALUE t_##name params { __VA_ARGS__; return Qnil; }

T(symname, (VALUE s, VALUE v), return rb_enc_symname2_p(RSTRING_PTR(v), RSTRING_LEN(v), rb_enc_get(v)) ? Qtrue : Qfalse)
T(ascget, (VALUE s, VALUE v),
  int n = -9, c = rb_enc_ascget(RSTRING_PTR(v), RSTRING_END(v), &n, rb_enc_get(v)); return rb_ary_new3(2, INT2FIX(c), c < 0 ? Qnil : INT2FIX(n)))
T(cases, (VALUE s, VALUE v),
  rb_encoding *e = rb_enc_get(v); int c = RSTRING_PTR(v)[0] & 255; return rb_ary_new3(3, INT2FIX(rb_enc_toupper(c, e)), INT2FIX(rb_enc_tolower(c, e)), INT2FIX(!!rb_enc_unicode_p(e))))
T(mbclen, (VALUE s, VALUE v), return INT2FIX(rb_enc_mbclen(RSTRING_PTR(v), RSTRING_END(v), rb_enc_get(v))))
T(scrub, (VALUE s, VALUE v, VALUE with), return rb_str_scrub(v, with))
T(ellipsize, (VALUE s, VALUE v, VALUE n), return rb_str_ellipsize(v, NUM2LONG(n)))
T(comparable, (VALUE s, VALUE a, VALUE b), return rb_ary_new3(2, INT2FIX(!!rb_str_comparable(a, b)), INT2FIX(!!rb_str_hash_cmp(a, b))))

T(search, (VALUE s, VALUE r, VALUE v, VALUE from, VALUE reverse), return LONG2NUM(rb_reg_search(r, v, NUM2LONG(from), RTEST(reverse))))
T(match2, (VALUE s, VALUE r), return rb_reg_match2(r))
T(defined, (VALUE s, VALUE n, VALUE m), return rb_reg_nth_defined(NUM2INT(n), m))
T(backref_number, (VALUE s, VALUE m, VALUE name), return INT2FIX(rb_reg_backref_number(m, name)))
T(regexp, (VALUE s, VALUE v, VALUE options), return rb_ary_new3(2, rb_reg_new_str(v, NUM2INT(options)), rb_reg_init_str(rb_reg_alloc(), v, NUM2INT(options))))

T(polar, (VALUE s, VALUE a, VALUE b), return rb_complex_new_polar(a, b))
T(cmp, (VALUE s, VALUE a, VALUE b), return rb_dbl_cmp(NUM2DBL(a), NUM2DBL(b)))
T(zero, (VALUE s, VALUE a), return INT2FIX(rb_bigzero_p(a)))
T(shorts, (VALUE s, VALUE a), int x = rb_num2short(a), y = rb_num2ushort(a); return rb_ary_new3(2, INT2FIX(x), INT2FIX(y)))
T(longs, (VALUE s, VALUE a), long x = rb_num2long(a); unsigned long y = rb_num2ulong(a); return rb_ary_new3(2, LONG2NUM(x), ULONG2NUM(y)))
T(unpack, (VALUE s, VALUE bytes, VALUE size, VALUE flags), return rb_integer_unpack(RSTRING_PTR(bytes), RSTRING_LEN(bytes) / NUM2LONG(size), NUM2LONG(size), 0, NUM2INT(flags)))
T(pair, (VALUE s, VALUE a, VALUE b, VALUE all), return DBL2NUM(rb_int_pair_to_real(NUM2UINT(a), NUM2UINT(b), RTEST(all))))
T(random, (VALUE s, VALUE r),
  unsigned int a = rb_random_int32(r); double b = rb_random_real(r); VALUE c = rb_random_bytes(r, 5); unsigned long d = rb_random_ulong_limited(r, 1000);
  return rb_ary_new3(4, UINT2NUM(a), DBL2NUM(b), c, ULONG2NUM(d)))

static VALUE yes(VALUE key, VALUE old, VALUE new) { return rb_ary_new3(3, key, old, new); }
T(update_by, (VALUE s, VALUE a, VALUE b, VALUE with), return rb_hash_update_by(a, b, RTEST(with) ? yes : NULL))
static VALUE at(VALUE v, long i) { return rb_ary_new3(2, v, LONG2NUM(i)); }
T(values_at, (int argc, VALUE *argv, VALUE s), return rb_get_values_at(argv[0], NUM2LONG(argv[1]), argc - 2, argv + 2, at))
T(clear, (VALUE s), VALUE a[4] = {Qtrue, Qtrue, Qtrue, Qtrue}; rb_mem_clear(a + 1, 2); return rb_ary_new_from_values(4, a))

T(inheritable, (VALUE s, VALUE c), rb_check_inheritable(c))
T(remove_method, (VALUE s, VALUE c, VALUE name), rb_remove_method_id(c, rb_to_id(name)))
T(method_arity, (VALUE s, VALUE c, VALUE name), return INT2FIX(rb_mod_method_arity(c, rb_to_id(name))))
T(frozen, (VALUE s, VALUE v), rb_frozen_error_raise(v, "no %d", 5))
T(frozen_object, (VALUE s, VALUE v), rb_error_frozen_object(v))
T(load_error, (VALUE s, VALUE path), rb_loaderror_with_path(path, "no %s", "file"))
T(sys_fail, (VALUE s, VALUE m, VALUE text), rb_mod_syserr_fail_str(m, 2, text))
T(would_block, (VALUE s, VALUE how), rb_readwrite_syserr_fail(NUM2INT(how), EAGAIN, "in C"))
T(warnings, (VALUE s), rb_compile_warn("a.rb", 3, "one %d", 1); rb_compile_warning("b.rb", 4, "two %d", 2); errno = 2; rb_sys_warning("three %d", 3))
T(exit, (VALUE s, VALUE n), rb_f_exit(1, &n))
T(abort, (VALUE s, VALUE text), rb_f_abort(1, &text))

// keywords
T(public_kw, (int argc, VALUE *argv, VALUE s), return rb_funcallv_public_kw(argv[0], rb_to_id(argv[1]), argc - 2, argv + 2, rb_keyword_given_p()))
T(check_kw, (int argc, VALUE *argv, VALUE s),
  VALUE v = rb_check_funcall_kw(argv[0], rb_to_id(argv[1]), argc - 2, argv + 2, rb_keyword_given_p()); return v == Qundef ? ID2SYM(rb_intern("none")) : v)
T(method_kw, (int argc, VALUE *argv, VALUE s), return rb_method_call_kw(argc - 1, argv + 1, argv[0], RB_PASS_CALLED_KEYWORDS))
T(method_block, (int argc, VALUE *argv, VALUE s), return rb_method_call_with_block_kw(argc - 1, argv + 1, argv[0], rb_block_proc(), RB_PASS_CALLED_KEYWORDS))
T(splat_kw, (VALUE s, VALUE a, VALUE k), return rb_yield_splat_kw(a, RTEST(k)))
T(yield_block, (VALUE s, VALUE a), return rb_block_call(a, rb_intern("each_with_index"), 0, NULL, rb_yield_block, Qnil))

// a block that gets a pointer, not an object
struct pointer { int seen; };
static VALUE to_pointer(RB_BLOCK_CALL_FUNC_ARGLIST(x, v)) { ((struct pointer *)v)->seen += NUM2INT(x); return Qtrue; }
T(iterate, (VALUE s, VALUE list), struct pointer p = {0}; rb_iterate(rb_each, list, to_pointer, (VALUE)&p); return INT2FIX(p.seen))
// Fibers
static VALUE body(RB_BLOCK_CALL_FUNC_ARGLIST(first, data))
{
  VALUE list = rb_ary_new3(2, data, first);
  for (int i = 0; i < 3; i++) rb_ary_push(list, rb_fiber_yield(1, &list));
  rb_ary_push(list, rb_yield_values(1, INT2FIX(5)));
  return list;
}
static VALUE body_kw(RB_BLOCK_CALL_FUNC_ARGLIST(first, data))
{
  VALUE k = rb_hash_new();
  rb_hash_aset(k, ID2SYM(rb_intern("k")), data);
  return rb_fiber_yield_kw(1, &k, RB_PASS_KEYWORDS);
}
T(fiber, (VALUE s, VALUE data, VALUE kw), return rb_fiber_new(RTEST(kw) ? body_kw : body, data))
T(fiber_storage, (VALUE s, VALUE storage), return rb_fiber_new_storage(body, Qnil, storage))
T(fiber_resume, (int argc, VALUE *argv, VALUE s), return rb_fiber_resume_kw(argv[0], argc - 1, argv + 1, RB_PASS_CALLED_KEYWORDS))
T(fiber_transfer, (int argc, VALUE *argv, VALUE s), return rb_fiber_transfer_kw(argv[0], argc - 1, argv + 1, RB_PASS_CALLED_KEYWORDS))

// global variables
static VALUE own = Qnil, followed;
T(own, (VALUE s), return own)
T(streams, (VALUE s), return rb_ary_new3(3, rb_stdin, rb_stdout, rb_stderr))
T(gets, (VALUE s), return rb_gets())

// files
T(paths, (VALUE s, VALUE a, VALUE b), VALUE v[] = {a, b}; return rb_ary_new3(2, rb_file_s_expand_path(2, v), rb_file_s_absolute_path(2, v)))
T(getwd, (VALUE s), return rb_dir_getwd())
T(load, (VALUE s, VALUE f, VALUE protect),
  int state = 0; if (RTEST(protect)) rb_load_protect(f, 0, &state); else rb_load(f, 1); if (state) rb_set_errinfo(Qnil); return INT2FIX(!!state))
T(provided, (VALUE s, VALUE f), return INT2FIX(!!rb_provided(StringValueCStr(f))))
T(spawn, (int argc, VALUE *argv, VALUE s),
  int status = 0; char e[200] = ""; rb_pid_t p = argc > 1 ? rb_spawn(argc, argv) : rb_spawn_err(argc, argv, e, sizeof e);
  if (p < 0) return INT2FIX(-1); p = rb_waitpid(p, &status, 0); return rb_ary_new3(2, INT2FIX(p > 0), INT2FIX(WEXITSTATUS(status))))

T(gc, (VALUE s), return rb_ary_new3(3, rb_gc_count() > 0 ? Qtrue : Qfalse, rb_gc_stat(ID2SYM(rb_intern("count"))) > 0 ? Qtrue : Qfalse, rb_gc_latest_gc_info(ID2SYM(rb_intern("state")))))
T(gc_info, (VALUE s, VALUE key), return rb_gc_latest_gc_info(key))
T(threads, (VALUE s), return rb_ary_new3(2, rb_thread_main(), INT2FIX(rb_thread_interrupted(rb_thread_current()))))
T(backtrace, (VALUE s), rb_backtrace())

// allocators
struct held { VALUE v; };
static void mark(void *p) { rb_gc_mark_maybe(((struct held *)p)->v); }
static const rb_data_type_t type = {"held", {mark, RUBY_DEFAULT_FREE}};
static VALUE of_c(VALUE c) { struct held *h; VALUE v = TypedData_Make_Struct(c, struct held, &type, h); h->v = rb_str_new_cstr("of C"); return v; }
T(wrap, (VALUE s, VALUE c), struct held *h; VALUE v = TypedData_Make_Struct(c, struct held, &type, h); h->v = Qtrue; return v)
T(known, (VALUE s, VALUE name), return rb_check_id(&name) ? Qtrue : Qfalse)
T(allocator, (VALUE s, VALUE c), rb_alloc_func_t f = rb_get_alloc_func(c); return !f ? Qnil : f == of_c ? ID2SYM(rb_intern("of_c")) : f(c))
T(set_allocator, (VALUE s, VALUE c), rb_define_alloc_func(c, of_c))
T(undef_allocator, (VALUE s, VALUE c), rb_undef_alloc_func(c))
T(held, (VALUE s, VALUE v), return ((struct held *)rb_check_typeddata(v, &type))->v)

#define DEFINE0(f) rb_define_module_function(m, #f, t_##f, 1);
#define DEFINE1(f) rb_define_module_function(m, #f, t_##f, 2);
#define DEFINEN(f) rb_define_module_function(m, #f, t_##f, -1);
void Init_methods_test(void)
{
  VALUE m = rb_define_module("MethodsTest");
  NO_ARGUMENT(DEFINE0) ONE_ARGUMENT(DEFINE1) ANY_ARGUMENTS(DEFINEN)
#define D(name, n) rb_define_module_function(m, #name, t_##name, n);
  D(symname, 1) D(ascget, 1) D(cases, 1) D(mbclen, 1) D(scrub, 2) D(ellipsize, 2) D(comparable, 2) D(search, 4) D(match2, 1) D(defined, 2) D(backref_number, 2) D(regexp, 2)
  D(polar, 2) D(cmp, 2) D(zero, 1) D(shorts, 1) D(longs, 1) D(unpack, 3) D(pair, 3) D(random, 1) D(update_by, 3) D(values_at, -1) D(clear, 0) D(inheritable, 1)
  D(remove_method, 2) D(method_arity, 2) D(frozen, 1) D(frozen_object, 1) D(load_error, 1) D(sys_fail, 2) D(would_block, 1) D(warnings, 0) D(exit, 1) D(abort, 1)
  D(public_kw, -1) D(check_kw, -1) D(method_kw, -1) D(method_block, -1) D(splat_kw, 2) D(yield_block, 1) D(iterate, 1) D(fiber, 2) D(fiber_storage, 1) D(fiber_resume, -1)
  D(fiber_transfer, -1) D(own, 0) D(streams, 0) D(gets, 0) D(paths, 2) D(getwd, 0) D(load, 2) D(provided, 1) D(spawn, -1) D(gc, 0) D(gc_info, 1) D(threads, 0)
  D(backtrace, 0) D(wrap, 1) D(known, 1) D(allocator, 1) D(set_allocator, 1) D(undef_allocator, 1) D(held, 1)
  rb_define_variable("$methods_own", &own);
  rb_define_readonly_variable("$methods_fixed", &followed);
  followed = rb_str_new_cstr("fixed");
  rb_alias_variable(rb_intern("$methods_other"), rb_intern("$methods_own"));
}
