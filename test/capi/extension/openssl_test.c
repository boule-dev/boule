/* The functions that the openssl gem needs and no other extension here uses. */
#include <ruby.h>
#include <ruby/io.h>
#include <ruby/ractor.h>
#include <errno.h>
#include <fcntl.h>
#include <string.h>

#define RBOOL(x) ((x) ? Qtrue : Qfalse)

static VALUE integer_pack(VALUE self, VALUE n, VALUE count, VALUE size, VALUE nails, VALUE flags)
{
  unsigned char room[256];
  memset(room, 0xee, sizeof room);
  int sign = rb_integer_pack(n, room, NUM2LONG(count), NUM2LONG(size), NUM2LONG(nails), NUM2INT(flags));
  return rb_ary_new_from_args(2, INT2NUM(sign), rb_str_new((char *)room, NUM2LONG(count) * NUM2LONG(size) + 1));
}

static VALUE superclass(VALUE self, VALUE c) { return rb_class_superclass(c); }
static VALUE instance_of(VALUE self, VALUE o, VALUE c) { return rb_obj_is_instance_of(o, c); }
static VALUE call_public(VALUE self, VALUE o, VALUE name, VALUE a) { return rb_funcallv_public(o, SYM2ID(name), 1, &a); }
static VALUE pass_block(VALUE self, VALUE o) { return rb_block_call(o, rb_intern("each"), 0, 0, 0, 0); }
static VALUE detailed(int argc, VALUE *argv, VALUE self) { return rb_str_cat_cstr(rb_str_resurrect(rb_call_super_kw(argc, argv, RB_PASS_CALLED_KEYWORDS)), "!"); }
static VALUE set_default(VALUE self, VALUE h, VALUE v) { return rb_hash_set_ifnone(h, v); }
static VALUE verbose(VALUE self) { return ruby_verbose; }

static VALUE drop(VALUE self, VALUE s, VALUE n)
{
  VALUE same = rb_str_drop_bytes(s, NUM2LONG(n));
  return rb_ary_new_from_args(3, same, RBOOL(same == s), rb_str_new(RSTRING_PTR(s), RSTRING_LEN(s)));
}
static VALUE resurrect(VALUE self, VALUE s) { return rb_str_resurrect(s); }

static VALUE locked(VALUE self, VALUE s)
{
  rb_str_modify_expand(s, 10);
  char *p = RSTRING_PTR(s);
  rb_str_locktmp(s);
  int state;
  VALUE result = rb_protect(rb_yield, s, &state);
  p[0] = 'X';
  rb_str_unlocktmp(s);
  rb_str_set_len(s, RSTRING_LEN(s) + 1);
  RSTRING_PTR(s)[RSTRING_LEN(s) - 1] = '.';
  if (state) rb_jump_tag(state);
  return result;
}
static VALUE lock(VALUE self, VALUE s) { return rb_str_locktmp(s); }
static VALUE unlock(VALUE self, VALUE s) { return rb_str_unlocktmp(s); }

static VALUE check_file(VALUE self, VALUE io, VALUE how)
{
  rb_io_t *file;
  GetOpenFile(io, file);
  switch (NUM2INT(how)) {
  case 1: rb_io_check_readable(file); break;
  case 2: rb_io_check_writable(file); break;
  case 3: rb_io_set_nonblock(file); return RBOOL(fcntl(rb_io_descriptor(io), F_GETFL) & O_NONBLOCK);
  }
  return Qtrue;
}
static VALUE closed(VALUE self, VALUE io) { return rb_io_closed_p(io); }
static VALUE timeout(VALUE self, VALUE io) { return rb_io_timeout(io); }
static VALUE maybe_wait(VALUE self, VALUE error, VALUE io, VALUE events, VALUE seconds) { return rb_io_maybe_wait(NUM2INT(error), io, events, seconds); }
static VALUE maybe_wait_for(VALUE self, VALUE error, VALUE io, VALUE seconds)
{
  int readable = rb_io_maybe_wait_readable(NUM2INT(error), io, seconds), writable = rb_io_maybe_wait_writable(NUM2INT(error), io, seconds);
  return rb_ary_new_from_args(2, INT2NUM(readable), INT2NUM(writable));
}

static const struct rb_ractor_local_storage_type kept_type = {0, 0};
static rb_ractor_local_key_t kept;
static VALUE keep(VALUE self, VALUE n)
{
  void *before = rb_ractor_local_storage_ptr(kept);
  rb_ractor_local_storage_ptr_set(kept, (void *)NUM2LONG(n));
  return LONG2NUM((long)before);
}

static rb_ractor_local_key_t kept_value;
static VALUE keep_value(VALUE self, VALUE v)
{
  VALUE before = Qundef;
  bool had = rb_ractor_local_storage_value_lookup(kept_value, &before);
  rb_ractor_local_storage_value_set(kept_value, v);
  return rb_ary_new_from_args(3, RBOOL(had), had ? before : Qnil, rb_ractor_local_storage_value(kept_value));
}
static int locals_freed;
static void free_local(void *p) { locals_freed++; }
static const struct rb_ractor_local_storage_type freed_type = {0, free_local};
static rb_ractor_local_key_t kept_until_freed;
static VALUE keep_until_freed(VALUE self) { rb_ractor_local_storage_ptr_set(kept_until_freed, (void *)8); return Qnil; }
static VALUE locals_freed_now(VALUE self) { return INT2NUM(locals_freed); }
static VALUE make_shareable(VALUE self, VALUE v)
{
  VALUE was = RBOOL(rb_ractor_shareable_p(v)), copy = rb_ractor_make_shareable_copy(v);
  return rb_ary_new_from_args(3, was, copy, rb_ractor_make_shareable(v));
}

static int freed, in_gc;
static void free_it(void *p) { freed++; in_gc += rb_during_gc() != 0; }
static const rb_data_type_t type = {"freed", {0, free_it}, 0, 0, RUBY_TYPED_FREE_IMMEDIATELY};
static VALUE make(VALUE self, VALUE n)
{
  for (long i = 0; i < NUM2LONG(n); i++) TypedData_Wrap_Struct(rb_cObject, &type, (void *)1);
  return Qnil;
}
static VALUE frees_in_gc(VALUE self) { return rb_ary_new_from_args(3, RBOOL(freed > 0), RBOOL(freed == in_gc), RBOOL(rb_during_gc())); }

void Init_openssl_test(void)
{
  rb_ext_ractor_safe(true);
  VALUE m = rb_define_module("OpensslTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(integer_pack, 5) F(superclass, 1) F(instance_of, 2) F(call_public, 3) F(pass_block, 1) F(set_default, 2) F(verbose, 0) F(drop, 2) F(resurrect, 1)
  F(locked, 1) F(lock, 1) F(unlock, 1) F(check_file, 2) F(closed, 1) F(timeout, 1) F(maybe_wait, 4) F(maybe_wait_for, 3) F(keep, 1) F(make, 1) F(frees_in_gc, 0)
  F(keep_value, 1) F(keep_until_freed, 0) F(locals_freed_now, 0) F(make_shareable, 1)
  /* In IL these are the numbers of Linux, which Errno has other ones for on macOS */
  rb_define_const(m, "EINTR", INT2FIX(EINTR));
  rb_define_const(m, "ENOENT", INT2FIX(ENOENT));
  rb_define_const(m, "EAGAIN", INT2FIX(EAGAIN));
  VALUE error = rb_define_class_under(m, "Error", rb_eStandardError);
  rb_define_method(error, "detailed_message", detailed, -1);
  rb_attr(error, rb_intern("both"), 1, 1, Qfalse);
  rb_attr(error, rb_intern("only_read"), 1, 0, Qfalse);
  rb_define_method(error, "absent", rb_f_notimplement, 2);
  kept = rb_ractor_local_storage_ptr_newkey(&kept_type);
  kept_until_freed = rb_ractor_local_storage_ptr_newkey(&freed_type);
  kept_value = rb_ractor_local_storage_value_newkey();
}
