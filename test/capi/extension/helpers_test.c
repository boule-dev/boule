/* Small functions that old and new gems use, mostly methods of Ruby that C can call. See helpers_test.rb */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/io.h>
#include <ruby/util.h>

/* structs without a type */
struct counter { long n; VALUE kept; };
static long freed;
static void mark(struct counter *c) { rb_gc_mark(c->kept); }
static void release(struct counter *c) { freed++; xfree(c); }
static void release_other(struct counter *c) { freed += 10000; xfree(c); }
static VALUE counter_new(VALUE class)
{
  struct counter *c;
  VALUE v = Data_Make_Struct(class, struct counter, mark, release, c);
  c->kept = rb_str_new_cstr("kept");
  return v;
}
static VALUE counter_wrap(VALUE class)
{
  struct counter *c = ALLOC(struct counter);
  c->n = 40;
  c->kept = rb_str_new_cstr("wrapped");
  VALUE v = Data_Wrap_Struct(class, 0, -1, c);
  if (RDATA(v)->dmark || RDATA(v)->dfree != RUBY_DEFAULT_FREE) rb_raise(rb_eRuntimeError, "another dmark or dfree");
  RDATA(v)->dmark = (RUBY_DATA_FUNC)mark;
  RDATA(v)->dfree = (RUBY_DATA_FUNC)release_other;
  return v;
}
static VALUE counter_next(VALUE self)
{
  struct counter *c;
  Data_Get_Struct(self, struct counter, c);
  return rb_ary_new_from_args(2, LONG2NUM(++c->n), c->kept);
}
static VALUE counter_keep(VALUE self, VALUE v) { return ((struct counter *)DATA_PTR(self))->kept = v; }
/* what it keeps is in a variable of C while the block takes it away */
static VALUE counter_take(VALUE self)
{
  VALUE kept = ((struct counter *)DATA_PTR(self))->kept;
  rb_yield(Qnil);
  return counter_next(kept);
}
static VALUE counter_empty(VALUE class) { return Data_Wrap_Struct(class, 0, 0, 0); }
static VALUE counter_is_empty(VALUE self) { return DATA_PTR(self) ? Qfalse : Qtrue; }
static VALUE count_freed(VALUE self) { return LONG2NUM(freed); }
static const rb_data_type_t typed = {"typed", {0, RUBY_DEFAULT_FREE}};
static VALUE as_typed(VALUE self, VALUE v) { return rb_check_typeddata(v, &typed) ? Qtrue : Qfalse; }
static VALUE typed_new(VALUE self) { long *n; return TypedData_Make_Struct(rb_cObject, long, &typed, n); }
static VALUE has_type(VALUE self, VALUE v) { return RTYPEDDATA_P(v) ? Qtrue : Qfalse; }
static VALUE untyped_get(VALUE self, VALUE v) { long *n; Data_Get_Struct(v, long, n); return n ? Qtrue : Qfalse; }
static VALUE check_type(VALUE self, VALUE v) { rb_check_type(v, T_DATA); return Qtrue; }
static VALUE is_typed(VALUE self, VALUE v) { return rb_typeddata_is_kind_of(v, &typed) ? Qtrue : Qfalse; }

/* classes */
static VALUE extend(VALUE self, VALUE v, VALUE m) { rb_extend_object(v, m); return v; }
static VALUE include(VALUE self, VALUE c, VALUE m) { rb_include_module(c, m); return Qnil; }
static VALUE prepend(VALUE self, VALUE c, VALUE m) { rb_prepend_module(c, m); return rb_mod_ancestors(c); }
static VALUE alias(VALUE self, VALUE c, VALUE a, VALUE b) { rb_alias(c, SYM2ID(a), SYM2ID(b)); return Qnil; }
static VALUE undef(VALUE self, VALUE c, VALUE a) { rb_undef(c, SYM2ID(a)); return Qnil; }
static VALUE class_new(VALUE self, VALUE super) { return rb_class_new(super); }
static VALUE module_new(VALUE self) { return rb_module_new(); }
static VALUE class_id(VALUE self, VALUE super) { return rb_define_class_id(rb_intern("Unused"), super); }
static VALUE class_id_under(VALUE self, VALUE scope, VALUE super) { return rb_define_class_id_under(scope, rb_intern("Under"), super); }
static VALUE module_id(VALUE self) { return rb_define_module_id(rb_intern("Unused")); }
static VALUE mod_name(VALUE self, VALUE c) { return rb_mod_name(c); }
static VALUE cvar_get(VALUE self, VALUE c, VALUE name) { return rb_cvar_get(c, SYM2ID(name)); }
static VALUE cvar_set(VALUE self, VALUE c, VALUE name, VALUE v) { rb_cvar_set(c, SYM2ID(name), v); return Qnil; }
static VALUE cv_get(VALUE self, VALUE c, VALUE name) { return rb_cv_get(c, StringValueCStr(name)); }
static VALUE cv_set(VALUE self, VALUE c, VALUE name, VALUE v) { rb_define_class_variable(c, StringValueCStr(name), v); return Qnil; }
static VALUE remove_const(VALUE self, VALUE c, VALUE name) { return rb_const_remove(c, SYM2ID(name)); }
static VALUE bound(VALUE self, VALUE c, VALUE name)
{
  ID id = SYM2ID(name);
  VALUE all = rb_ary_new();
  for (int kind = 0; kind < 4; kind++) rb_ary_push(all, INT2FIX(rb_method_boundp(c, id, kind)));
  return all;
}
static VALUE allocate_later(VALUE self, VALUE c) { rb_define_alloc_func(c, counter_new); return Qnil; }
static VALUE is_data(VALUE self, VALUE v) { return RB_TYPE_P(v, T_DATA) ? Qtrue : Qfalse; }
static VALUE allocators(VALUE self, VALUE c) { return rb_ary_new_from_args(2, rb_get_alloc_func(c) == counter_new ? Qtrue : Qfalse, rb_get_alloc_func(c) ? Qtrue : Qfalse); }

/* objects */
static VALUE clone_it(VALUE self, VALUE v) { return rb_obj_clone(v); }
static VALUE init_copy(VALUE self, VALUE v, VALUE from) { return rb_obj_init_copy(v, from); }
static VALUE any_to_s(VALUE self, VALUE v) { return rb_any_to_s(v); }
static VALUE obj_id(VALUE self, VALUE v) { return rb_obj_id(v); }
static VALUE equal(VALUE self, VALUE a, VALUE b) { return rb_ary_new_from_args(2, rb_equal(a, b), rb_eql(a, b) ? Qtrue : Qfalse); }
static int each_variable(ID name, VALUE v, st_data_t all)
{
  rb_ary_push((VALUE)all, rb_assoc_new(ID2SYM(name), v));
  return v == Qnil ? ST_STOP : ST_CONTINUE;
}
static VALUE variables(VALUE self, VALUE v)
{
  VALUE all = rb_ary_new();
  rb_ivar_foreach(v, each_variable, (st_data_t)all);
  return rb_ary_new_from_args(3, SIZET2NUM(rb_ivar_count(v)), rb_obj_instance_variables(v), all);
}
static VALUE members(VALUE self, VALUE c) { VALUE all = rb_struct_s_members(c); return rb_assoc_new(rb_ary_dup(all), rb_obj_frozen_p(all)); }
static VALUE part(VALUE self, VALUE s, VALUE i) { return rb_assoc_new(rb_struct_size(s), rb_struct_aref(s, i)); }
static VALUE noinit(VALUE self, VALUE c) { return rb_struct_alloc_noinit(c); }

/* conversions */
static VALUE to_int(VALUE self, VALUE v) { return rb_to_int(v); }
static VALUE to_str(VALUE self, VALUE v) { return rb_str_to_str(v); }
static VALUE to_ary(VALUE self, VALUE v) { return rb_ary_to_ary(v); }
static VALUE check_convert(VALUE self, VALUE v) { return rb_check_convert_type(v, T_HASH, "Hash", "to_hash"); }
static VALUE to_ushort(VALUE self, VALUE v) { return INT2FIX(NUM2USHORT(v)); }
static VALUE fix2str(VALUE self, VALUE v, VALUE base) { return rb_fix2str(v, NUM2INT(base)); }
static VALUE dbl2big(VALUE self, VALUE v) { return rb_dbl2big(NUM2DBL(v)); }
static VALUE complex(VALUE self, VALUE a, VALUE b) { return rb_complex_new(a, b); }
static VALUE range(VALUE self, VALUE a, VALUE b, VALUE c) { return rb_range_new(a, b, RTEST(c)); }
static VALUE unpack(VALUE self, VALUE s, VALUE size, VALUE nails, VALUE flags)
{
  size_t n = NUM2SIZET(size);
  VALUE v = rb_integer_unpack(RSTRING_PTR(s), RSTRING_LEN(s) / n, n, NUM2SIZET(nails), NUM2INT(flags));
  return rb_ary_new_from_args(2, RB_TYPE_P(v, T_BIGNUM) ? ID2SYM(rb_intern("big")) : ID2SYM(rb_intern("small")), RB_TYPE_P(v, T_BIGNUM) ? rb_big_norm(v) : v);
}

static VALUE to_double(VALUE self, VALUE s)
{
  char *end;
  const char *p = StringValueCStr(s);
  double d = strtod(p, &end); /* ruby/util.h makes this ruby_strtod */
  return rb_assoc_new(DBL2NUM(d), LONG2NUM(end - p));
}

/* strings */
static VALUE compare(VALUE self, VALUE a, VALUE b) { return INT2FIX(rb_str_cmp(a, b)); }
static VALUE describe(VALUE self, VALUE s) { return rb_ary_new_from_args(3, rb_str_inspect(s), rb_str_length(s), ID2SYM(rb_intern_str(s))); }
static VALUE like(VALUE self, VALUE s) { return rb_str_new_with_class(s, "\xc3\xa9", 2); }
static VALUE encoding(VALUE self, VALUE v) { return rb_obj_encoding(v); }
static VALUE compatible(VALUE self, VALUE v) { rb_must_asciicompat(v); return Qtrue; }

/* arrays, hashes, sets */
static VALUE shift(VALUE self, VALUE a) { return rb_ary_shift(a); }
static VALUE unshift(VALUE self, VALUE a, VALUE v) { return rb_ary_unshift(a, v); }
static VALUE clear(VALUE self, VALUE a) { return rb_ary_clear(a); }
static VALUE reverse(VALUE self, VALUE a) { return rb_ary_reverse(a); }
static VALUE replace(VALUE self, VALUE a, VALUE b) { return rb_ary_replace(a, b); }
static VALUE resize(VALUE self, VALUE a, VALUE n) { return rb_ary_resize(a, NUM2LONG(n)); }
static VALUE cat(VALUE self, VALUE a) { VALUE more[] = {INT2FIX(1), Qnil, rb_str_new_cstr("s")}; return rb_ary_cat(a, more, 3); }
static VALUE aref(int argc, VALUE *argv, VALUE self) { return rb_ary_aref(argc - 1, argv + 1, argv[0]); }
static VALUE fetch(VALUE self, VALUE h, VALUE k) { return rb_hash_fetch(h, k); }
static VALUE hash_start(VALUE self) { return rb_hash_start(1) == rb_hash_start(1) && rb_hash_start(1) != rb_hash_start(2) ? Qtrue : Qfalse; }
static VALUE set(VALUE self)
{
  VALUE s = rb_set_new_capa(10);
  bool first = rb_set_add(s, INT2FIX(1)), second = rb_set_add(s, INT2FIX(1));
  return rb_ary_new_from_args(4, s, first ? Qtrue : Qfalse, second ? Qtrue : Qfalse, rb_set_new());
}

/* time */
static VALUE time_new(VALUE self, VALUE s, VALUE rest) { return rb_ary_new_from_args(2, rb_time_new(NUM2LONG(s), NUM2LONG(rest)), rb_time_nano_new(NUM2LONG(s), NUM2LONG(rest))); }
static VALUE time_num_new(VALUE self, VALUE v, VALUE offset) { return rb_time_num_new(v, offset); }
static VALUE time_offset(VALUE self, VALUE v) { return rb_time_utc_offset(v); }
static VALUE timeval(VALUE self, VALUE v) { struct timeval t = rb_time_timeval(v); return rb_assoc_new(LONG2NUM(t.tv_sec), LONG2NUM(t.tv_usec)); }
static VALUE interval(VALUE self, VALUE v) { struct timeval t = rb_time_interval(v); return rb_assoc_new(LONG2NUM(t.tv_sec), LONG2NUM(t.tv_usec)); }

/* the garbage collector, threads, the end of the program */
static VALUE collect(VALUE self) { rb_gc(); return rb_gc_start(); }
static VALUE disable(VALUE self) { VALUE a = rb_gc_disable(), b = rb_gc_disable(), c = rb_gc_enable(), d = rb_gc_enable(); return rb_ary_new_from_args(4, a, b, c, d); }
static VALUE mutex_new(VALUE self) { return rb_mutex_new(); }
static VALUE locks(VALUE self, VALUE m)
{
  VALUE a = rb_mutex_locked_p(m), b = rb_mutex_trylock(m), c = rb_mutex_trylock(m), d = rb_mutex_locked_p(m), e = rb_mutex_unlock(m) == m ? Qtrue : Qfalse;
  VALUE f = rb_mutex_lock(m) == m ? Qtrue : Qfalse;
  rb_mutex_unlock(m);
  return rb_ary_new_from_args(6, a, b, c, d, e, f);
}
static VALUE synchronize(VALUE self, VALUE m) { return rb_mutex_synchronize(m, rb_yield, m); }
static VALUE alone(VALUE self) { rb_thread_schedule(); return rb_thread_alone() ? Qtrue : Qfalse; }
static void ends(VALUE v) { rb_io_puts(1, &v, rb_stdout); }
static VALUE at_end(VALUE self, VALUE v) { rb_set_end_proc(ends, rb_str_plus(v, rb_str_new_cstr(" at the end"))); return Qnil; }

void Init_helpers_test(void)
{
  VALUE t = rb_define_module("HelpersTest"), c = rb_define_class_under(t, "Counter", rb_cObject);
  rb_define_alloc_func(c, counter_new);
  rb_define_singleton_method(c, "wrap", counter_wrap, 0);
  rb_define_singleton_method(c, "empty", counter_empty, 0);
  rb_define_method(c, "next", counter_next, 0);
  rb_define_method(c, "keep", counter_keep, 1);
  rb_define_method(c, "take", counter_take, 0);
  rb_define_method(c, "empty?", counter_is_empty, 0);
#define F(name, n) rb_define_singleton_method(t, #name, name, n);
  F(count_freed, 0) F(as_typed, 1) F(is_typed, 1) F(typed_new, 0) F(has_type, 1) F(untyped_get, 1) F(check_type, 1)
  F(extend, 2) F(include, 2) F(prepend, 2) F(alias, 3) F(undef, 2) F(class_new, 1) F(module_new, 0) F(class_id, 1) F(class_id_under, 2) F(module_id, 0) F(mod_name, 1)
  F(cvar_get, 2) F(cvar_set, 3) F(cv_get, 2) F(cv_set, 3) F(remove_const, 2) F(bound, 2) F(allocators, 1) F(allocate_later, 1) F(is_data, 1)
  F(clone_it, 1) F(init_copy, 2) F(any_to_s, 1) F(obj_id, 1) F(equal, 2) F(variables, 1) F(members, 1) F(part, 2) F(noinit, 1)
  F(to_int, 1) F(to_str, 1) F(to_ary, 1) F(check_convert, 1) F(to_ushort, 1) F(fix2str, 2) F(dbl2big, 1) F(complex, 2) F(range, 3) F(unpack, 4) F(to_double, 1)
  F(compare, 2) F(describe, 1) F(like, 1) F(encoding, 1) F(compatible, 1)
  F(shift, 1) F(unshift, 2) F(clear, 1) F(reverse, 1) F(replace, 2) F(resize, 2) F(cat, 1) F(aref, -1) F(fetch, 2) F(hash_start, 0) F(set, 0)
  F(time_new, 2) F(time_num_new, 2) F(time_offset, 1) F(timeval, 1) F(interval, 1)
  F(collect, 0) F(disable, 0) F(mutex_new, 0) F(locks, 1) F(synchronize, 1) F(alone, 0) F(at_end, 1)
  rb_define_singleton_method(t, "nowhere", rb_f_notimplement, 0);
}
