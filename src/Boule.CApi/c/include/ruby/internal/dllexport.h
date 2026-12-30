/* As in Ruby. But on Windows, an extension has the variables of Boule itself, and gets them from no other library */
#ifndef BOULE_DLLEXPORT_H
#define BOULE_DLLEXPORT_H
#include_next <ruby/internal/dllexport.h>
#undef RUBY_EXTERN
#define RUBY_EXTERN extern
#endif
