/* Exceptions, blocks, collections, conversions and structs in C, as msgpack, rbs and json use them. calls_test.rb prints what comes out. */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/util.h>
#include <ruby/vm.h>
#include <string.h>

static VALUE module, log_list;

static VALUE note(const char *text) { return rb_ary_push(log_list, rb_str_new_cstr(text)); }
static VALUE taken(void) { VALUE l = log_list; log_list = rb_ary_new(); return l; }
static VALUE call_it(VALUE v) { return rb_funcall(v, rb_intern("call"), 0); }

/* ---- exceptions. The loops are here because a jump that leaves something behind only shows after many */

static VALUE noted(VALUE v) { rb_ary_push(log_list, v); return Qnil; }
static VALUE ensures(VALUE self, VALUE f) { return rb_ensure(call_it, f, noted, rb_str_new_cstr("after")); }
static VALUE handler(VALUE more, VALUE e) { return rb_ary_new_from_args(4, more, rb_obj_class(e), rb_funcall(e, rb_intern("message"), 0), rb_errinfo() == e ? Qtrue : Qfalse); }
static VALUE rescues(VALUE self, VALUE f) { return rb_rescue(call_it, f, handler, ID2SYM(rb_intern("more"))); }
static VALUE rescues2(VALUE self, VALUE f) { return rb_rescue2(call_it, f, handler, Qtrue, rb_eKeyError, rb_eIOError, (VALUE)0); }
static VALUE rescues_none(VALUE self, VALUE f) { return rb_rescue2(call_it, f, 0, 0, rb_eArgError, (VALUE)0); }
static VALUE raise_again(VALUE more, VALUE e) { rb_raise(rb_eTypeError, "second"); }
static VALUE rescue_raises(VALUE self, VALUE f) { return rb_rescue(call_it, f, raise_again, 0); }

static VALUE protects(VALUE self, VALUE f)
{
  int state = 0;
  VALUE v = rb_protect(call_it, f, &state);
  if (!state) return rb_ary_new_from_args(2, v, rb_errinfo());
  VALUE e = RB_TYPE_P(rb_errinfo(), T_OBJECT) ? rb_errinfo() : Qnil; /* that of a break or throw is no object */
  rb_set_errinfo(Qnil);
  return rb_ary_new_from_args(3, INT2FIX(state != 0), e, rb_errinfo());
}
static VALUE passes_on(VALUE self, VALUE f)
{
  int state = 0;
  VALUE v = rb_protect(call_it, f, &state);
  note("cleaned");
  if (state) rb_jump_tag(state);
  return v;
}
static VALUE protects_null(VALUE self, VALUE f) { VALUE v = rb_protect(call_it, f, 0); rb_set_errinfo(Qnil); return v; }
static VALUE set_errinfo(VALUE self, VALUE v) { rb_set_errinfo(v); return Qtrue; }
static VALUE logged(VALUE self) { return taken(); }

static VALUE raise_in(VALUE v) { char big[20000]; memset(big, 1, sizeof big); rb_raise(rb_eArgError, "%d", big[FIX2INT(v)]); }
static VALUE nothing(VALUE v, VALUE e) { return INT2FIX(1); }
static VALUE one(VALUE v) { return INT2FIX(1); }
static VALUE many(VALUE self, VALUE n)
{
  long sum = 0;
  for (int i = 0; i < FIX2INT(n); i++) {
    char big[20000];
    int state;
    big[i % 20000] = 1;
    sum += FIX2LONG(rb_rescue(raise_in, INT2FIX(i % 20000), nothing, 0));
    rb_protect(raise_in, INT2FIX(1), &state);
    rb_set_errinfo(Qnil);
    sum += FIX2LONG(rb_ensure(one, 0, one, 0)) + big[i % 20000];
  }
  return LONG2NUM(sum);
}

static VALUE raise_exc(VALUE self, VALUE c, VALUE message) { rb_exc_raise(rb_exc_new_str(c, message)); }
static VALUE raise_new(VALUE self) { rb_exc_raise(rb_exc_new_cstr(rb_eRangeError, "from C")); }
static VALUE raise_part(VALUE self) { rb_exc_raise(rb_exc_new(rb_eIOError, "part of it", 4)); }
static VALUE raise_enc(VALUE self) { rb_enc_raise(rb_utf8_encoding(), rb_eArgError, "h\xc3\xa9 %d", 3); }
static VALUE arity(int argc, VALUE *argv, VALUE self) { rb_check_arity(argc, 1, 2); return INT2FIX(argc); }
static VALUE arity_open(int argc, VALUE *argv, VALUE self) { rb_check_arity(argc, 1, UNLIMITED_ARGUMENTS); return INT2FIX(argc); }
static VALUE warns(VALUE self) { rb_warn("%s %d", "always", 1); rb_warning("%s", "only with -w"); return Qnil; }

/* ---- calls */

static VALUE check_call(VALUE self, VALUE o, VALUE name)
{
  VALUE v = rb_check_funcall(o, SYM2ID(name), 0, 0);
  return v == Qundef ? ID2SYM(rb_intern("undefined")) : v;
}
static VALUE responds(VALUE self, VALUE o, VALUE name) { return rb_ary_new_from_args(2, INT2FIX(rb_respond_to(o, SYM2ID(name))), INT2FIX(rb_obj_respond_to(o, SYM2ID(name), 1) != 0)); }
static VALUE new_instance(int argc, VALUE *argv, VALUE self) { return rb_class_new_instance(argc - 1, argv + 1, argv[0]); }
static VALUE new_instance_kw(int argc, VALUE *argv, VALUE self) { return rb_class_new_instance_kw(argc - 1, argv + 1, argv[0], RB_PASS_KEYWORDS); }
static VALUE this_func(VALUE self) { return ID2SYM(rb_frame_this_func()); }
static VALUE requires(VALUE self) { rb_require("set"); return rb_const_get(rb_cObject, rb_intern("Set")); }
static VALUE proc_body(RB_BLOCK_CALL_FUNC_ARGLIST(first, data)) { return rb_ary_new_from_args(4, first, data, INT2FIX(argc), rb_ary_new_from_values(argc, argv)); }
static VALUE proc_new(VALUE self, VALUE data) { return rb_proc_new(proc_body, data); }
static VALUE proc_call(VALUE self, VALUE p, VALUE a) { return rb_ary_new_from_args(3, rb_obj_is_proc(p), rb_proc_call(p, a), rb_proc_call_with_block(p, (int)RARRAY_LEN(a), RARRAY_CONST_PTR(a), Qnil)); }
static VALUE block_proc(VALUE self) { return rb_block_proc(); }
static VALUE yields_values(VALUE self) { return rb_ary_new_from_args(3, rb_yield(INT2FIX(1)), rb_yield_values(2, INT2FIX(1), INT2FIX(2)), rb_yield_splat(rb_ary_new_from_args(2, INT2FIX(3), INT2FIX(4)))); }

static VALUE stop_at(RB_BLOCK_CALL_FUNC_ARGLIST(v, data)) { if (v == data) rb_iter_break_value(rb_str_new_cstr("stopped")); return Qnil; }
static VALUE stops(VALUE self, VALUE list, VALUE at) { return rb_block_call(list, rb_intern("each"), 0, 0, stop_at, at); }

static VALUE enum_size(VALUE o, VALUE args, VALUE e) { return rb_ary_new_from_args(2, INT2FIX(42), args); }
static VALUE sized(int argc, VALUE *argv, VALUE self) { RETURN_SIZED_ENUMERATOR(self, argc, argv, enum_size); return rb_yield(INT2FIX(argc)); }
static VALUE unsized(VALUE self) { RETURN_ENUMERATOR(self, 0, 0); return rb_yield(INT2FIX(5)); }

/* ---- hashes */

static int copy_entry(VALUE k, VALUE v, VALUE to) { rb_ary_push(to, rb_ary_new_from_args(2, k, v)); return ST_CONTINUE; }
static int stop_second(VALUE k, VALUE v, VALUE to) { copy_entry(k, v, to); return RARRAY_LEN(to) == 2 ? ST_STOP : ST_CONTINUE; }
static int delete_odd(VALUE k, VALUE v, VALUE to) { return FIXNUM_P(v) && FIX2LONG(v) & 1 ? ST_DELETE : ST_CONTINUE; }
static int raise_entry(VALUE k, VALUE v, VALUE to) { rb_raise(rb_eArgError, "in entry"); }
static int same_keys(VALUE k, VALUE v, VALUE to) { rb_ary_push(to, k == ID2SYM(rb_intern("a")) ? Qtrue : Qfalse); return ST_CONTINUE; }
static VALUE foreach(VALUE self, VALUE h, VALUE how)
{
  int (*all[])(VALUE, VALUE, VALUE) = {copy_entry, stop_second, delete_odd, raise_entry, same_keys};
  VALUE a = rb_ary_new();
  rb_hash_foreach(h, all[FIX2INT(how)], a);
  return rb_ary_new_from_args(2, a, h);
}
static VALUE hash_all(VALUE self, VALUE h, VALUE k)
{
  VALUE all = rb_ary_new(), copy = rb_hash_dup(h);
  rb_ary_push(all, rb_hash_size(h));
  rb_ary_push(all, SIZET2NUM(rb_hash_size_num(h)));
  rb_ary_push(all, rb_hash_lookup(h, k));
  rb_ary_push(all, rb_hash_lookup2(h, k, INT2FIX(7)));
  rb_ary_push(all, rb_hash_delete(copy, k));
  rb_ary_push(all, rb_hash_dup(copy));
  rb_ary_push(all, rb_hash_clear(copy));
  VALUE more[] = {INT2FIX(1), INT2FIX(2), INT2FIX(3), INT2FIX(4), INT2FIX(1), INT2FIX(5)};
  VALUE bulk = rb_hash_new_capa(3);
  rb_hash_bulk_insert(6, more, bulk);
  rb_ary_push(all, rb_hash_freeze(bulk));
  rb_ary_push(all, OBJ_FROZEN(bulk) ? Qtrue : Qfalse);
  return all;
}

/* ---- strings */

static VALUE str_all(VALUE self, VALUE s)
{
  VALUE all = rb_ary_new(), b = rb_str_buf_new(10);
  rb_str_buf_cat(b, "abc", 3);
  rb_str_buf_append(b, s);
  rb_ary_push(all, rb_str_dup(b));
  rb_str_modify_expand(b, 100);
  memcpy(RSTRING_PTR(b) + RSTRING_LEN(b), "xyz", 3);
  rb_str_set_len(b, RSTRING_LEN(b) + 3);
  rb_ary_push(all, rb_str_dup(b));
  rb_ary_push(all, rb_str_resize(rb_str_dup(b), 2));
  rb_ary_push(all, rb_str_substr(b, 1, 3));
  rb_ary_push(all, rb_str_substr(b, 100, 3));
  rb_ary_push(all, rb_str_append(rb_str_dup(b), s));
  rb_ary_push(all, rb_str_concat(rb_str_dup(b), INT2FIX(65)));
  rb_ary_push(all, rb_str_replace(rb_str_new_cstr("old"), s));
  rb_ary_push(all, rb_str_new_shared(s));
  rb_ary_push(all, rb_str_intern(s));
  rb_ary_push(all, rb_str_freeze(rb_str_dup(s)));
  rb_ary_push(all, rb_obj_frozen_p(rb_str_to_interned_str(s)));
  rb_ary_push(all, rb_ary_join(rb_ary_new_from_args(2, s, INT2FIX(5)), rb_str_new_cstr("-")));
  rb_ary_push(all, INT2FIX(rb_enc_str_coderange(s) == ENC_CODERANGE_7BIT ? 7 : rb_enc_str_coderange(s) == ENC_CODERANGE_VALID ? 8 : 0));
  return all;
}
static VALUE interned(VALUE self)
{
  rb_encoding *u = rb_utf8_encoding();
  return rb_ary_new_from_args(6, rb_interned_str("a", 1), rb_interned_str_cstr("b"), rb_enc_interned_str("c\xc3\xa9", 3, u), rb_enc_interned_str_cstr("d", u),
    ID2SYM(rb_intern3("e\xc3\xa9", 3, u)), OBJ_FROZEN(rb_interned_str("x", 1)) ? Qtrue : Qfalse);
}
static VALUE interned_bytes(VALUE self, VALUE v)
{
  const char *p = StringValueCStr(v);
  long n = RSTRING_LEN(v);
  return rb_ary_new_from_args(4, rb_interned_str(p, n), rb_interned_str_cstr(p), rb_enc_interned_str(p, n, 0), rb_enc_interned_str_cstr(p, 0));
}
static VALUE lengths(VALUE self, VALUE s) { const char *p = RSTRING_PTR(s); return LONG2NUM(rb_enc_strlen(p, p + RSTRING_LEN(s), rb_enc_get(s))); }
static VALUE formats(VALUE self, VALUE o)
{
  return rb_ary_new_from_args(4, rb_sprintf("%"PRIsVALUE"|%+"PRIsVALUE"|%5d|%-4s|%.3f|%lx|%c", o, o, 42, "ab", 1.5, 255L, 'z'), rb_enc_sprintf(rb_utf8_encoding(), "%s", "\xc3\xa9"),
    rb_str_catf(rb_str_new_cstr("a"), "%d", 5), rb_sprintf("%.2s%%", "abc"));
}
static VALUE encode(VALUE self, VALUE s, VALUE to, VALUE flags) { return rb_str_encode(s, to, FIX2INT(flags), Qnil); }
static VALUE enc_index(VALUE self, VALUE s, VALUE e)
{
  int i = rb_to_encoding_index(e);
  rb_enc_associate_index(s, i);
  rb_encoding *n = rb_enc_find("nowhere");
  return rb_ary_new_from_args(4, s, rb_enc_from_encoding(rb_enc_get(s)), INT2FIX(rb_enc_find_index("UTF-8") == rb_utf8_encindex()), rb_enc_from_encoding(n));
}
static VALUE numbers(VALUE self, VALUE s, VALUE base, VALUE bad)
{
  return rb_ary_new_from_args(4, rb_str_to_inum(s, FIX2INT(base), RTEST(bad)), rb_cstr_to_inum(StringValueCStr(s), FIX2INT(base), RTEST(bad)), rb_str2inum(s, FIX2INT(base)), rb_cstr2inum(StringValueCStr(s), FIX2INT(base)));
}
static VALUE floats(VALUE self, VALUE s, VALUE bad) { return rb_ary_new_from_args(2, DBL2NUM(rb_str_to_dbl(s, RTEST(bad))), DBL2NUM(rb_cstr_to_dbl(StringValueCStr(s), 0))); }
static VALUE big(VALUE self, VALUE v) { return rb_ary_new_from_args(4, INT2FIX(rb_big_sign(v)), SIZET2NUM(rb_absint_size(v, 0)), RBIGNUM_POSITIVE_P(v) ? Qtrue : Qfalse, rb_big2str(v, 16)); }
static VALUE big_ll(VALUE self, VALUE v) { return LL2NUM(rb_big2ll(v)); }
static VALUE big_ull(VALUE self, VALUE v) { return ULL2NUM(rb_big2ull(v)); }

/* ---- types and classes */

static VALUE checked(VALUE self, VALUE v) { return rb_ary_new_from_args(3, rb_check_string_type(v), rb_check_array_type(v), rb_check_hash_type(v)); }
static VALUE converts(VALUE self, VALUE v) { return rb_convert_type(v, T_STRING, "String", "to_str"); }
static VALUE class_names(VALUE self, VALUE c)
{
  VALUE o = rb_obj_alloc(c);
  return rb_ary_new_from_args(5, rb_str_new_cstr(rb_class2name(c)), rb_str_new_cstr(rb_obj_classname(o)), rb_class_name(c), rb_class_path(c), rb_class_inherited_p(c, rb_cObject));
}
static VALUE from_path(VALUE self, VALUE s) { return rb_ary_new_from_args(2, rb_path2class(StringValueCStr(s)), rb_path_to_class(s)); }
static VALUE aliased(VALUE self, VALUE c, VALUE m) { rb_define_alias(c, "other_name", "to_s"); rb_include_module(c, m); return c; }
static VALUE single(VALUE self, VALUE v) { return rb_singleton_class(v); }
static VALUE self_frozen(VALUE self, VALUE v) { call_it(v); return rb_ary_new_from_args(2, OBJ_FROZEN(self) ? Qtrue : Qfalse, rb_obj_frozen_p(self)); }
static VALUE same_symbol(VALUE self, VALUE s) { return rb_ary_new_from_args(4, s == ID2SYM(rb_intern("ab")) ? Qtrue : Qfalse, STATIC_SYM_P(s) ? Qtrue : Qfalse, rb_sym2str(s), rb_to_symbol(rb_sym2str(s)) == s ? Qtrue : Qfalse); }
static VALUE nan_same(VALUE self, VALUE f) { return f == rb_funcall(f, rb_intern("itself"), 0) ? Qtrue : Qfalse; }
static VALUE writes(VALUE self, VALUE io, VALUE s) { VALUE n = rb_io_write(io, s); rb_io_flush(io); return n; }

/* ---- structs */

static VALUE structs(VALUE self)
{
  VALUE s = rb_struct_define_under(module, "Pair", "left", "right", NULL), kept = rb_struct_define(NULL, "x", NULL);
  VALUE p = rb_struct_new(s, INT2FIX(1), INT2FIX(2)), q = rb_struct_alloc(s, rb_ary_new_from_args(1, INT2FIX(8)));
  rb_struct_aset(p, INT2FIX(0), INT2FIX(3));
  return rb_ary_new_from_args(8, p, q, rb_struct_aref(p, ID2SYM(rb_intern("right"))), RSTRUCT_GET(p, 0), rb_struct_getmember(p, rb_intern("left")), rb_struct_size(p), rb_ary_dup(rb_struct_members(p)), rb_struct_new(kept, Qtrue));
}

/* ---- memory */

static VALUE memory(VALUE self, VALUE n)
{
  VALUE keep, sum = INT2FIX(0);
  VALUE *list = ALLOCV_N(VALUE, keep, FIX2INT(n));
  for (int i = 0; i < FIX2INT(n); i++) list[i] = rb_sprintf("%d", i);
  for (int i = 0; i < FIX2INT(n); i += 1000) sum = rb_funcall(sum, rb_intern("+"), 1, rb_str_to_inum(list[i], 10, 1));
  ALLOCV_END(keep);
  return sum;
}
static void bye(ruby_vm_t *vm) { printf("at the end\n"); }
static VALUE at_exit_too(VALUE self) { ruby_vm_at_exit(bye); return Qnil; }

/* ---- functions that are used as if they had other arguments or another result */

static void add_one(VALUE list) { rb_ary_push(list, INT2FIX(1)); }
static VALUE constant(void) { return INT2FIX(10); }
static VALUE only_data(VALUE data) { return rb_ary_new_from_args(1, data); }
static void count_entry(VALUE key, VALUE value, VALUE list) { rb_ary_push(list, key); }
static int first_only(VALUE key) { rb_ary_push(log_list, key); return ST_STOP; }
static VALUE element(VALUE v) { rb_ary_push(log_list, v); return v; }
static VALUE each_of(VALUE v) { return rb_funcall(v, rb_intern("each"), 0); }
static VALUE cast_ensure(VALUE self, VALUE body, VALUE list)
{
  void *p = ruby_xmalloc(10);
  rb_ensure(call_it, body, (VALUE (*)(VALUE))ruby_xfree, (VALUE)p);
  return rb_ensure(call_it, body, (VALUE (*)(VALUE))add_one, list);
}
static VALUE cast_rescue(VALUE self, VALUE body)
{
  return rb_ary_new_from_args(2, rb_rescue(call_it, body, (VALUE (*)(VALUE, VALUE))constant, 0), rb_rescue(call_it, body, (VALUE (*)(VALUE, VALUE))only_data, INT2FIX(3)));
}
static VALUE cast_protect(VALUE self, VALUE error)
{
  int state;
  VALUE v = rb_protect((VALUE (*)(VALUE))constant, 0, &state);
  rb_protect((VALUE (*)(VALUE))rb_exc_raise, error, &state);
  VALUE seen = rb_errinfo();
  rb_set_errinfo(Qnil);
  return rb_ary_new_from_args(4, v, INT2FIX(state), seen, rb_errinfo());
}
static VALUE cast_foreach(VALUE self, VALUE hash)
{
  rb_hash_foreach(hash, (int (*)(VALUE, VALUE, VALUE))first_only, 0);
  return hash;
}
static VALUE cast_block(VALUE self, VALUE v) { return rb_block_call(v, rb_intern("each"), 0, 0, (rb_block_call_func_t)element, 0); }

/* ---- $! */

static VALUE errinfo(VALUE self) { return rb_errinfo(); }
static VALUE reraises(VALUE self, VALUE body)
{
  int state;
  rb_protect(call_it, body, &state);
  VALUE e = rb_errinfo();
  rb_set_errinfo(Qnil);
  if (state) rb_exc_raise(e);
  return Qnil;
}
static VALUE errinfo_inside(VALUE self, VALUE body, VALUE after)
{
  int state;
  rb_protect(call_it, body, &state);
  VALUE all = rb_ary_new_from_args(2, rb_errinfo(), call_it(after));
  rb_set_errinfo(Qnil);
  return all;
}

static VALUE call_more(VALUE more, VALUE error) { return call_it(more); }
static VALUE rescue_first(VALUE both) { return rb_rescue(call_it, rb_ary_entry(both, 0), call_more, rb_ary_entry(both, 1)); }
static VALUE ensure_first(VALUE both) { return rb_ensure(call_it, rb_ary_entry(both, 0), call_it, rb_ary_entry(both, 1)); }
static VALUE current(VALUE more, VALUE error) { return rb_errinfo(); }
/* what handles the first error raises another one */
static VALUE second_error(VALUE self, VALUE first, VALUE second)
{
  VALUE both = rb_ary_new_from_args(2, first, second), a = rb_rescue(rescue_first, both, current, 0), none = rb_errinfo(), b = rb_rescue(ensure_first, both, current, 0);
  return rb_ary_new_from_args(4, a, none, b, rb_errinfo());
}

/* ---- a String that other threads use as well */

static VALUE changes_string(VALUE self, VALUE s, VALUE times)
{
  for (int i = 0; i < FIX2INT(times); i++) {
    int n = 1 + i % 100;
    rb_str_modify_expand(s, n);
    long length = RSTRING_LEN(s);
    memset(RSTRING_PTR(s) + length, 'c', n);
    rb_str_set_len(s, length + n);
    if (i % 7 == 0) rb_str_resize(s, RSTRING_LEN(s) / 2);
    if (i % 11 == 0) rb_str_cat(s, "cc", 2);
  }
  return s;
}

/* the zero after the bytes stays there while C reads */
static VALUE reads_string(VALUE self, VALUE s, VALUE times)
{
  long wrong = 0;
  for (int i = 0; i < FIX2INT(times); i++) {
    long length = RSTRING_LEN(s);
    const char *p = RSTRING_PTR(s);
    for (int j = 0; j < 20; j++) wrong += (long)strlen(p) != length;
  }
  return LONG2NUM(wrong);
}

/* so little each time that it takes far too long if all is copied for each */
static VALUE appends(VALUE self, VALUE s, VALUE times)
{
  for (int i = 0; i < FIX2INT(times); i++) {
    rb_str_cat(s, "a", 1);
    if (RSTRING_PTR(s)[i] != 'a') return Qnil;
    long length = RSTRING_LEN(s);
    rb_str_modify_expand(s, 1);
    RSTRING_PTR(s)[length] = 'b';
    rb_str_set_len(s, length + 1);
    i++;
  }
  return LONG2NUM(RSTRING_LEN(s));
}

/* ---- the smaller ones */

static VALUE prefixes(VALUE self, VALUE s, VALUE base) { return rb_ary_new_from_args(3, rb_str_to_inum(s, FIX2INT(base), 0), rb_cstr_to_inum(StringValueCStr(s), FIX2INT(base), 0), rb_cstr2inum(StringValueCStr(s), FIX2INT(base))); }
static VALUE pointers(VALUE self) { return rb_sprintf("%p|%20p|%-20p|", (void *)0, (void *)0x12ab, (void *)1); }
static VALUE splat(VALUE self, VALUE v) { return rb_yield_splat(v); }
static VALUE member(VALUE self, VALUE o) { return rb_struct_getmember(o, rb_intern("nothing")); }
static VALUE includes(VALUE self, VALUE c, VALUE m) { rb_include_module(c, m); return Qnil; }

/* a C function for every other call */
static VALUE through_c(VALUE self, VALUE n) { return rb_funcall(self, rb_intern("through_ruby"), 1, n); }

#define DEFINE(name, arity) rb_define_module_function(module, #name, name, arity)

void Init_calls_test(void)
{
  rb_gc_register_address(&log_list);
  log_list = rb_ary_new();
  module = rb_define_module("CallsTest");
  VALUE frozen = rb_define_class_under(module, "Freezes", rb_cObject);
  rb_define_method(frozen, "frozen_after", self_frozen, 1);
  rb_define_method(module, "name_in_c", this_func, 0);
  DEFINE(ensures, 1); DEFINE(rescues, 1); DEFINE(rescues2, 1); DEFINE(rescues_none, 1); DEFINE(rescue_raises, 1); DEFINE(protects, 1); DEFINE(passes_on, 1);
  DEFINE(protects_null, 1); DEFINE(set_errinfo, 1); DEFINE(logged, 0); DEFINE(many, 1); DEFINE(raise_exc, 2); DEFINE(raise_new, 0); DEFINE(raise_enc, 0); DEFINE(raise_part, 0);
  DEFINE(changes_string, 2); DEFINE(reads_string, 2); DEFINE(appends, 2);
  DEFINE(arity, -1); DEFINE(arity_open, -1); DEFINE(warns, 0);
  DEFINE(check_call, 2); DEFINE(responds, 2); DEFINE(new_instance, -1); DEFINE(new_instance_kw, -1); DEFINE(this_func, 0); DEFINE(requires, 0);
  DEFINE(proc_new, 1); DEFINE(proc_call, 2); DEFINE(block_proc, 0); DEFINE(yields_values, 0); DEFINE(stops, 2); DEFINE(sized, -1); DEFINE(unsized, 0);
  DEFINE(foreach, 2); DEFINE(hash_all, 2);
  DEFINE(str_all, 1); DEFINE(interned, 0); DEFINE(interned_bytes, 1); DEFINE(formats, 1); DEFINE(lengths, 1); DEFINE(encode, 3); DEFINE(enc_index, 2); DEFINE(numbers, 3); DEFINE(floats, 2);
  DEFINE(big, 1); DEFINE(big_ll, 1); DEFINE(big_ull, 1);
  DEFINE(checked, 1); DEFINE(converts, 1); DEFINE(class_names, 1); DEFINE(from_path, 1); DEFINE(aliased, 2); DEFINE(single, 1); DEFINE(same_symbol, 1);
  DEFINE(nan_same, 1); DEFINE(writes, 2); DEFINE(structs, 0); DEFINE(memory, 1); DEFINE(at_exit_too, 0);
  DEFINE(cast_ensure, 2); DEFINE(cast_rescue, 1); DEFINE(cast_protect, 1); DEFINE(cast_foreach, 1); DEFINE(cast_block, 1);
  rb_define_module_function(module, "constant", (VALUE (*)(VALUE))constant, 0);
  DEFINE(errinfo, 0); DEFINE(reraises, 1); DEFINE(errinfo_inside, 2); DEFINE(second_error, 2);
  DEFINE(prefixes, 2); DEFINE(pointers, 0); DEFINE(splat, 1); DEFINE(member, 1); DEFINE(includes, 2); DEFINE(through_c, 1);
}
