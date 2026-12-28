/* Boule: CRuby's own header, but what reads struct RString asks Boule instead. The space of a String is in .NET. */
#ifndef BOULE_RSTRING_H
#define BOULE_RSTRING_H
#include_next <ruby/internal/core/rstring.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
long boule_str_len(VALUE);
char *boule_str_ptr(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
static inline char *boule_str_end(VALUE s) { return boule_str_ptr(s) + boule_str_len(s); }
static inline int boule_str_lenint(VALUE s) { return rb_long2int(boule_str_len(s)); }

#undef RSTRING_LEN
#undef RSTRING_PTR
#undef RSTRING_END
#undef RSTRING_LENINT
#define RSTRING_LEN boule_str_len
#define RSTRING_PTR boule_str_ptr
#define RSTRING_END boule_str_end
#define RSTRING_LENINT boule_str_lenint
#endif
