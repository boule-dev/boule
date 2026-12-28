/* Boule: CRuby's own header, but an object may have been frozen by Ruby code since C has seen it last. */
#ifndef BOULE_FL_TYPE_H
#define BOULE_FL_TYPE_H
#include_next <ruby/internal/fl_type.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
VALUE rb_obj_frozen_p(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
static inline bool boule_frozen(VALUE v) { return RB_OBJ_FROZEN(v) || rb_obj_frozen_p(v) == RUBY_Qtrue; }
#undef RB_OBJ_FROZEN
#undef RB_OBJ_FROZEN_RAW
#define RB_OBJ_FROZEN boule_frozen
#define RB_OBJ_FROZEN_RAW boule_frozen
#endif
