/* What C does with rb_io_t. In IL, C has its own numbers for files, so this is only for machine code. See files_test.rb */
#include <ruby.h>
#include <ruby/io.h>
#include <ruby/thread.h>
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <string.h>
#include <unistd.h>

static VALUE fields(VALUE self, VALUE io)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  /* the other bits of the mode say how it was opened, and only for a File */
  int mode = f->mode & (FMODE_READWRITE | FMODE_BINMODE | FMODE_SYNC | FMODE_APPEND | FMODE_TTY);
  return rb_ary_new_from_args(6, f->self == io ? Qtrue : Qfalse, f->fd == rb_io_descriptor(io) ? Qtrue : Qfalse, INT2NUM(mode), f->pathv, INT2NUM(f->lineno), f->timeout);
}
static VALUE same(VALUE self, VALUE io)
{
  rb_io_t *f, *g;
  GetOpenFile(io, f);
  RB_IO_POINTER(io, g);
  return f == g && f == RFILE(io)->fptr ? Qtrue : Qfalse;
}
static VALUE number(VALUE self, VALUE io) { return RFILE(io)->fptr ? RFILE(io)->fptr->fd < 0 ? Qfalse : Qtrue : Qnil; }
static VALUE mode(VALUE self, VALUE io) { return INT2NUM(rb_io_mode(io) & (FMODE_READWRITE | FMODE_BINMODE | FMODE_SYNC | FMODE_APPEND)); }
static VALUE path(VALUE self, VALUE io) { return rb_io_path(io); }
static VALUE check(VALUE self, VALUE io, VALUE reads)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  if (RTEST(reads)) rb_io_check_readable(f);
  else rb_io_check_writable(f);
  rb_io_check_closed(f);
  return Qtrue;
}
static FILE *file_of(VALUE io)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  return rb_io_stdio_file(f);
}
static VALUE print(VALUE self, VALUE io, VALUE s, VALUE flush)
{
  FILE *f = file_of(io);
  fputs(StringValueCStr(s), f);
  if (RTEST(flush)) fflush(f);
  return f == file_of(io) ? Qtrue : Qfalse;
}
static VALUE read_line(VALUE self, VALUE io)
{
  char line[100];
  return fgets(line, sizeof line, file_of(io)) ? rb_str_new_cstr(line) : Qnil;
}

/* what C keeps between calls */
static rb_io_t *kept;
static VALUE keep(VALUE self, VALUE io) { GetOpenFile(io, kept); return Qnil; }
static VALUE kept_fields(VALUE self) { return rb_ary_new_from_args(3, kept->self, kept->pathv, kept->fd < 0 ? Qnil : Qtrue); }
static VALUE closed_meanwhile(VALUE self, VALUE io)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  rb_io_close(io);
  return INT2NUM(f->fd);
}
static VALUE kind(VALUE self, VALUE io) { return INT2NUM(rb_io_mode(io) & (FMODE_READWRITE | FMODE_DUPLEX)); }
static VALUE writer(VALUE self, VALUE io) { return rb_io_get_write_io(io); }

/* for each file number: whether it is above 2, closed in programs that are started, and does not wait */
static VALUE about(int file)
{
  if (file < 0) return rb_str_new_cstr(strerror(errno));
  return rb_ary_new_from_args(3, file > 2 ? Qtrue : Qfalse, fcntl(file, F_GETFD) & FD_CLOEXEC ? Qtrue : Qfalse, fcntl(file, F_GETFL) & O_NONBLOCK ? Qtrue : Qfalse);
}
static VALUE cloexec(VALUE self, VALUE path)
{
  VALUE all = rb_ary_new();
  int files[] = {rb_cloexec_open(StringValueCStr(path), O_RDONLY, 0), 0, 0, 0, 0, 0, 0, 0}, n = 1;
  files[n++] = rb_cloexec_dup(files[0]);
  files[n++] = rb_cloexec_fcntl_dupfd(files[0], 50);
  files[n++] = dup(files[0]);
  rb_ary_push(all, files[2] >= 50 ? Qtrue : Qfalse);
  rb_ary_push(all, rb_cloexec_dup2(files[0], files[3]) == files[3] ? Qtrue : Qfalse);
  rb_ary_push(all, rb_cloexec_dup2(files[0], files[0]) == files[0] ? Qtrue : Qfalse);
  files[n++] = dup(files[0]);
  rb_fd_fix_cloexec(files[4]);
  if (rb_cloexec_pipe(files + n) == 0) n += 2;
  for (int i = 0; i < n; i++) {
    rb_update_max_fd(files[i]);
    rb_ary_push(all, about(files[i]));
    close(files[i]);
  }
  if (rb_pipe(files) == 0) rb_ary_push(all, about(files[1])), close(files[0]), close(files[1]);
  rb_ary_push(all, about(rb_cloexec_open("/nowhere", O_RDONLY, 0)));
  rb_ary_push(all, about(rb_cloexec_dup(-1)));
  rb_ary_push(all, about(rb_cloexec_dup2(-1, 50)));
  return all;
}

static void *look(void *p)
{
  int *all = p;
  all[0] = ruby_native_thread_p();
  all[1] = ruby_thread_has_gvl_p();
  return NULL;
}
static void *look_again(void *p)
{
  look(p);
  rb_thread_call_with_gvl(look, (int *)p + 2);
  return look((int *)p + 4);
}
static VALUE threads(VALUE self)
{
  int all[10];
  pthread_t other;
  look(all);
  rb_thread_call_without_gvl(look_again, all + 2, NULL, NULL);
  pthread_create(&other, NULL, look, all + 8);
  pthread_join(other, NULL);
  VALUE result = rb_ary_new();
  for (int i = 0; i < 10; i++) rb_ary_push(result, INT2NUM(all[i]));
  return result;
}

/* An IO that C makes from a number, as extensions for serial ports and pseudo terminals do */
static VALUE make(VALUE self, VALUE c, VALUE path, VALUE flags)
{
  VALUE io = rb_obj_alloc(c);
  rb_io_t *f;
  MakeOpenFile(io, f);
  f->fd = rb_cloexec_open(StringValueCStr(path), NUM2INT(flags), 0644);
  if (f->fd < 0) rb_sys_fail_str(path);
  rb_update_max_fd(f->fd);
  f->mode = rb_io_oflags_fmode(NUM2INT(flags));
  rb_io_synchronized(f);
  return io;
}
static VALUE make_nothing(VALUE self) { rb_io_t *f; VALUE io = rb_obj_alloc(rb_cIO); MakeOpenFile(io, f); return io; }
static VALUE check_uninitialized(VALUE self) { rb_io_check_initialized(NULL); return Qnil; }
static VALUE fdopen_of(VALUE self, VALUE path, VALUE flags, VALUE name)
{
  int n = rb_cloexec_open(StringValueCStr(path), NUM2INT(flags), 0644);
  return rb_io_fdopen(n, NUM2INT(flags), NIL_P(name) ? NULL : StringValueCStr(name));
}
static VALUE stdio(VALUE self, VALUE path)
{
  char text[8] = "";
  FILE *f = rb_fdopen(rb_cloexec_open(StringValueCStr(path), O_RDONLY, 0), "r");
  VALUE s = rb_str_new_cstr(fgets(text, sizeof text, f));
  fclose(f);
  return s;
}
/* Reads and writes with the system, and waits only after an error */
static VALUE wait_read(VALUE self, VALUE io)
{
  char text[10];
  int n = rb_io_descriptor(io), waits = 0;
  ssize_t read_bytes;
  fcntl(n, F_SETFL, fcntl(n, F_GETFL) | O_NONBLOCK);
  while ((read_bytes = read(n, text, sizeof text)) < 0 && rb_io_wait_readable(n)) waits++;
  errno = EBADF;
  int other = rb_io_wait_readable(n) + rb_io_wait_writable(n);
  errno = EAGAIN;
  return rb_ary_new_from_args(3, rb_str_new(text, read_bytes), waits ? Qtrue : Qfalse, INT2NUM(other));
}
static VALUE wait_write(VALUE self, VALUE io) { errno = EAGAIN; return INT2NUM(rb_io_wait_writable(rb_io_descriptor(io))); }
static VALUE wait_closed(VALUE self) { errno = EAGAIN; return INT2NUM(rb_io_wait_readable(-1)); }
static VALUE pending(VALUE self, VALUE io)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  rb_io_check_initialized(f);
  int n = rb_io_read_pending(f);
  if (n) rb_io_read_check(f);
  return n ? Qtrue : Qfalse;
}
static VALUE finalize(VALUE self, VALUE io)
{
  rb_io_t *f;
  GetOpenFile(io, f);
  int n = rb_io_fptr_finalize(f);
  RFILE(io)->fptr = NULL;
  return INT2NUM(n);
}
static VALUE before_exec(VALUE self, VALUE io, VALUE except)
{
#ifdef _WIN32 /* CRuby has no rb_close_before_exec there */
  return Qnil;
#else
  int n = rb_io_descriptor(io);
  VALUE keep = rb_hash_new();
  if (RTEST(except)) rb_hash_aset(keep, INT2FIX(n), Qtrue);
  fcntl(n, F_SETFD, 0);
  rb_close_before_exec(n, n, keep);
  return fcntl(n, F_GETFD) & FD_CLOEXEC ? Qtrue : Qfalse;
#endif
}

void Init_files_test(void)
{
  VALUE t = rb_define_module("FilesTest");
#define F(name, n) rb_define_singleton_method(t, #name, name, n);
  F(fields, 1) F(same, 1) F(number, 1) F(mode, 1) F(path, 1) F(check, 2) F(print, 3) F(read_line, 1)
  F(keep, 1) F(kept_fields, 0) F(closed_meanwhile, 1) F(kind, 1) F(writer, 1)
  F(cloexec, 1) F(threads, 0)
  F(make, 3) F(make_nothing, 0) F(check_uninitialized, 0) F(fdopen_of, 3) F(stdio, 1) F(wait_read, 1) F(wait_write, 1) F(wait_closed, 0) F(pending, 1) F(finalize, 1) F(before_exec, 2)
}
