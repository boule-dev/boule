/* Functions of many files of CRuby that few gems call. small_test.rb calls it */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/random.h>
#include <ruby/re.h>
#include <ruby/thread.h>
#include <ruby/thread_native.h>
#include <ruby/util.h>
#include <ruby/debug.h>
#include <errno.h>
#include <fcntl.h>
#include <math.h>
#include <signal.h>
#include <string.h>
#include <sys/stat.h>

#define BOOL(x) ((x) ? Qtrue : Qfalse)
static VALUE cstr(const char *p) { return p ? rb_utf8_str_new_cstr(p) : Qnil; }
static VALUE place(const char *from, const char *p) { return p ? LONG2NUM(p - from) : Qnil; }

/* file names */
static VALUE names(VALUE self, VALUE s)
{
  const char *p = StringValueCStr(s), *end = p + RSTRING_LEN(s);
  rb_encoding *e = rb_enc_get(s);
  long base = 0, all = RSTRING_LEN(s), n = RSTRING_LEN(s);
  VALUE r = rb_ary_new_from_args(5, BOOL(rb_is_absolute_path(p)), place(p, rb_enc_path_next(p, end, e)), place(p, rb_enc_path_skip_prefix(p, end, e)),
                                 place(p, rb_enc_path_last_separator(p, end, e)), place(p, rb_enc_path_end(p, end, e)));
  const char *b = ruby_enc_find_basename(p, &base, &all, e);
#define INSIDE(b) (b >= p - 1 && b <= end ? place(p, b) : rb_str_new_cstr(b)) /* it can be a "/" of Ruby's own */
  rb_ary_push(r, INSIDE(b));
  rb_ary_push(r, LONG2NUM(base));
  rb_ary_push(r, LONG2NUM(all));
  b = ruby_enc_find_basename(p, NULL, NULL, e);
  rb_ary_push(r, INSIDE(b));
  const char *x = ruby_enc_find_extname(p, &n, e);
  rb_ary_push(r, place(p, x));
  return rb_ary_push(r, x ? LONG2NUM(n) : Qnil);
}
static VALUE find_ext(VALUE self, VALUE path)
{
  static const char *const endings[] = {".so", ".rb", ".txt", NULL};
  int n = rb_find_file_ext(&path, endings);
  return rb_ary_new_from_args(2, INT2NUM(n), path);
}
static int each_path(const char *path, VALUE all, void *e) { rb_ary_push(all, rb_enc_str_new_cstr(path, e)); return RARRAY_LEN(all) == 5 ? 7 : 0; }
static VALUE glob(VALUE self, VALUE pattern, VALUE flags, VALUE braces)
{
  VALUE all = rb_ary_new();
  int n = (RTEST(braces) ? ruby_brace_glob : ruby_glob)(StringValueCStr(pattern), NUM2INT(flags), each_path, all);
  return rb_ary_new_from_args(2, INT2NUM(n), rb_ary_sort(all));
}
static VALUE file_stat(VALUE self, VALUE path)
{
  struct stat s;
  if (stat(StringValueCStr(path), &s)) rb_sys_fail_str(path);
  return rb_stat_new(&s);
}

/* modes */
static VALUE modes(VALUE self, VALUE mode)
{
  int all = rb_io_modestr_fmode(StringValueCStr(mode)), flags = rb_io_modestr_oflags(StringValueCStr(mode));
  /* not the number itself: IL has that of Linux everywhere */
  return rb_ary_new_from_args(7, INT2NUM(all), INT2NUM(flags & (O_RDONLY | O_WRONLY | O_RDWR)), BOOL(flags & O_CREAT), BOOL(flags & O_TRUNC), BOOL(flags & O_APPEND),
                              BOOL(flags & O_EXCL), INT2NUM(rb_io_oflags_fmode(flags)));
}
static VALUE encoding_option(VALUE self, VALUE options)
{
  rb_encoding *external = NULL, *internal = NULL;
  enum rb_io_mode mode = 0;
  int found = rb_io_extract_encoding_option(options, &external, &internal, &mode);
  return rb_ary_new_from_args(4, INT2NUM(found), external ? rb_enc_from_encoding(external) : Qnil, internal ? rb_enc_from_encoding(internal) : Qnil, INT2NUM(mode));
}
static VALUE set_timeout(VALUE self, VALUE io, VALUE t) { rb_io_set_timeout(io, t); return rb_io_timeout(io); }
static VALUE binmode(VALUE self, VALUE io) { return BOOL(rb_io_ascii8bit_binmode(io) == io); }

/* processes and signals */
static VALUE wait_for(VALUE self, VALUE pid, VALUE flags) { return rb_process_status_wait(NUM2PIDT(pid), NUM2INT(flags)); }
static VALUE last_status(VALUE self, VALUE status, VALUE pid) { rb_last_status_set(NUM2INT(status), NUM2PIDT(pid)); return rb_last_status_get(); }
static VALUE proc_exec(VALUE self, VALUE command)
{
  errno = 0;
  int n = rb_proc_exec(StringValueCStr(command));
  return rb_ary_new_from_args(2, INT2NUM(n), INT2NUM(errno));
}
static VALUE f_exec(int argc, VALUE *argv, VALUE self) { return rb_f_exec(argc, argv); }
static VALUE leave(VALUE self, VALUE status) { rb_exit(NUM2INT(status)); return Qnil; }
static VALUE interrupt(VALUE self) { rb_interrupt(); return Qnil; }
static VALUE signal_name(VALUE self, VALUE n) { return cstr(ruby_signal_name(NUM2INT(n))); }
static VALUE default_signal(VALUE self, VALUE n) { ruby_default_signal(NUM2INT(n)); return Qnil; }
static VALUE set_env(VALUE self, VALUE name, VALUE v)
{
  if (NIL_P(v)) ruby_unsetenv(StringValueCStr(name));
  else ruby_setenv(StringValueCStr(name), StringValueCStr(v));
  return cstr(getenv(StringValueCStr(name)));
}
static VALUE cwd(VALUE self)
{
  char *p = ruby_getcwd();
  VALUE s = cstr(p);
  xfree(p);
  return s;
}
static void one_word(const char *p, int n, void *all) { rb_ary_push((VALUE)all, rb_str_new(p, n)); }
static VALUE words(VALUE self, VALUE s)
{
  VALUE all = rb_ary_new();
  ruby_each_words(StringValueCStr(s), one_word, (void *)all);
  return all;
}

/* locks: a thread of Ruby waits, without the lock of Ruby, until another says so */
static rb_nativethread_lock_t lock;
static rb_nativethread_cond_t changed;
static int state;
static void *wait_changed(void *turns)
{
  rb_native_mutex_lock(&lock);
  while (state < 3) rb_native_cond_wait(&changed, &lock);
  state++;
  rb_native_cond_broadcast(&changed);
  rb_native_mutex_unlock(&lock);
  return NULL;
}
static VALUE wait_native(VALUE self) { rb_thread_call_without_gvl(wait_changed, NULL, NULL, NULL); return INT2NUM(state); }
static VALUE wake_native(VALUE self, VALUE all)
{
  rb_native_mutex_lock(&lock);
  state++;
  if (RTEST(all)) rb_native_cond_broadcast(&changed);
  else rb_native_cond_signal(&changed);
  rb_native_mutex_unlock(&lock);
  return Qnil;
}
static VALUE locks(VALUE self)
{
  rb_nativethread_lock_t m;
  rb_nativethread_cond_t c;
  struct timespec start, end;
  rb_nativethread_lock_initialize(&m);
  rb_native_cond_initialize(&c);
  rb_nativethread_lock_lock(&m);
  int busy = rb_native_mutex_trylock(&m) != 0;
  clock_gettime(CLOCK_MONOTONIC, &start);
  rb_native_cond_timedwait(&c, &m, 60);
  clock_gettime(CLOCK_MONOTONIC, &end);
  double ms = (end.tv_sec - start.tv_sec) * 1e3 + (end.tv_nsec - start.tv_nsec) / 1e6;
  rb_nativethread_lock_unlock(&m);
  int free = rb_native_mutex_trylock(&m) == 0;
  rb_native_mutex_unlock(&m);
  rb_native_cond_destroy(&c);
  rb_nativethread_lock_destroy(&m);
  rb_nativethread_id_t me = rb_nativethread_self(), again = rb_nativethread_self();
  return rb_ary_new_from_args(4, BOOL(busy), BOOL(ms >= 55 && ms < 2000), BOOL(free), BOOL(!memcmp(&me, &again, sizeof me)));
}

/* classes, constants and variables */
static VALUE frame(int argc, VALUE *argv, VALUE self)
{
  ID name = 0;
  VALUE c = Qnil;
  int found = rb_frame_method_id_and_class(&name, &c);
  return rb_ary_new_from_args(4, INT2NUM(found), ID2SYM(name), c, rb_current_receiver());
}
static VALUE freeze_singleton(VALUE self, VALUE v) { rb_freeze_singleton_class(v); return v; }
static VALUE init_copy(VALUE self, VALUE to, VALUE from) { return BOOL(rb_mod_init_copy(to, from) == to); }
static VALUE set_path(VALUE self, VALUE c, VALUE under, VALUE name)
{
  if (RB_TYPE_P(name, T_STRING)) rb_set_class_path(c, under, StringValueCStr(name));
  else rb_set_class_path_string(c, under, rb_sym2str(name));
  return rb_ary_new_from_args(3, rb_class_path_cached(c), rb_class_path(c), rb_mod_name(c));
}
static VALUE autoloads(VALUE self, VALUE c, VALUE name) 
{
  VALUE before = rb_autoload_p(c, SYM2ID(name)), loaded = rb_autoload_load(c, SYM2ID(name));
  return rb_ary_new_from_args(3, before, loaded, rb_autoload_p(c, SYM2ID(name)));
}
static VALUE cvar(VALUE self, VALUE c, VALUE name)
{
  VALUE front = 0, v = rb_cvar_find(c, rb_to_id(name), &front);
  return rb_ary_new_from_args(2, v, front == c || front == rb_path2class("Parent") ? front : Qnil);
}
static VALUE constants(VALUE self, VALUE c, VALUE all)
{
  void *t = RTEST(all) ? rb_mod_const_of(c, NULL) : rb_mod_const_at(c, NULL);
  rb_clear_constant_cache_for_id(rb_intern("A"));
  return rb_ary_sort(rb_const_list(t));
}
static VALUE trace_var(int argc, VALUE *argv, VALUE self) { return rb_f_trace_var(argc, argv); }
static VALUE untrace_var(int argc, VALUE *argv, VALUE self) { return rb_f_untrace_var(argc, argv); }
static VALUE bare_struct(VALUE self, VALUE under)
{
  VALUE c = NIL_P(under) ? rb_struct_define_without_accessor("BareStruct", rb_cStruct, rb_struct_alloc_noinit, "a", "b", NULL)
                         : rb_struct_define_without_accessor_under(under, "BareStruct", rb_cStruct, rb_struct_alloc_noinit, "a", "b", NULL);
  VALUE s = rb_struct_alloc(c, rb_ary_new_from_args(2, INT2FIX(1), INT2FIX(2)));
  return rb_ary_new_from_args(4, c, rb_ary_dup(rb_struct_members(s)), rb_struct_getmember(s, rb_intern("b")), s);
}
static VALUE basic(VALUE self, VALUE c, VALUE name) { return BOOL(rb_method_basic_definition_p(c, SYM2ID(name))); }
static VALUE refinement(VALUE self) { return rb_obj_class(rb_refinement_new()); }
static VALUE copy_finalizer(VALUE self, VALUE to, VALUE from) { rb_gc_copy_finalizer(to, from); return Qnil; }

/* calls */
static VALUE pass_block(int argc, VALUE *argv, VALUE self) { return rb_funcall_passing_block_kw(argv[0], SYM2ID(argv[1]), argc - 2, argv + 2, RB_PASS_CALLED_KEYWORDS); }
static VALUE count(VALUE v, VALUE args, VALUE e) { return rb_ary_new_from_args(2, v, args); }
static VALUE enumerator(int argc, VALUE *argv, VALUE self) { return rb_enumeratorize_with_size_kw(argv[0], argv[1], argc - 2, argv + 2, count, RB_PASS_CALLED_KEYWORDS); }
static VALUE eval_cmd(VALUE self, VALUE command, VALUE arguments, VALUE keywords) { return rb_eval_cmd_kw(command, arguments, RTEST(keywords)); }
static VALUE eval_wrap(VALUE self, VALUE code)
{
  int failed = 0;
  VALUE v = rb_eval_string_wrap(StringValueCStr(code), &failed), e = rb_errinfo();
  rb_set_errinfo(Qnil);
  return rb_ary_new_from_args(3, failed ? Qnil : v, INT2NUM(failed), e);
}
static VALUE rescued(VALUE data, VALUE e) { return rb_ary_new_from_args(2, data, e); }
static VALUE vrescue(VALUE (*f)(VALUE), VALUE data, ...)
{
  va_list l;
  va_start(l, data);
  VALUE v = rb_vrescue2(f, data, rescued, data, l);
  va_end(l);
  return v;
}
static VALUE yield(VALUE v) { return rb_yield(v); }
static VALUE rescue2(VALUE self, VALUE v) { return vrescue(yield, v, rb_eArgError, rb_eIndexError, (VALUE)0); }
static VALUE f_require(VALUE self, VALUE file) { return rb_f_require(self, file); }
static VALUE symbol(VALUE self, VALUE file, VALUE name) { return BOOL(rb_ext_resolve_symbol(StringValueCStr(file), StringValueCStr(name)) != NULL); }
static VALUE outer(VALUE v, VALUE arg, int again)
{
  if (again) return rb_ary_new_from_args(2, v == rb_ary_entry(arg, 0) ? ID2SYM(rb_intern("outermost")) : ID2SYM(rb_intern("inner")), arg);
  VALUE all = rb_ary_new();
  for (long i = 0; i < RARRAY_LEN(v); i++) {
    VALUE x = rb_ary_entry(v, i);
    rb_ary_push(all, RB_TYPE_P(x, T_ARRAY) ? rb_exec_recursive_outer(outer, x, arg) : x);
  }
  return all;
}
static VALUE recursive_outer(VALUE self, VALUE v) { return rb_exec_recursive_outer(outer, v, rb_ary_new_from_args(1, v)); }
static VALUE outer_paired(VALUE v, VALUE other, int again)
{
  if (again) return ID2SYM(rb_intern("again"));
  VALUE all = rb_ary_new();
  for (long i = 0; i < RARRAY_LEN(v); i++) {
    VALUE x = rb_ary_entry(v, i), y = rb_ary_entry(other, i);
    rb_ary_push(all, RB_TYPE_P(x, T_ARRAY) && RB_TYPE_P(y, T_ARRAY) ? rb_exec_recursive_paired_outer(outer_paired, x, y, y) : BOOL(rb_equal(x, y)));
  }
  return all;
}
static VALUE recursive_paired(VALUE self, VALUE v, VALUE other) { return rb_exec_recursive_paired_outer(outer_paired, v, other, other); }

/* numbers, symbols and strings */
static VALUE shift(VALUE self, VALUE a, VALUE b) { return rb_big_rshift(a, b); }
static VALUE polar(VALUE self, VALUE a, VALUE b) { return rb_complex_polar(a, b); }
static VALUE check_float(VALUE self, VALUE v) { return rb_check_to_float(v); }
static VALUE check_int(VALUE self, VALUE v) { return rb_check_to_int(v); }
static VALUE num2fix(VALUE self, VALUE v) { return rb_num2fix(v); }
static VALUE pack(int argc, VALUE *argv, VALUE self) { return rb_enum_values_pack(argc, argv); }
static VALUE junk(VALUE self, VALUE v) { return BOOL(rb_is_junk_id(SYM2ID(v))); }
static VALUE attrset(VALUE self, VALUE v) { return ID2SYM(rb_id_attrset(SYM2ID(v))); }
static VALUE all_symbols(VALUE self) { return BOOL(RARRAY_LEN(rb_sym_all_symbols()) > 100); }
static VALUE memsearch(VALUE self, VALUE what, VALUE in) { return LONG2NUM(rb_memsearch(RSTRING_PTR(what), RSTRING_LEN(what), RSTRING_PTR(in), RSTRING_LEN(in), rb_enc_get(in))); }
static VALUE coderange(VALUE self, VALUE s, VALUE range)
{
  int r = NUM2INT(range) * ENC_CODERANGE_7BIT;
  long n = rb_str_coderange_scan_restartable(RSTRING_PTR(s), RSTRING_END(s), rb_enc_get(s), &r);
  return rb_ary_new_from_args(2, LONG2NUM(n), INT2NUM(r / ENC_CODERANGE_7BIT));
}
static VALUE kcode(VALUE self, VALUE c)
{
  int option = 0, encoding = 0, n = rb_char_to_option_kcode(NUM2INT(c), &option, &encoding);
  return rb_ary_new_from_args(3, INT2NUM(n), INT2NUM(option), encoding < 0 ? Qnil : cstr(rb_enc_name(rb_enc_from_index(encoding))));
}
static VALUE capable(VALUE self, VALUE v) { return BOOL(rb_enc_capable(v)); }
static VALUE add_encodings(VALUE self)
{
  int dummy = rb_define_dummy_encoding("BOULE-DUMMY"), alias = rb_enc_alias("BOULE-ALIAS", "EUC-JP");
  return rb_ary_new_from_args(3, rb_enc_from_encoding(rb_enc_from_index(dummy)), BOOL(alias == rb_enc_find_index("EUC-JP")), rb_enc_from_encoding(rb_enc_find("boule-alias")));
}
static VALUE add_dummy(VALUE self, VALUE name) { return INT2NUM(rb_define_dummy_encoding(StringValueCStr(name)) > 0); }
static VALUE add_again(VALUE self) { rb_define_dummy_encoding("BOULE-DUMMY"); return Qnil; }

/* small things */
#undef rb_check_frozen
#undef rb_str_buf_cat2
#undef rb_str_dup_frozen
static VALUE functions(VALUE self, VALUE s)
{
  rb_check_frozen(s);
  rb_str_buf_cat2(s, "bc");
  VALUE f = rb_str_dup_frozen(s), a = rb_ary_new_from_args(2, INT2FIX(1), INT2FIX(2)), h = rb_hash_new(), pairs[] = {INT2FIX(1), INT2FIX(2), INT2FIX(3), INT2FIX(4)};
  rb_ary_modify(a);
  VALUE *p = rb_ary_ptr_use_start(a), sum = LONG2NUM(NUM2LONG(p[0]) + NUM2LONG(p[1]));
  rb_ary_ptr_use_end(a);
  rb_hash_bulk_insert_into_st_table(4, pairs, h);
  return rb_ary_new_from_args(5, s, f, BOOL(OBJ_FROZEN(f)), sum, h);
}
static VALUE modify(VALUE self, VALUE a) { rb_ary_modify(a); return a; }
static VALUE print(VALUE self, VALUE v) { rb_p(v); return Qnil; }
static VALUE overflow(VALUE self) { ruby_malloc_add_size_overflow(1, SIZE_MAX); return Qnil; }
static VALUE compile_warn(VALUE self, VALUE n) { rb_category_compile_warn(NUM2INT(n), "some.rb", 12, "%s %d", "text", 5); return Qnil; }
static VALUE is_debug(VALUE self) { return ruby_debug; }

static int each_safe(st_data_t k, st_data_t v, st_data_t all) { rb_ary_push((VALUE)all, rb_ary_new_from_args(2, (VALUE)k, (VALUE)v)); return k == (st_data_t)INT2FIX(2) ? ST_DELETE : ST_CONTINUE; }
static VALUE st_safe(VALUE self)
{
  st_table *t = st_init_numtable();
  VALUE all = rb_ary_new();
  for (int i = 1; i < 4; i++) st_insert(t, INT2FIX(i), INT2FIX(i * i));
  st_foreach_safe(t, each_safe, all);
  rb_ary_push(all, INT2NUM((int)t->num_entries));
  st_free_table(t);
  return all;
}

/* random numbers of an extension, as in the gem random-formatter and others: 1, 2, 3... */
struct counter { rb_random_t base; unsigned int next; };
static unsigned int next_int(rb_random_t *r) { return ((struct counter *)r)->next++ * 0x01020304u; }
static VALUE random_bytes(VALUE self, VALUE n)
{
  struct counter c = {{0}, 1};
  char buffer[32];
  rb_random_base_init(&c.base);
  rb_rand_bytes_int32(next_int, &c.base, buffer, NUM2INT(n));
  return rb_ary_new_from_args(2, c.base.seed, rb_str_new(buffer, NUM2INT(n)));
}

/* a class that Marshal writes as another */
static VALUE dump_as(VALUE v) { VALUE old = rb_obj_alloc(rb_path2class("OldRange")); rb_ivar_set(old, rb_intern("@both"), rb_ary_new_from_args(2, rb_ivar_get(v, rb_intern("@a")), rb_ivar_get(v, rb_intern("@b")))); return old; }
static VALUE load_as(VALUE to, VALUE old)
{
  VALUE both = rb_ivar_get(old, rb_intern("@both"));
  rb_ivar_set(to, rb_intern("@a"), rb_ary_entry(both, 0));
  rb_ivar_set(to, rb_intern("@b"), rb_ary_entry(both, 1));
  return to;
}
static VALUE marshal_as(VALUE self, VALUE c, VALUE old) { rb_marshal_define_compat(c, old, dump_as, load_as); return Qnil; }

void Init_small_test(void)
{
  rb_native_mutex_initialize(&lock);
  rb_native_cond_initialize(&changed);
  VALUE m = rb_define_module("SmallTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(add_dummy, 1) F(names, 1) F(find_ext, 1) F(glob, 3) F(file_stat, 1) F(modes, 1) F(encoding_option, 1) F(set_timeout, 2) F(binmode, 1)
  F(wait_for, 2) F(last_status, 2) F(proc_exec, 1) F(f_exec, -1) F(leave, 1) F(interrupt, 0) F(signal_name, 1) F(default_signal, 1) F(set_env, 2) F(cwd, 0) F(words, 1)
  F(wait_native, 0) F(wake_native, 1) F(locks, 0)
  F(frame, -1) F(freeze_singleton, 1) F(init_copy, 2) F(set_path, 3) F(autoloads, 2) F(cvar, 2) F(constants, 2) F(trace_var, -1) F(untrace_var, -1) F(bare_struct, 1)
  F(basic, 2) F(refinement, 0) F(copy_finalizer, 2)
  F(pass_block, -1) F(enumerator, -1) F(eval_cmd, 3) F(eval_wrap, 1) F(rescue2, 1) F(f_require, 1) F(symbol, 2) F(recursive_outer, 1) F(recursive_paired, 2)
  F(shift, 2) F(polar, 2) F(check_float, 1) F(check_int, 1) F(num2fix, 1) F(pack, -1) F(junk, 1) F(attrset, 1) F(all_symbols, 0) F(memsearch, 2) F(coderange, 2) F(kcode, 1)
  F(capable, 1) F(add_encodings, 0) F(add_again, 0)
  F(functions, 1) F(modify, 1) F(print, 1) F(overflow, 0) F(compile_warn, 1) F(is_debug, 0) F(st_safe, 0) F(random_bytes, 1) F(marshal_as, 2)
}
