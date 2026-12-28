/* Boule: CRuby's own header, but what reads struct RArray asks Boule instead. The elements are in .NET. */
#ifndef BOULE_RARRAY_H
#define BOULE_RARRAY_H
#include_next <ruby/internal/core/rarray.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
long boule_ary_len(VALUE);
/* A copy that lives until C returns to Ruby. What is written into it does not reach the Array. */
const VALUE *boule_ary_ptr(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
static inline int boule_ary_lenint(VALUE a) { return rb_long2int(boule_ary_len(a)); }

#undef RARRAY_LEN
#undef RARRAY_LENINT
#undef RARRAY_CONST_PTR
#undef RARRAY_PTR
#undef RARRAY_PTR_USE
#undef RARRAY_AREF
#undef RARRAY_ASET
#undef rb_array_len
#undef rb_array_const_ptr
#define rb_array_len boule_ary_len
#define rb_array_const_ptr boule_ary_ptr
#define RARRAY_LEN boule_ary_len
#define RARRAY_LENINT boule_ary_lenint
#define RARRAY_CONST_PTR boule_ary_ptr
#define RARRAY_PTR(a) ((VALUE *)boule_ary_ptr(a))
#define RARRAY_PTR_USE(a, name, expr) do { const VALUE *name = boule_ary_ptr(a); expr; } while (0)
#define RARRAY_AREF(a, i) rb_ary_entry(a, i)
#define RARRAY_ASET(a, i, v) rb_ary_store(a, i, v)
#endif
