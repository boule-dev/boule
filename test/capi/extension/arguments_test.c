/* Arguments, super, hash tables of C, encodings and conversions: what nokogiri needs in addition to calls_test.c. arguments_test.rb calls it */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/st.h>
#include <stdio.h>

static VALUE module;

/* ---- arguments */

/* the results of rb_scan_args, and how many arguments it took */
static VALUE scan(int argc, VALUE *argv, VALUE self)
{
  VALUE v[7];
  for (int i = 0; i < 7; i++) v[i] = Qundef;
  int n = rb_scan_args(argc - 1, argv + 1, StringValueCStr(argv[0]), v, v + 1, v + 2, v + 3, v + 4, v + 5, v + 6);
  VALUE all = rb_ary_new_from_args(1, INT2FIX(n));
  for (int i = 0; i < 7 && v[i] != Qundef; i++) rb_ary_push(all, rb_obj_is_proc(v[i]) ? ID2SYM(rb_intern("block")) : v[i]);
  return rb_ary_push(all, INT2FIX(rb_keyword_given_p()));
}
static VALUE scan_kw(int argc, VALUE *argv, VALUE self)
{
  VALUE a, b, keywords;
  int n = rb_scan_args_kw(FIX2INT(argv[0]), argc - 1, argv + 1, "11:", &a, &b, &keywords);
  return rb_ary_new_from_args(4, INT2FIX(n), a, b, keywords);
}
static VALUE keywords(VALUE self, VALUE hash, VALUE required, VALUE optional)
{
  VALUE v[3];
  ID names[] = {rb_intern("first"), rb_intern("second"), rb_intern("third")};
  int n = rb_get_kwargs(hash, names, FIX2INT(required), FIX2INT(optional), v);
  VALUE all = rb_ary_new_from_args(2, INT2FIX(n), hash);
  int count = FIX2INT(required) + (FIX2INT(optional) < 0 ? -FIX2INT(optional) - 1 : FIX2INT(optional));
  for (int i = 0; i < count; i++) rb_ary_push(all, v[i] == Qundef ? ID2SYM(rb_intern("none")) : v[i]);
  return all;
}
static VALUE extract(VALUE self, VALUE hash)
{
  VALUE rest = hash, found = rb_extract_keywords(&rest);
  return rb_ary_new_from_args(2, found ? found : ID2SYM(rb_intern("none")), rest ? rest : ID2SYM(rb_intern("none")));
}
static VALUE passes(int argc, VALUE *argv, VALUE self) { return rb_call_super(argc, argv); }
static VALUE each_above(RB_BLOCK_CALL_FUNC_ARGLIST(x, data)) { return rb_call_super(1, &x); }
static VALUE above(VALUE self, VALUE list) { return rb_block_call(list, rb_intern("map"), 0, 0, each_above, 0); }
static VALUE twice(VALUE self, VALUE v) { VALUE w = rb_funcall(v, '+', 1, INT2FIX(1)); return rb_ary_new_from_args(2, rb_call_super(1, &v), rb_call_super(1, &w)); }
static VALUE starts(int argc, VALUE *argv, VALUE self) { VALUE o = rb_obj_alloc(argv[0]); rb_obj_call_init(o, argc - 1, argv + 1); return o; }
static VALUE starts_kw(int argc, VALUE *argv, VALUE self) { VALUE o = rb_obj_alloc(argv[0]); rb_obj_call_init_kw(o, argc - 1, argv + 1, RB_PASS_KEYWORDS); return o; }
static VALUE needs_block(VALUE self) { rb_need_block(); return Qtrue; }

/* ---- st.h */

static int push_entry(st_data_t key, st_data_t value, st_data_t list) { rb_ary_push((VALUE)list, rb_ary_new_from_args(2, LONG2NUM((long)key), LONG2NUM((long)value))); return ST_CONTINUE; }
static VALUE entries(st_table *t) { VALUE all = rb_ary_new(); st_foreach(t, push_entry, (st_data_t)all); return all; }
static int push_text(st_data_t key, st_data_t value, st_data_t list) { rb_ary_push((VALUE)list, rb_str_new_cstr((const char *)key)); return ST_CONTINUE; }
static int odd(st_data_t key, st_data_t value, st_data_t seen) { ++*(int *)seen; return key == 95 ? ST_STOP : key % 2 ? ST_DELETE : ST_CONTINUE; }
static int adding(st_data_t key, st_data_t value, st_data_t t) { if (key < 1000) st_insert((st_table *)t, key + 1000, value); return ST_CONTINUE; }
static int add_to(st_data_t *key, st_data_t *value, st_data_t more, int existing) { *value = existing ? *value + more : more; return *value > 100 ? ST_DELETE : ST_CONTINUE; }
static int checked(st_data_t key, st_data_t value, st_data_t t, int error) { st_data_t k = key; st_delete((st_table *)t, &k, 0); return ST_CHECK; }

/* does what the numbers say and returns what is left */
static VALUE table(VALUE self, VALUE steps)
{
  st_table *t = st_init_numtable();
  VALUE log = rb_ary_new();
  for (long i = 0; i + 2 < RARRAY_LEN(steps); i += 3) {
    st_data_t key = NUM2LONG(rb_ary_entry(steps, i + 1)), value = NUM2LONG(rb_ary_entry(steps, i + 2)), found = 77;
    int r = -1;
    switch (NUM2INT(rb_ary_entry(steps, i))) {
      case 0: r = st_insert(t, key, value); break;
      case 1: r = st_delete(t, &key, &found); break;
      case 2: r = st_lookup(t, key, &found); break;
      case 3: r = st_update(t, key, add_to, value); break;
      case 4: r = st_is_member(t, key) != 0; break;
      case 5: r = st_shift(t, &key, &found); break;
    }
    rb_ary_push(log, LONG2NUM(r * 100000 + (long)found));
  }
  st_table *copy = st_copy(t);
  VALUE all = entries(t);
  int seen = 0;
  st_foreach(t, odd, (st_data_t)&seen);
  VALUE result = rb_ary_new_from_args(6, log, all, INT2FIX(seen), entries(t), SIZET2NUM(t->num_entries), SIZET2NUM(copy->num_entries));
  st_data_t keys[4], values[4];
  st_index_t n = st_keys(copy, keys, 4);
  st_values(copy, values, 4);
  for (st_index_t i = 0; i < n; i++) rb_ary_push(result, rb_ary_new_from_args(2, LONG2NUM(keys[i]), LONG2NUM(values[i])));
  st_foreach(copy, adding, (st_data_t)copy);
  rb_ary_push(result, SIZET2NUM(copy->num_entries));
  st_foreach_check(copy, checked, (st_data_t)copy, (st_data_t)-1);
  rb_ary_push(result, SIZET2NUM(copy->num_entries));
  st_insert(copy, 5, 6);
  st_clear(copy);
  st_insert(copy, 7, 8);
  rb_ary_push(result, entries(copy));
  st_free_table(copy);
  st_free_table(t);
  return result;
}
static VALUE text_table(VALUE self, VALUE insensitive)
{
  st_table *t = RTEST(insensitive) ? st_init_strcasetable() : st_init_strtable();
  const char *words[] = {"one", "Two", "two", "ONE", "", "three", "one"};
  VALUE all = rb_ary_new(), kept = rb_ary_new();
  for (int i = 0; i < 7; i++) rb_ary_push(all, INT2FIX(st_insert(t, (st_data_t)words[i], i)));
  st_data_t v = 0, key = 0;
  rb_ary_push(all, INT2FIX(st_lookup(t, (st_data_t)"tWO", &v)));
  if (st_get_key(t, (st_data_t)"one", &key)) rb_ary_push(all, rb_str_new_cstr((char *)key));
  st_foreach(t, push_text, (st_data_t)kept);
  st_free_table(t);
  return rb_ary_push(all, kept);
}

/* ---- strings and other objects */

static VALUE range_part(VALUE self, VALUE range, VALUE length, VALUE how)
{
  long begin = -99, n = -99;
  VALUE r = rb_range_beg_len(range, &begin, &n, NUM2LONG(length), FIX2INT(how));
  return rb_ary_new_from_args(3, r, LONG2NUM(begin), LONG2NUM(n));
}
static VALUE range_ends(VALUE self, VALUE range)
{
  VALUE from = Qnil, to = Qnil;
  int exclusive = -1, r = rb_range_values(range, &from, &to, &exclusive);
  return r ? rb_ary_new_from_args(3, from, to, INT2FIX(!!exclusive)) : Qfalse;
}
static VALUE to_kernel(VALUE self, VALUE v, VALUE which)
{
  switch (FIX2INT(which)) {
    case 0: return rb_Integer(v);
    case 1: return rb_Float(v);
    case 2: return rb_String(v);
    case 3: return rb_Array(v);
  }
  return rb_Hash(v);
}
static VALUE external(VALUE self, VALUE s) { return rb_ary_new_from_args(2, rb_external_str_new(RSTRING_PTR(s), RSTRING_LEN(s)), rb_external_str_new_cstr("abc")); }
static VALUE defaults(VALUE self) { return rb_ary_new_from_args(3, rb_enc_default_external(), rb_enc_default_internal(), rb_default_internal_encoding() ? Qtrue : Qfalse); }
static VALUE converted(VALUE self, VALUE s, VALUE from, VALUE to) { return rb_str_conv_enc(s, rb_to_encoding(from), rb_to_encoding(to)); }
static VALUE enc_append(VALUE self, VALUE s, VALUE t) { return rb_enc_str_buf_cat(s, RSTRING_PTR(t), RSTRING_LEN(t), rb_enc_get(t)); }
static VALUE lists(VALUE self, VALUE a) { return rb_ary_new_from_args(5, rb_ary_delete_at(a, 1), rb_ary_delete_at(a, -1), rb_ary_delete_at(a, 99), a, rb_assoc_new(INT2FIX(1), INT2FIX(2))); }
static VALUE text(VALUE self) { VALUE s = rb_str_cat_cstr(rb_str_new_cstr("a,b"), ",c"), parts = rb_str_split(s, ","); return rb_ary_new_from_args(3, parts, rb_str_cat2(s, "!"), rb_sprintf("%hhd %hd %hhu", 300, 70000, 300)); }
static VALUE thread_variable(VALUE self, VALUE v) { VALUE t = rb_thread_current(); rb_thread_local_aset(t, rb_intern("mine"), v); return rb_thread_local_aref(t, rb_intern("mine")); }
static VALUE opens(VALUE self, VALUE path)
{
  FILE *f = fopen(StringValueCStr(path), "r");
  if (!f) return Qnil;
  char line[20] = "";
  if (!fgets(line, sizeof line, f)) line[0] = 0;
  fclose(f);
  return rb_str_new_cstr(line);
}

static VALUE includes(VALUE self, VALUE a, VALUE v) { return rb_ary_includes(a, v); }

#define DEFINE(name, arity) rb_define_module_function(module, #name, name, arity)

void Init_arguments_test(void)
{
  module = rb_define_module("ArgumentsTest");
  VALUE parent = rb_define_class_under(module, "Parent", rb_const_get(rb_cObject, rb_intern("RubyParent"))), child = rb_define_class_under(module, "Child", parent);
  rb_define_method(parent, "passes", passes, -1);
  rb_define_method(child, "passes", passes, -1);
  rb_define_method(parent, "twice", twice, 1);
  rb_define_method(parent, "above", above, 1);
  rb_define_method(parent, "nothing_above", passes, -1);
  DEFINE(scan, -1); DEFINE(scan_kw, -1); DEFINE(keywords, 3); DEFINE(extract, 1); DEFINE(starts, -1); DEFINE(starts_kw, -1); DEFINE(needs_block, 0);
  DEFINE(table, 1); DEFINE(text_table, 1);
  DEFINE(range_part, 3); DEFINE(range_ends, 1); DEFINE(to_kernel, 2); DEFINE(external, 1); DEFINE(defaults, 0); DEFINE(converted, 3); DEFINE(enc_append, 2);
  DEFINE(lists, 1); DEFINE(text, 0); DEFINE(thread_variable, 1); DEFINE(opens, 1); DEFINE(includes, 2);
}
