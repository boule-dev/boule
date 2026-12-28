/* Boule: CRuby's own header, but these variables of C are global ones of Ruby, which can change. */
#ifndef BOULE_INTERN_IO_H
#define BOULE_INTERN_IO_H
#include_next <ruby/internal/intern/io.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
VALUE boule_global(int);
RBIMPL_SYMBOL_EXPORT_END()
#define rb_rs boule_global(0)
#define rb_output_fs boule_global(1)
#define rb_output_rs boule_global(2)
#define rb_fs boule_global(3)
#define rb_default_rs boule_global(4)
#endif
