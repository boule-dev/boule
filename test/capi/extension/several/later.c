#include <ruby.h>

int same_name(void) { return 3; }

VALUE later_raise(VALUE text) { rb_raise(rb_eArgError, "%"PRIsVALUE" %d", text, same_name()); }

void Init_later(void) { rb_define_module("Later"); }
