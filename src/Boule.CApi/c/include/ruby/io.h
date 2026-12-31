/* Boule: CRuby's own header, but an rb_io_t is made when a macro asks for it. What C writes into it has no effect on the IO. */
#ifndef BOULE_IO_H
#define BOULE_IO_H
#include_next <ruby/io.h>

#undef RB_IO_POINTER
#define RB_IO_POINTER(io, file) ((void)((file) = boule_open_file(io)))
#ifdef BOULE_IL
/* The C library of IL has its own numbers for files, so there an rb_io_t is only something to pass on: an extension that reads its fields becomes machine code */
RBIMPL_SYMBOL_EXPORT_BEGIN()
struct boule_open_file *boule_open_file(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
#define rb_io_t struct boule_open_file
#define rb_io_check_readable(file) rb_io_check_readable((struct rb_io *)(file))
#define rb_io_check_char_readable(file) rb_io_check_char_readable((struct rb_io *)(file))
#define rb_io_check_byte_readable(file) rb_io_check_byte_readable((struct rb_io *)(file))
#define rb_io_check_writable(file) rb_io_check_writable((struct rb_io *)(file))
#define rb_io_check_closed(file) rb_io_check_closed((struct rb_io *)(file))
#define rb_io_set_nonblock(file) rb_io_set_nonblock((struct rb_io *)(file))
#define rb_io_check_initialized(file) rb_io_check_initialized((struct rb_io *)(file))
#define rb_io_read_check(file) rb_io_read_check((struct rb_io *)(file))
#define rb_io_read_pending(file) rb_io_read_pending((struct rb_io *)(file))
#define rb_io_synchronized(file) rb_io_synchronized((struct rb_io *)(file))
#define rb_io_fptr_finalize(file) rb_io_fptr_finalize((struct rb_io *)(file))
#else
RBIMPL_SYMBOL_EXPORT_BEGIN()
struct rb_io *boule_open_file(VALUE);
struct RFile *boule_file(VALUE);
RBIMPL_SYMBOL_EXPORT_END()
#undef RFILE
#define RFILE(io) boule_file(io)
#endif
#endif
