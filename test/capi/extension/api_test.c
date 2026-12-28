/* Calls most functions of the C API that Boule has. api_test.rb prints what comes out, which has to be the same in CRuby. */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/thread.h>
#include <ruby/util.h>
#include <string.h>

static VALUE module, counter_class;
static VALUE kept = Qnil;
static ID id_plus, id_call, id_hidden;

/* ---- numbers */

static VALUE to_long(VALUE self, VALUE v) { return LONG2NUM(NUM2LONG(v)); }
static VALUE to_ulong(VALUE self, VALUE v) { return ULONG2NUM(NUM2ULONG(v)); }
static VALUE to_int(VALUE self, VALUE v) { return INT2NUM(NUM2INT(v)); }
static VALUE to_ll(VALUE self, VALUE v) { return LL2NUM(NUM2LL(v)); }
static VALUE to_double(VALUE self, VALUE v) { return DBL2NUM(NUM2DBL(v) * 2); }
static VALUE bigs(VALUE self) { return rb_ary_new_from_args(4, rb_int2big(3), rb_uint2big(4), LONG2NUM(LONG_MIN), ULL2NUM(~0ULL)); }
static VALUE fixable(VALUE self, VALUE v) { return rb_ary_new_from_args(3, FIXNUM_P(v) ? Qtrue : Qfalse, RB_FLOAT_TYPE_P(v) ? Qtrue : Qfalse, RB_INTEGER_TYPE_P(v) ? Qtrue : Qfalse); }

/* ---- types */

static VALUE type_of(VALUE self, VALUE v) { return INT2FIX(rb_type(v)); }
static VALUE check_type(VALUE self, VALUE v, VALUE type) { Check_Type(v, FIX2INT(type)); return Qtrue; }
static VALUE class_of(VALUE self, VALUE v) { return rb_ary_new_from_args(2, rb_obj_class(v), CLASS_OF(v)); }
static VALUE kind_of(VALUE self, VALUE v, VALUE c) { return rb_obj_is_kind_of(v, c); }
static VALUE frozen(VALUE self, VALUE v) { return OBJ_FROZEN(v) ? Qtrue : Qfalse; }
static VALUE freeze(VALUE self, VALUE v) { rb_obj_freeze(v); return frozen(self, v); }
static VALUE check_frozen(VALUE self, VALUE v) { rb_check_frozen(v); return Qtrue; }

/* ---- names */

static VALUE names(VALUE self, VALUE symbol)
{
  ID id = SYM2ID(symbol);
  return rb_ary_new_from_args(5, ID2SYM(id), rb_id2str(id), rb_str_new_cstr(rb_id2name(id)), ID2SYM(rb_intern("+")), id == rb_intern2("abcdef", 3) ? Qtrue : Qfalse);
}

/* ---- strings */

static VALUE str_info(VALUE self, VALUE s)
{
  return rb_ary_new_from_args(4, LONG2NUM(RSTRING_LEN(s)), rb_str_new(RSTRING_PTR(s), RSTRING_LEN(s)), INT2FIX(RSTRING_PTR(s)[RSTRING_LEN(s)]), INT2FIX(RSTRING_END(s) - RSTRING_PTR(s)));
}
static VALUE str_upcase(VALUE self, VALUE s)
{
  rb_check_frozen(s);
  char *p = RSTRING_PTR(s);
  for (long i = 0; i < RSTRING_LEN(s); i++)
    if (p[i] >= 'a' && p[i] <= 'z')
      p[i] -= 32;
  return s;
}
static VALUE str_build(VALUE self)
{
  VALUE s = rb_str_new(0, 3);
  rb_str_cat(s, "abc", 3);
  rb_str_cat_cstr(s, "def");
  rb_str_cat(s, RSTRING_PTR(s), RSTRING_LEN(s));
  return rb_ary_new_from_args(5, s, rb_str_new_static("static", 6), rb_utf8_str_new_cstr("\xc3\xa9"), rb_utf8_str_new("ab\0c", 4), rb_str_new_lit("lit"));
}
static VALUE str_negative(VALUE self, VALUE n) { return rb_str_new("x", NUM2LONG(n)); }
static VALUE str_cat(VALUE self, VALUE s, VALUE t) { return rb_str_cat(s, RSTRING_PTR(t), RSTRING_LEN(t)); }
static VALUE str_copies(VALUE self, VALUE s)
{
  VALUE d = rb_str_dup(s), f = rb_str_new_frozen(s);
  return rb_ary_new_from_args(5, d, f, d == s ? Qtrue : Qfalse, f == s ? Qtrue : Qfalse, frozen(self, f));
}
static VALUE str_value(VALUE self, VALUE v) { StringValue(v); return v; }
static VALUE str_value_ptr(VALUE self, VALUE v) { return rb_str_new_cstr(StringValuePtr(v)); }
static VALUE str_value_cstr(VALUE self, VALUE v) { return rb_str_new_cstr(StringValueCStr(v)); }
static VALUE as_string(VALUE self, VALUE v) { return rb_ary_new_from_args(2, rb_obj_as_string(v), rb_inspect(v)); }
static VALUE format(VALUE self, VALUE v)
{
  return rb_sprintf("%d|%5d|%-5d|%05ld|%x|%lu|%c|%s|%.2s|%10.3f|%g|%%|%"PRIsVALUE"|%+"PRIsVALUE"|%.3"PRIsVALUE"|%*d|%zu|%lld", -1, 42, 42, 42L, 255, 7UL, 'c', "str", "str", 3.14159, 1e100, v, v, v, 6, 9,
    (size_t)10, -5LL);
}
static VALUE format_long(VALUE self) { return rb_sprintf("%0300d", 7); }

/* ---- encodings */

static VALUE encodings(VALUE self, VALUE s)
{
  rb_encoding *e = rb_enc_get(s);
  VALUE binary = rb_enc_associate(rb_str_dup(s), rb_ascii8bit_encoding());
  VALUE ascii = rb_enc_str_new("abc", 3, rb_usascii_encoding());
  return rb_ary_new_from_args(7, rb_str_new_cstr(rb_enc_name(e)), rb_enc_get_index(s) == rb_utf8_encindex() ? Qtrue : Qfalse, rb_enc_get_index(binary) == rb_ascii8bit_encindex() ? Qtrue : Qfalse, binary, ascii,
    rb_enc_from_index(rb_enc_to_index(e)) == e ? Qtrue : Qfalse, rb_enc_get_index(ascii) == rb_usascii_encindex() ? Qtrue : Qfalse);
}

/* ---- arrays and hashes */

static VALUE ary_build(VALUE self)
{
  VALUE values[] = {INT2FIX(1), Qnil, Qtrue}, a = rb_ary_new_from_values(3, values), b = rb_ary_new(), c = rb_ary_new_capa(10);
  rb_ary_push(b, a);
  rb_ary_push(b, ID2SYM(id_plus));
  rb_ary_store(c, 3, INT2FIX(3));
  rb_ary_store(c, -1, INT2FIX(4));
  return rb_ary_new_from_args(4, a, b, c, rb_ary_pop(b));
}
static VALUE ary_read(VALUE self, VALUE a)
{
  VALUE sum = INT2FIX(0);
  for (long i = 0; i < RARRAY_LEN(a); i++)
    sum = rb_funcall(sum, id_plus, 1, RARRAY_AREF(a, i));
  const VALUE *p = RARRAY_CONST_PTR(a);
  for (int i = 0; i < RARRAY_LENINT(a); i++)
    sum = rb_funcall(sum, id_plus, 1, p[i]);
  return rb_ary_new_from_args(6, sum, rb_ary_entry(a, -1), rb_ary_entry(a, 100), rb_ary_subseq(a, 1, 2), rb_ary_subseq(a, 100, 1), rb_ary_pop(rb_ary_new()));
}
static VALUE ary_store(VALUE self, VALUE a, VALUE i, VALUE v) { rb_ary_store(a, NUM2LONG(i), v); return a; }
static VALUE ary_push(VALUE self, VALUE a, VALUE v) { return rb_ary_push(a, v); }
static VALUE hash_build(VALUE self, VALUE key)
{
  VALUE h = rb_hash_new();
  rb_hash_aset(h, key, INT2FIX(1));
  rb_hash_aset(h, ID2SYM(rb_intern("b")), rb_hash_aref(h, key));
  return h;
}
static VALUE hash_get(VALUE self, VALUE h, VALUE k) { return rb_hash_aref(h, k); }
static VALUE hash_set(VALUE self, VALUE h, VALUE k, VALUE v) { return rb_hash_aset(h, k, v); }

/* ---- calls */

static VALUE arity0(VALUE self) { return self; }
static VALUE arity3(VALUE self, VALUE a, VALUE b, VALUE c) { return rb_ary_new_from_args(3, a, b, c); }
static VALUE arity_all(int n, VALUE *a, VALUE self) { return rb_ary_new_from_values(n, a); }
static VALUE arity_array(VALUE self, VALUE all) { return all; }
static VALUE arity15(VALUE self, VALUE a, VALUE b, VALUE c, VALUE d, VALUE e, VALUE f, VALUE g, VALUE h, VALUE i, VALUE j, VALUE k, VALUE l, VALUE m, VALUE n, VALUE o)
{
  return rb_ary_new_from_args(15, o, n, m, l, k, j, i, h, g, f, e, d, c, b, a);
}
static VALUE call(VALUE self, VALUE receiver, VALUE name, VALUE arguments) { return rb_funcallv(receiver, SYM2ID(name), RARRAY_LENINT(arguments), RARRAY_CONST_PTR(arguments)); }
static VALUE yields(VALUE self, VALUE v)
{
  if (!rb_block_given_p())
    return Qnil;
  VALUE two[] = {v, v};
  return rb_ary_new_from_args(3, rb_yield(v), rb_yield_values(2, v, INT2FIX(2)), rb_yield_values2(2, two));
}
static VALUE yield_only(VALUE self) { return rb_yield(Qnil); }
static VALUE each_block(RB_BLOCK_CALL_FUNC_ARGLIST(yielded, data))
{
  rb_ary_push(data, rb_ary_new_from_args(2, yielded, INT2FIX(argc)));
  return rb_funcall(yielded, id_plus, 1, INT2FIX(1));
}
static VALUE block_call(VALUE self, VALUE receiver, VALUE method)
{
  VALUE seen = rb_ary_new();
  VALUE result = rb_block_call(receiver, SYM2ID(method), 0, 0, each_block, seen);
  return rb_ary_new_from_args(2, seen, result);
}
static VALUE breaking_block(RB_BLOCK_CALL_FUNC_ARGLIST(yielded, data))
{
  if (yielded == data)
    rb_iter_break_value(rb_str_new_cstr("found"));
  if (NIL_P(yielded))
    rb_iter_break();
  return Qnil;
}
static VALUE block_break(VALUE self, VALUE receiver, VALUE wanted) { return rb_block_call(receiver, rb_intern("each"), 0, 0, breaking_block, wanted); }
static VALUE caught(RB_BLOCK_CALL_FUNC_ARGLIST(tag, data))
{
  if (data == Qtrue)
    rb_throw("done", INT2FIX(1));
  if (data == Qfalse)
    rb_throw_obj(tag, INT2FIX(2));
  return INT2FIX(3);
}
static VALUE catches(VALUE self) { return rb_ary_new_from_args(3, rb_catch("done", caught, Qtrue), rb_catch_obj(rb_str_new_cstr("tag"), caught, Qfalse), rb_catch("done", caught, Qnil)); }

/* ---- exceptions */

static VALUE raises(VALUE self, VALUE c, VALUE text) { rb_raise(c, "%s and %"PRIsVALUE, "text", text); }
static VALUE raise_object(VALUE self, VALUE e) { rb_exc_raise(e); }

/* ---- classes and constants */

static VALUE from_singleton(VALUE self) { return rb_str_new_cstr("singleton"); }
static VALUE define_things(VALUE self)
{
  VALUE k = rb_define_class_under(module, "Defined", rb_cObject), m = rb_define_module_under(module, "Mixin");
  rb_define_method(k, "public_one", arity0, 0);
  rb_define_private_method(k, "private_one", arity0, 0);
  rb_define_protected_method(k, "protected_one", arity0, 0);
  rb_define_singleton_method(k, "single", from_singleton, 0);
  rb_define_module_function(m, "both", from_singleton, 0);
  rb_undef_method(k, "to_s");
  rb_define_const(k, "FIRST", INT2FIX(1));
  rb_const_set(k, rb_intern("SECOND"), INT2FIX(2));
  rb_undef_alloc_func(m == Qnil ? Qnil : rb_define_class_under(module, "NoNew", rb_cObject));
  return rb_ary_new_from_args(3, k, m, rb_define_class_under(module, "Defined", rb_cObject) == k ? Qtrue : Qfalse);
}
static VALUE define_class(VALUE self, VALUE name, VALUE super) { return rb_define_class_under(module, StringValueCStr(name), super); }
static VALUE define_module(VALUE self, VALUE name) { return rb_define_module_under(module, StringValueCStr(name)); }
static VALUE constants(VALUE self, VALUE k, VALUE name)
{
  ID id = SYM2ID(name);
  return rb_ary_new_from_args(3, rb_const_defined(k, id) ? rb_const_get(k, id) : Qnil, rb_const_defined_at(k, id) ? rb_const_get_at(k, id) : Qnil, rb_const_get(k, id));
}

/* ---- instance variables */

static VALUE variables(VALUE self, VALUE o)
{
  rb_iv_set(o, "@a", INT2FIX(1));
  rb_ivar_set(o, id_hidden, INT2FIX(2));
  return rb_ary_new_from_args(3, rb_iv_get(o, "@a"), rb_ivar_get(o, id_hidden), rb_iv_get(o, "@none"));
}

static VALUE variables_defined(VALUE self, VALUE o)
{
  return rb_ary_new_from_args(3, rb_ivar_defined(o, rb_intern("@a")), rb_ivar_defined(o, id_hidden), rb_ivar_defined(o, rb_intern("@none")));
}
static VALUE apply(VALUE self, VALUE receiver, VALUE name, VALUE arguments) { return rb_apply(receiver, SYM2ID(name), arguments); }
static VALUE str_plus(VALUE self, VALUE a, VALUE b) { return rb_str_plus(a, b); }
static VALUE str_ascii_only(VALUE self, VALUE s) { return INT2FIX(rb_enc_str_asciionly_p(s)); }

/* ---- structs of C */

typedef struct { long count; VALUE object; char *text; } counter;
static long counters;

static void counter_mark(void *p)
{
  rb_gc_mark(((counter *)p)->object);
  rb_gc_mark_maybe((VALUE)p + 8);
}
static void counter_free(void *p)
{
  counters--;
  xfree(((counter *)p)->text);
  xfree(p);
}
static size_t counter_size(const void *p) { return sizeof(counter) + ((const counter *)p)->count * 1000; }
static const rb_data_type_t parent_type = {"parent", {counter_mark, counter_free, counter_size}, 0, 0, 0};
static const rb_data_type_t counter_type = {"counter", {counter_mark, counter_free, counter_size}, &parent_type, 0, RUBY_TYPED_FREE_IMMEDIATELY};
static const rb_data_type_t other_type = {"other", {0, RUBY_DEFAULT_FREE, 0}, 0, 0, 0};

static VALUE counter_new(VALUE c)
{
  counter *p;
  VALUE v = TypedData_Make_Struct(c, counter, &counter_type, p);
  p->object = Qnil;
  p->text = ruby_strdup("text");
  counters++;
  return v;
}
static counter *get(VALUE v)
{
  counter *p;
  TypedData_Get_Struct(v, counter, &counter_type, p);
  return p;
}
static VALUE counter_add(VALUE self) { return LONG2NUM(++get(self)->count); }
static VALUE counter_set(VALUE self, VALUE v) { return RB_OBJ_WRITE(self, &get(self)->object, v); }
static VALUE counter_get(VALUE self) { return get(self)->object; }
static VALUE counter_copy(VALUE self, VALUE from) { get(self)->count = get(from)->count; get(self)->object = get(from)->object; return self; }
static VALUE as_parent(VALUE self, VALUE v) { return LONG2NUM(((counter *)rb_check_typeddata(v, &parent_type))->count); }
static VALUE as_other(VALUE self, VALUE v) { rb_check_typeddata(v, &other_type); return Qnil; }
static VALUE is_counter(VALUE self, VALUE v) { return rb_typeddata_is_kind_of(v, &counter_type) ? Qtrue : Qfalse; }
static VALUE other_new(VALUE self) { int *p; return TypedData_Make_Struct(rb_cObject, int, &other_type, p); }
static VALUE counter_count(VALUE self) { return LONG2NUM(counters); }

/* ---- memory */

static VALUE memory(VALUE self)
{
  long *p = ALLOC_N(long, 4), sum = 0;
  for (int i = 0; i < 4; i++)
    p[i] = i;
  REALLOC_N(p, long, 1000);
  for (int i = 0; i < 4; i++)
    sum += p[i];
  xfree(p);
  p = ZALLOC_N(long, 100);
  for (int i = 0; i < 100; i++)
    sum += p[i];
  p = xrealloc(p, 8);
  xfree(p);
  VALUE holder;
  p = ALLOCV_N(long, holder, 5000);
  p[4999] = 1;
  sum += p[4999];
  ALLOCV_END(holder);
  return LONG2NUM(sum);
}
static VALUE memory_overflow(VALUE self) { return LONG2NUM((long)xmalloc2(SIZE_MAX / 4, 8)); }

static VALUE keep(VALUE self, VALUE v) { VALUE old = kept; kept = v; return old; }

/* ---- the GVL */

static VALUE with_gvl_result;
static void *inside(void *p) { with_gvl_result = rb_funcall(*(VALUE *)p, id_call, 0); return 0; }
static void *outside(void *p) { rb_thread_call_with_gvl(inside, p); return p; }
static VALUE without_gvl(VALUE self, VALUE proc)
{
  void *p = rb_thread_call_without_gvl(outside, &proc, RUBY_UBF_IO, 0);
  return rb_ary_new_from_args(2, p == &proc ? Qtrue : Qfalse, with_gvl_result);
}

/* ---- blocks of C inside others, and what Ruby code changes while C runs */

static VALUE each_i(RB_BLOCK_CALL_FUNC_ARGLIST(i, data)) { return rb_yield(rb_ary_new_from_args(1, i)); }
static VALUE each_wrapped(VALUE self, VALUE a) { return rb_block_call(a, rb_intern("each"), 0, 0, each_i, Qnil); }
static VALUE given_i(RB_BLOCK_CALL_FUNC_ARGLIST(i, data)) { return rb_ary_push(data, rb_block_given_p() ? Qtrue : Qfalse); }
static VALUE given_in_block(VALUE self, VALUE a) { VALUE r = rb_ary_new(); rb_block_call(a, rb_intern("each"), 0, 0, given_i, r); return r; }
static VALUE stop_i(RB_BLOCK_CALL_FUNC_ARGLIST(i, data)) { rb_ary_push(data, i); rb_iter_break_value(ID2SYM(rb_intern("stopped"))); return Qnil; }
static VALUE outer_break(VALUE self, VALUE o)
{
  VALUE r = rb_ary_new(), v = rb_block_call(o, rb_intern("each"), 0, 0, stop_i, r);
  return rb_ary_new_from_args(2, r, v);
}
static VALUE pass_i(RB_BLOCK_CALL_FUNC_ARGLIST(i, data)) { return rb_funcall(data, id_call, 1, i); }
static VALUE inner_each(VALUE self, VALUE a, VALUE proc) { rb_block_call(a, rb_intern("each"), 0, 0, pass_i, proc); return ID2SYM(rb_intern("inner_done")); }
static VALUE exception_new(VALUE self, VALUE c) { return rb_exc_new_str(c, rb_str_new_cstr("m")); }

static VALUE frozen_after(VALUE self, VALUE s)
{
  int before = OBJ_FROZEN(s) != 0;
  rb_funcall(s, rb_intern("freeze"), 0);
  return rb_ary_new_from_args(2, before ? Qtrue : Qfalse, OBJ_FROZEN(s) ? Qtrue : Qfalse);
}
static VALUE encoding_after(VALUE self, VALUE s)
{
  int before = ENCODING_GET(s);
  rb_funcall(s, rb_intern("force_encoding"), 1, rb_str_new_cstr("BINARY"));
  return rb_ary_new_from_args(2, before == rb_utf8_encindex() ? Qtrue : Qfalse, ENCODING_GET(s) == rb_ascii8bit_encindex() ? Qtrue : Qfalse);
}
static VALUE class_after(VALUE self, VALUE s)
{
  VALUE before = CLASS_OF(s);
  rb_funcall(s, rb_intern("instance_eval"), 1, rb_str_new_cstr("def q = 1"));
  return before == CLASS_OF(s) ? Qtrue : Qfalse;
}
static VALUE yield_freezes(VALUE self, VALUE s) { rb_yield(s); return OBJ_FROZEN(s) ? Qtrue : Qfalse; }

static VALUE downcase(VALUE self, VALUE s)
{
  rb_str_modify(s);
  char *p = RSTRING_PTR(s);
  for (long i = 0; i < RSTRING_LEN(s); i++)
    if (p[i] >= 'A' && p[i] <= 'Z')
      p[i] += 32;
  return s;
}
static VALUE widths(VALUE self, VALUE v)
{
  return rb_sprintf("[%10"PRIsVALUE"|%-10"PRIsVALUE"|%.1"PRIsVALUE"|%-6.3"PRIsVALUE"|%*"PRIsVALUE"|%*"PRIsVALUE"]", v, v, v, v, 8, v, -8, v);
}
static VALUE char_lengths(VALUE self, VALUE s) { rb_encoding *e = rb_enc_get(s); return rb_ary_new_from_args(2, INT2FIX(rb_enc_mbminlen(e)), INT2FIX(rb_enc_mbmaxlen(e))); }
static VALUE symbol(VALUE self, VALUE v) { return ID2SYM(SYM2ID(v)); }
static VALUE standard(VALUE self) { return rb_ary_new_from_args(3, rb_stdin, rb_stdout, rb_stderr); }

/* asks for all elements for each of them, as old code does */
static VALUE ary_sum(VALUE self, VALUE a)
{
  long sum = 0;
  for (long i = 0; i < RARRAY_LEN(a); i++)
    sum += FIX2LONG(RARRAY_CONST_PTR(a)[i]);
  return LONG2NUM(sum);
}
static VALUE ary_doubled(VALUE self, VALUE a)
{
  for (long i = 0, n = RARRAY_LEN(a); i < n; i++) {
    rb_ary_push(a, RARRAY_CONST_PTR(a)[i]);
    rb_ary_store(a, i, Qnil);
  }
  return RARRAY_CONST_PTR(a)[0] == Qnil ? a : Qfalse;
}

struct edges { long other; VALUE a, b; };
RUBY_REFERENCES(edges_list) = {RUBY_REF_EDGE(struct edges, a), RUBY_REF_EDGE(struct edges, b), RUBY_REF_END};
static const rb_data_type_t edges_type = {"edges", {RUBY_REFS_LIST_PTR(edges_list), RUBY_DEFAULT_FREE, 0}, 0, 0, RUBY_TYPED_FREE_IMMEDIATELY | RUBY_TYPED_DECL_MARKING};
static VALUE edges_new(VALUE self, VALUE v)
{
  struct edges *p;
  VALUE o = TypedData_Make_Struct(rb_cObject, struct edges, &edges_type, p);
  p->a = p->b = Qnil;
  p->other = 8;
  p->b = rb_str_dup(v);
  return o;
}
static VALUE edges_get(VALUE self, VALUE o) { struct edges *p; TypedData_Get_Struct(o, struct edges, &edges_type, p); return p->b; }

#define DEFINE(name, arity) rb_define_module_function(module, #name, name, arity)

void Init_api_test(void)
{
  rb_ext_ractor_safe(true);
  id_plus = rb_intern("+");
  id_call = rb_intern("call");
  id_hidden = rb_intern("hidden");
  rb_gc_register_address(&kept);
  rb_global_variable(&with_gvl_result);
  with_gvl_result = Qnil;
  module = rb_define_module("ApiTest");
  counter_class = rb_define_class_under(module, "Counter", rb_cObject);
  rb_define_alloc_func(counter_class, counter_new);
  rb_define_method(counter_class, "add", counter_add, 0);
  rb_define_method(counter_class, "object=", counter_set, 1);
  rb_define_method(counter_class, "object", counter_get, 0);
  rb_define_method(counter_class, "initialize_copy", counter_copy, 1);
  rb_define_global_function("api_test_global", from_singleton, 0);
  rb_gc_register_mark_object(rb_str_new_cstr("kept for ever"));
  DEFINE(to_long, 1); DEFINE(to_ulong, 1); DEFINE(to_int, 1); DEFINE(to_ll, 1); DEFINE(to_double, 1); DEFINE(bigs, 0); DEFINE(fixable, 1);
  DEFINE(type_of, 1); DEFINE(check_type, 2); DEFINE(class_of, 1); DEFINE(kind_of, 2); DEFINE(frozen, 1); DEFINE(check_frozen, 1);
  rb_define_module_function(module, "freeze_it", freeze, 1);
  DEFINE(names, 1);
  DEFINE(str_info, 1); DEFINE(str_upcase, 1); DEFINE(str_build, 0); DEFINE(str_negative, 1); DEFINE(str_cat, 2); DEFINE(str_copies, 1);
  DEFINE(str_value, 1); DEFINE(str_value_ptr, 1); DEFINE(str_value_cstr, 1); DEFINE(as_string, 1); DEFINE(format, 1); DEFINE(format_long, 0);
  DEFINE(encodings, 1);
  DEFINE(ary_build, 0); DEFINE(ary_read, 1); DEFINE(ary_store, 3); DEFINE(ary_push, 2); DEFINE(hash_build, 1); DEFINE(hash_get, 2); DEFINE(hash_set, 3);
  DEFINE(arity0, 0); DEFINE(arity3, 3); DEFINE(arity_all, -1); DEFINE(arity_array, -2); DEFINE(arity15, 15);
  DEFINE(call, 3); DEFINE(yields, 1); DEFINE(yield_only, 0); DEFINE(block_call, 2); DEFINE(block_break, 2); DEFINE(catches, 0);
  DEFINE(raises, 2); DEFINE(raise_object, 1);
  DEFINE(define_things, 0); DEFINE(define_class, 2); DEFINE(define_module, 1); DEFINE(constants, 2); DEFINE(variables, 1);
  DEFINE(as_parent, 1); DEFINE(as_other, 1); DEFINE(is_counter, 1); DEFINE(other_new, 0); DEFINE(counter_count, 0);
  DEFINE(memory, 0); DEFINE(memory_overflow, 0); DEFINE(keep, 1); DEFINE(without_gvl, 1);
  DEFINE(each_wrapped, 1); DEFINE(given_in_block, 1); DEFINE(outer_break, 1); DEFINE(inner_each, 2); DEFINE(exception_new, 1);
  DEFINE(frozen_after, 1); DEFINE(encoding_after, 1); DEFINE(class_after, 1); DEFINE(yield_freezes, 1); DEFINE(downcase, 1);
  DEFINE(widths, 1); DEFINE(char_lengths, 1); DEFINE(symbol, 1); DEFINE(standard, 0); DEFINE(ary_sum, 1); DEFINE(ary_doubled, 1);
  DEFINE(variables_defined, 1); DEFINE(apply, 3); DEFINE(str_plus, 2); DEFINE(str_ascii_only, 1);
  DEFINE(edges_new, 1); DEFINE(edges_get, 1);
}
