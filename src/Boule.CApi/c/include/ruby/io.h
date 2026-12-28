/* Boule: CRuby's own header, but an rb_io_t is only something to pass on. Its fields would not be there, so an extension that reads them does not compile. */
#ifndef BOULE_IO_H
#define BOULE_IO_H
#include_next <ruby/io.h>

RBIMPL_SYMBOL_EXPORT_BEGIN()
struct boule_open_file *boule_open_file(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
#define rb_io_t struct boule_open_file
#undef RB_IO_POINTER
#define RB_IO_POINTER(io, file) ((void)((file) = boule_open_file(io)))
#define rb_io_check_readable(file) rb_io_check_readable((struct rb_io *)(file))
#define rb_io_check_char_readable(file) rb_io_check_char_readable((struct rb_io *)(file))
#define rb_io_check_byte_readable(file) rb_io_check_byte_readable((struct rb_io *)(file))
#define rb_io_check_writable(file) rb_io_check_writable((struct rb_io *)(file))
#define rb_io_check_closed(file) rb_io_check_closed((struct rb_io *)(file))
#define rb_io_set_nonblock(file) rb_io_set_nonblock((struct rb_io *)(file))
#endif
