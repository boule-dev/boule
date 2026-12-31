/* Schedulers of Fibers and IO::Buffer, called by scheduler_test.rb */
#include <ruby.h>
#include <ruby/fiber/scheduler.h>
#include <ruby/io.h>
#include <ruby/io/buffer.h>
#include <ruby/thread.h>
#include <errno.h>
#include <string.h>
#include <unistd.h>

#define F(name, n) rb_define_module_function(m, #name, name, n);
static VALUE OR(VALUE v) { return RB_UNDEF_P(v) ? ID2SYM(rb_intern("undef")) : v; }

/* ---- the scheduler */
static VALUE get(VALUE self) { return rb_fiber_scheduler_get(); }
static VALUE set(VALUE self, VALUE s) { return rb_fiber_scheduler_set(s); }
static VALUE current(VALUE self) { return rb_fiber_scheduler_current(); }
static VALUE current_for(VALUE self, VALUE thread) { return rb_fiber_scheduler_current_for_thread(thread); }
static void *without_lock(void *p) { *(VALUE *)p = rb_fiber_scheduler_current_for_thread(*(VALUE *)p); return NULL; }
static VALUE current_without(VALUE self, VALUE thread) { VALUE v = thread; rb_thread_call_without_gvl(without_lock, &v, NULL, NULL); RB_GC_GUARD(thread); return v; }
static VALUE timeouts(VALUE self)
{
  struct timeval t = {2, 250000};
  return rb_ary_new_from_args(2, rb_fiber_scheduler_make_timeout(NULL), rb_fiber_scheduler_make_timeout(&t));
}
static VALUE results(VALUE self)
{
  VALUE all = rb_ary_new_from_args(2, rb_fiber_scheduler_io_result(5, 0), rb_fiber_scheduler_io_result(-1, EAGAIN) == INT2FIX(-EAGAIN) ? Qtrue : Qfalse);
  rb_ary_push(all, LONG2NUM(rb_fiber_scheduler_io_result_apply(INT2FIX(7))));
  rb_ary_push(all, LONG2NUM(rb_fiber_scheduler_io_result_apply(INT2FIX(-EPIPE))));
  return rb_ary_push(all, errno == EPIPE ? Qtrue : Qfalse);
}
static VALUE ask(int argc, VALUE *argv, VALUE self)
{
  VALUE s = argv[0], *a = argv + 2;
  const char *name = rb_id2name(SYM2ID(argv[1]));
#define IS(x) !strcmp(name, #x)
  if (IS(close)) return OR(rb_fiber_scheduler_close(s));
  if (IS(sleep)) return OR(rb_fiber_scheduler_kernel_sleep(s, a[0]));
  if (IS(sleepv)) return OR(rb_fiber_scheduler_kernel_sleepv(s, argc - 2, a));
  if (IS(yield)) return OR(rb_fiber_scheduler_yield(s));
  if (IS(process_wait)) return OR(rb_fiber_scheduler_process_wait(s, NUM2INT(a[0]), NUM2INT(a[1])));
  if (IS(block)) return OR(rb_fiber_scheduler_block(s, a[0], a[1]));
  if (IS(unblock)) { errno = 77; VALUE r = rb_fiber_scheduler_unblock(s, a[0], a[1]); return rb_ary_new_from_args(2, OR(r), INT2NUM(errno)); }
  if (IS(wait)) return OR(rb_fiber_scheduler_io_wait(s, a[0], a[1], a[2]));
  if (IS(readable)) return OR(rb_fiber_scheduler_io_wait_readable(s, a[0]));
  if (IS(writable)) return OR(rb_fiber_scheduler_io_wait_writable(s, a[0]));
  if (IS(select)) return OR(rb_fiber_scheduler_io_select(s, a[0], a[1], a[2], a[3]));
  if (IS(selectv)) return OR(rb_fiber_scheduler_io_selectv(s, argc - 2, a));
  if (IS(read)) return OR(rb_fiber_scheduler_io_read(s, a[0], a[1], NUM2SIZET(a[2]), NUM2SIZET(a[3])));
  if (IS(write)) return OR(rb_fiber_scheduler_io_write(s, a[0], a[1], NUM2SIZET(a[2]), NUM2SIZET(a[3])));
  if (IS(pread)) return OR(rb_fiber_scheduler_io_pread(s, a[0], NUM2OFFT(a[1]), a[2], NUM2SIZET(a[3]), NUM2SIZET(a[4])));
  if (IS(pwrite)) return OR(rb_fiber_scheduler_io_pwrite(s, a[0], NUM2OFFT(a[1]), a[2], NUM2SIZET(a[3]), NUM2SIZET(a[4])));
  if (IS(io_close)) return OR(rb_fiber_scheduler_io_close(s, a[0]));
  if (IS(resolve)) return OR(rb_fiber_scheduler_address_resolve(s, a[0]));
  if (IS(interrupt)) return OR(rb_fiber_scheduler_fiber_interrupt(s, a[0], a[1]));
  if (IS(fiber)) return OR(rb_fiber_scheduler_fiber(s, argc - 2, a, RB_NO_KEYWORDS));
  if (IS(fiber_kw)) return OR(rb_fiber_scheduler_fiber(s, argc - 2, a, RB_PASS_KEYWORDS));
  rb_raise(rb_eArgError, "%s", name);
}
/* With memory of C */
static VALUE read_memory(VALUE self, VALUE s, VALUE io, VALUE size, VALUE at)
{
  char p[100] = "";
  VALUE r = NIL_P(at) ? rb_fiber_scheduler_io_read_memory(s, io, p, NUM2SIZET(size), 1) : rb_fiber_scheduler_io_pread_memory(s, io, NUM2OFFT(at), p, NUM2SIZET(size), 1);
  return rb_ary_new_from_args(2, OR(r), rb_str_new_cstr(p));
}
static VALUE write_memory(VALUE self, VALUE s, VALUE io, VALUE text, VALUE at)
{
  const char *p = StringValueCStr(text);
  VALUE r = NIL_P(at) ? rb_fiber_scheduler_io_write_memory(s, io, p, strlen(p), 0) : rb_fiber_scheduler_io_pwrite_memory(s, io, NUM2OFFT(at), p, strlen(p), 0);
  return OR(r);
}

/* ---- functions that block */
static void *slowly(void *p) { usleep(20000); *(int *)p += 1; errno = 55; return (char *)p + 1; }
static VALUE offload(VALUE self, VALUE flag)
{
  int n = 1;
  errno = 0;
  void *r = rb_nogvl(slowly, &n, NULL, NULL, RTEST(flag) ? RB_NOGVL_OFFLOAD_SAFE : 0);
  int number = errno;
  return rb_ary_new_from_args(3, INT2NUM(n), r == (char *)&n + 1 ? Qtrue : Qfalse, INT2NUM(number));
}
static VALUE execute(VALUE self, VALUE operation)
{
  rb_fiber_scheduler_blocking_operation_t *o = rb_fiber_scheduler_blocking_operation_extract(operation);
  int first = rb_fiber_scheduler_blocking_operation_execute(o), again = rb_fiber_scheduler_blocking_operation_execute(o);
  return rb_ary_new_from_args(3, INT2NUM(first), INT2NUM(again), INT2NUM(rb_fiber_scheduler_blocking_operation_cancel(o)));
}
static VALUE cancel(VALUE self, VALUE operation)
{
  rb_fiber_scheduler_blocking_operation_t *o = rb_fiber_scheduler_blocking_operation_extract(operation);
  int first = rb_fiber_scheduler_blocking_operation_cancel(o), again = rb_fiber_scheduler_blocking_operation_cancel(o);
  return rb_ary_new_from_args(4, INT2NUM(first), INT2NUM(again), INT2NUM(rb_fiber_scheduler_blocking_operation_execute(o)), INT2NUM(rb_fiber_scheduler_blocking_operation_execute(NULL)));
}
static volatile int waits;
static void *until_told(void *p) { __atomic_store_n(&waits, 2, __ATOMIC_SEQ_CST); while (__atomic_load_n(&waits, __ATOMIC_SEQ_CST)) usleep(1000); return p; }
static void announce(void *p) { __atomic_store_n(&waits, 0, __ATOMIC_SEQ_CST); }
static VALUE waits_now(VALUE self) { return __atomic_load_n(&waits, __ATOMIC_SEQ_CST) == 2 ? Qtrue : Qfalse; }
static void *run_operation(void *o) { return (void *)(intptr_t)rb_fiber_scheduler_blocking_operation_execute(o); }
static VALUE execute_there(VALUE self, VALUE operation) /* as a thread that only does this */
{
  void *r = rb_thread_call_without_gvl(run_operation, rb_fiber_scheduler_blocking_operation_extract(operation), NULL, NULL);
  RB_GC_GUARD(operation);
  return INT2NUM((int)(intptr_t)r);
}
static VALUE offload_long(VALUE self)
{
  waits = 1;
  void *r = rb_nogvl(until_told, &waits, announce, NULL, RB_NOGVL_OFFLOAD_SAFE);
  int number = errno;
  return rb_ary_new_from_args(3, r == &waits ? Qtrue : Qfalse, INT2NUM(waits), number == EINTR ? Qtrue : Qfalse);
}

/* ---- buffers */
static char memory[8192] = "memory of C";
static VALUE buffer_new(VALUE self, VALUE outside, VALUE size, VALUE flags) { return rb_io_buffer_new(RTEST(outside) ? memory : NULL, NUM2SIZET(size), NUM2INT(flags)); }
static VALUE memory_text(VALUE self) { return rb_str_new_cstr(memory); }
static VALUE bytes(VALUE self, VALUE b, VALUE how)
{
  void *p = &p;
  size_t n = 77;
  int flags = -1;
  if (how == INT2FIX(0)) flags = rb_io_buffer_get_bytes(b, &p, &n);
  else if (how == INT2FIX(1)) rb_io_buffer_get_bytes_for_reading(b, (const void **)&p, &n);
  else rb_io_buffer_get_bytes_for_writing(b, &p, &n);
  if (how == INT2FIX(2) && n) *(char *)p = '!';
  return rb_ary_new_from_args(4, INT2NUM(flags), SIZET2NUM(n), p ? Qtrue : Qfalse, rb_str_new(p, n > 20 ? 20 : n));
}
/* The bytes stay at their place, whatever the garbage collector does, and C and Ruby see the same ones */
static VALUE shared(VALUE self, VALUE b)
{
  void *p, *q;
  size_t n;
  rb_io_buffer_get_bytes_for_writing(b, &p, &n);
  strcpy(p, "from C");
  for (int i = 0; i < 3; i++) { rb_gc(); rb_ary_new_capa(10000); }
  VALUE seen = rb_funcall(b, rb_intern("get_string"), 2, INT2FIX(0), INT2FIX(6));
  rb_funcall(b, rb_intern("set_string"), 1, rb_str_new_cstr("from Ruby"));
  rb_io_buffer_get_bytes(b, &q, &n);
  return rb_ary_new_from_args(3, seen, rb_str_new(p, 9), p == q ? Qtrue : Qfalse);
}
static VALUE change(int argc, VALUE *argv, VALUE self)
{
  VALUE b = argv[0], *a = argv + 2;
  const char *name = rb_id2name(SYM2ID(argv[1]));
  if (IS(lock)) return rb_io_buffer_lock(b);
  if (IS(unlock)) return rb_io_buffer_unlock(b);
  if (IS(try_unlock)) return INT2NUM(rb_io_buffer_try_unlock(b));
  if (IS(free)) return rb_io_buffer_free(b);
  if (IS(free_locked)) return rb_io_buffer_free_locked(b);
  if (IS(transfer)) return rb_io_buffer_transfer(b);
  if (IS(resize)) { rb_io_buffer_resize(b, NUM2SIZET(a[0])); return b; }
  if (IS(clear)) { rb_io_buffer_clear(b, NUM2INT(a[0]), NUM2SIZET(a[1]), NUM2SIZET(a[2])); return b; }
  if (IS(map)) return rb_io_buffer_map(b, NUM2SIZET(a[0]), NUM2OFFT(a[1]), NUM2INT(a[2]));
  if (IS(read)) return rb_io_buffer_read(b, a[0], NUM2SIZET(a[1]), NUM2SIZET(a[2]));
  if (IS(write)) return rb_io_buffer_write(b, a[0], NUM2SIZET(a[1]), NUM2SIZET(a[2]));
  if (IS(pread)) return rb_io_buffer_pread(b, a[0], NUM2OFFT(a[1]), NUM2SIZET(a[2]), NUM2SIZET(a[3]));
  if (IS(pwrite)) return rb_io_buffer_pwrite(b, a[0], NUM2OFFT(a[1]), NUM2SIZET(a[2]), NUM2SIZET(a[3]));
  rb_raise(rb_eArgError, "%s", name);
}
static VALUE class_of_buffers(VALUE self) { return rb_cIOBuffer; }

void Init_scheduler_test(void)
{
  VALUE m = rb_define_module("SchedulerTest");
  F(get, 0) F(set, 1) F(current, 0) F(current_for, 1) F(current_without, 1) F(timeouts, 0) F(results, 0) F(ask, -1) F(read_memory, 4) F(write_memory, 4)
  F(offload, 1) F(execute, 1) F(cancel, 1) F(execute_there, 1) F(offload_long, 0) rb_define_module_function(m, "waits", waits_now, 0);
  F(buffer_new, 3) F(memory_text, 0) F(bytes, 2) F(shared, 1) F(change, -1) F(class_of_buffers, 0)
}
