/* Boule: CRuby's own header, but the range of a String is not in its flags. What changes it there makes Boule look at the bytes again. */
#ifndef BOULE_CODERANGE_H
#define BOULE_CODERANGE_H
#include_next <ruby/internal/encoding/coderange.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
void boule_str_changed(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
#undef RB_ENC_CODERANGE_CLEAR
#undef RB_ENC_CODERANGE_SET
#define RB_ENC_CODERANGE_CLEAR(obj) boule_str_changed(obj)
#define RB_ENC_CODERANGE_SET(obj, cr) ((void)(cr), boule_str_changed(obj))
#endif
