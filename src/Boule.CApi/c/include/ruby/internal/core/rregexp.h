/* Boule: CRuby's own header, but the struct and the pattern in it are made when a macro asks for them. */
#ifndef BOULE_RREGEXP_H
#define BOULE_RREGEXP_H
#include_next <ruby/internal/core/rregexp.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
struct RRegexp *boule_regexp(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
#undef RREGEXP
#define RREGEXP(obj) boule_regexp(obj)
/* CRuby's functions use its own RREGEXP */
#undef RREGEXP_SRC
#undef RREGEXP_SRC_PTR
#undef RREGEXP_SRC_LEN
#undef RREGEXP_SRC_END
#define RREGEXP_SRC(obj) (RREGEXP(obj)->src)
#define RREGEXP_SRC_PTR(obj) RSTRING_PTR(RREGEXP_SRC(obj))
#define RREGEXP_SRC_LEN(obj) RSTRING_LEN(RREGEXP_SRC(obj))
#define RREGEXP_SRC_END(obj) RSTRING_END(RREGEXP_SRC(obj))
#endif
