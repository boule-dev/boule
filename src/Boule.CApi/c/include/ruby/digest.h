/* For extensions that bring a hash function for Digest::Base, with the names of CRuby's ruby/digest.h. In CRuby, Digest::Base is C and calls the functions of the
   extension itself. In Boule it is C#, so what rb_digest_make_metadata returns has methods that call them: see CHashing in Digest.cs. */
#ifndef BOULE_DIGEST_H
#define BOULE_DIGEST_H
#include "ruby.h"

#define RUBY_DIGEST_API_VERSION 3

typedef int (*rb_digest_hash_init_func_t)(void *);
typedef void (*rb_digest_hash_update_func_t)(void *, unsigned char *, size_t);
typedef int (*rb_digest_hash_finish_func_t)(void *, unsigned char *);

typedef struct {
  int api_version;
  size_t digest_len;
  size_t block_len;
  size_t ctx_size;
  rb_digest_hash_init_func_t init_func;
  rb_digest_hash_update_func_t update_func;
  rb_digest_hash_finish_func_t finish_func;
} rb_digest_metadata_t;

/* For functions that take the size as an unsigned int */
#define DEFINE_UPDATE_FUNC_FOR_UINT(name) \
void rb_digest_##name##_update(void *ctx, unsigned char *ptr, size_t size) \
{ \
  const unsigned int stride = 16384; \
  for (; size > stride; size -= stride, ptr += stride) name##_Update(ctx, ptr, stride); \
  if (size > 0) name##_Update(ctx, ptr, (unsigned int)size); \
}

#define DEFINE_FINISH_FUNC_FROM_FINAL(name) \
int rb_digest_##name##_finish(void *ctx, unsigned char *ptr) { return name##_Final(ptr, ctx); }

static inline VALUE rb_digest_namespace(void)
{
  rb_require("digest");
  return rb_path2class("Digest");
}

static inline ID rb_id_metadata(void) { return rb_intern("metadata"); }

static const rb_data_type_t boule_digest_metadata_type = {"digest/metadata", {0, 0, 0}};
static const rb_data_type_t boule_digest_type = {"digest", {0, RUBY_DEFAULT_FREE, 0}};

static inline const rb_digest_metadata_t *boule_digest_metadata(VALUE self)
{
  return (const rb_digest_metadata_t *)rb_check_typeddata(self, &boule_digest_metadata_type);
}

#ifdef BOULE_IL /* which cannot call a function as if it had other types, as extensions say with a cast */
VALUE boule_call_any(void *f, int n, const VALUE *a);
#endif

static inline void boule_digest_init(const rb_digest_metadata_t *meta, void *context)
{
#ifdef BOULE_IL
  VALUE a[] = {(VALUE)context};
  int done = (int)boule_call_any((void *)meta->init_func, 1, a);
#else
  int done = meta->init_func(context);
#endif
  if (done != 1) rb_raise(rb_eRuntimeError, "Digest initialization failed.");
}

static inline VALUE boule_digest_context(const rb_digest_metadata_t *meta) { return rb_data_typed_object_zalloc(rb_cObject, meta->ctx_size, &boule_digest_type); }

static inline VALUE boule_digest_start(VALUE self)
{
  const rb_digest_metadata_t *meta = boule_digest_metadata(self);
  if (meta->api_version != RUBY_DIGEST_API_VERSION) rb_raise(rb_eRuntimeError, "Incompatible digest API version");
  VALUE context = boule_digest_context(meta);
  boule_digest_init(meta, rb_check_typeddata(context, &boule_digest_type));
  return context;
}

static inline VALUE boule_digest_update(VALUE self, VALUE context, VALUE text)
{
  const rb_digest_metadata_t *meta = boule_digest_metadata(self);
  void *at = rb_check_typeddata(context, &boule_digest_type);
#ifdef BOULE_IL
  VALUE a[] = {(VALUE)at, (VALUE)RSTRING_PTR(text), RSTRING_LEN(text)};
  boule_call_any((void *)meta->update_func, 3, a);
#else
  meta->update_func(at, (unsigned char *)RSTRING_PTR(text), RSTRING_LEN(text));
#endif
  RB_GC_GUARD(text);
  return self;
}

static inline VALUE boule_digest_finish(VALUE self, VALUE context)
{
  const rb_digest_metadata_t *meta = boule_digest_metadata(self);
  void *at = rb_check_typeddata(context, &boule_digest_type);
  VALUE result = rb_str_new(0, meta->digest_len);
#ifdef BOULE_IL
  VALUE a[] = {(VALUE)at, (VALUE)RSTRING_PTR(result)};
  boule_call_any((void *)meta->finish_func, 2, a);
#else
  meta->finish_func(at, (unsigned char *)RSTRING_PTR(result));
#endif
  boule_digest_init(meta, at);
  return result;
}

static inline VALUE boule_digest_reset(VALUE self, VALUE context)
{
  boule_digest_init(boule_digest_metadata(self), rb_check_typeddata(context, &boule_digest_type));
  return self;
}

static inline VALUE boule_digest_copy(VALUE self, VALUE context)
{
  const rb_digest_metadata_t *meta = boule_digest_metadata(self);
  VALUE copy = boule_digest_context(meta);
  memcpy(rb_check_typeddata(copy, &boule_digest_type), rb_check_typeddata(context, &boule_digest_type), meta->ctx_size);
  return copy;
}

static inline VALUE boule_digest_length(VALUE self) { return SIZET2NUM(boule_digest_metadata(self)->digest_len); }
static inline VALUE boule_digest_block_length(VALUE self) { return SIZET2NUM(boule_digest_metadata(self)->block_len); }

static inline VALUE rb_digest_make_metadata(const rb_digest_metadata_t *meta)
{
  VALUE made = rb_data_typed_object_wrap(rb_cObject, (void *)meta, &boule_digest_metadata_type);
  rb_define_singleton_method(made, "__digest_start", boule_digest_start, 0);
  rb_define_singleton_method(made, "__digest_update", boule_digest_update, 2);
  rb_define_singleton_method(made, "__digest_finish", boule_digest_finish, 1);
  rb_define_singleton_method(made, "__digest_reset", boule_digest_reset, 1);
  rb_define_singleton_method(made, "__digest_copy", boule_digest_copy, 1);
  rb_define_singleton_method(made, "__digest_length", boule_digest_length, 0);
  rb_define_singleton_method(made, "__digest_block_length", boule_digest_block_length, 0);
  return rb_obj_freeze(made);
}
#endif
