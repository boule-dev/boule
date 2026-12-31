/* Schedulers of Fibers and IO::Buffer. A scheduler is an object with methods, which these functions call. Part of boule.c */

#include <ruby/fiber/scheduler.h>
#include <ruby/io/buffer.h>
#include <pthread.h>
#include <signal.h>

VALUE boule_scheduler(VALUE thread);
void boule_scheduler_uses(VALUE scheduler, VALUE io);
int boule_scheduler_used(void);
void boule_closed_elsewhere(void);
VALUE boule_buffer_new(const void *at, long long size, int flags);
int boule_buffer_bytes(VALUE self, int use, const void **at, long long *size);
int boule_buffer_lock(VALUE self, int what);
VALUE boule_buffer_locked_error(void);
int boule_wake_signal(void);

/* ---- which one there is */

VALUE rb_fiber_scheduler_get(void) { return CALL(rb_path2class("Fiber"), "scheduler", 0); }
VALUE rb_fiber_scheduler_set(VALUE scheduler) { return CALL(rb_path2class("Fiber"), "set_scheduler", 1, scheduler); }
VALUE rb_fiber_scheduler_current(void) { return boule_scheduler(0); }
VALUE rb_fiber_scheduler_current_for_thread(VALUE thread) /* also without the lock */
{
  if (ruby_thread_has_gvl_p()) return boule_scheduler(thread);
  boule_return();
  VALUE result = boule_scheduler(thread);
  boule_leave();
  return result;
}

/* ---- its methods */

#define ASK(scheduler, name, ...) do { VALUE all[] = {__VA_ARGS__}; return rb_check_funcall(scheduler, rb_intern(name), sizeof all / sizeof *all, all); } while (0)
#define KNOWS(scheduler, name) rb_respond_to(scheduler, rb_intern(name))

VALUE rb_fiber_scheduler_close(VALUE scheduler)
{
  VALUE result = rb_check_funcall(scheduler, rb_intern("scheduler_close"), 0, NULL);
  if (RB_UNDEF_P(result)) result = rb_check_funcall(scheduler, rb_intern("close"), 0, NULL);
  return RB_UNDEF_P(result) ? Qnil : result;
}
VALUE rb_fiber_scheduler_make_timeout(struct timeval *t) { return t ? rb_float_new(t->tv_sec + t->tv_usec * 0.000001) : Qnil; }
VALUE rb_fiber_scheduler_kernel_sleep(VALUE scheduler, VALUE time) { return CALL(scheduler, "kernel_sleep", 1, time); }
VALUE rb_fiber_scheduler_kernel_sleepv(VALUE scheduler, int argc, VALUE *argv) { return rb_funcallv(scheduler, rb_intern("kernel_sleep"), argc, argv); }
VALUE rb_fiber_scheduler_yield(VALUE scheduler)
{
  VALUE result = rb_check_funcall(scheduler, rb_intern("yield"), 0, NULL);
  return RB_UNDEF_P(result) ? rb_fiber_scheduler_kernel_sleep(scheduler, INT2FIX(0)) : result;
}
VALUE rb_fiber_scheduler_process_wait(VALUE scheduler, rb_pid_t pid, int flags) { ASK(scheduler, "process_wait", PIDT2NUM(pid), INT2NUM(flags)); }
VALUE rb_fiber_scheduler_block(VALUE scheduler, VALUE blocker, VALUE timeout) { return CALL(scheduler, "block", 2, blocker, timeout); }
VALUE rb_fiber_scheduler_io_selectv(VALUE scheduler, int argc, VALUE *argv) { return rb_check_funcall(scheduler, rb_intern("io_select"), argc, argv); }
VALUE rb_fiber_scheduler_io_select(VALUE scheduler, VALUE r, VALUE w, VALUE e, VALUE timeout) { ASK(scheduler, "io_select", r, w, e, timeout); }
VALUE rb_fiber_scheduler_io_close(VALUE scheduler, VALUE io) { ASK(scheduler, "io_close", io); }
VALUE rb_fiber_scheduler_address_resolve(VALUE scheduler, VALUE name) { ASK(scheduler, "address_resolve", name); }
VALUE rb_fiber_scheduler_fiber(VALUE scheduler, int argc, VALUE *argv, int keywords)
{
  return rb_funcall_passing_block_kw(scheduler, rb_intern("fiber"), argc, argv, keywords);
}

/* While these two run, errors from other threads wait, since a Fiber could stay blocked for good otherwise */
struct question { VALUE scheduler, a[2]; const char *name; int checks; };
static VALUE put_question(VALUE data)
{
  struct question *q = (struct question *)data;
  return q->checks ? rb_check_funcall(q->scheduler, rb_intern(q->name), 2, q->a) : rb_funcallv(q->scheduler, rb_intern(q->name), 2, q->a);
}
static VALUE put_question_later(RB_BLOCK_CALL_FUNC_ARGLIST(none, data)) { return put_question(data); }
static VALUE undisturbed(VALUE scheduler, const char *name, VALUE a, VALUE b, int checks)
{
  struct question q = {scheduler, {a, b}, name, checks};
  if (checks && !KNOWS(scheduler, name)) return Qundef;
  VALUE never = rb_hash_new();
  rb_hash_aset(never, rb_cObject, ID2SYM(rb_intern("never")));
  int number = rb_errno();
  VALUE result = rb_block_call(rb_cThread, rb_intern("handle_interrupt"), 1, &never, put_question_later, (VALUE)&q);
  rb_errno_set(number);
  return result;
}
VALUE rb_fiber_scheduler_unblock(VALUE scheduler, VALUE blocker, VALUE fiber) { return undisturbed(scheduler, "unblock", blocker, fiber, 0); }
VALUE rb_fiber_scheduler_fiber_interrupt(VALUE scheduler, VALUE fiber, VALUE error) { return undisturbed(scheduler, "fiber_interrupt", fiber, error, 1); }

/* ---- IO. IO#close in another Fiber ends these if the scheduler can do that */

struct use { VALUE scheduler, io; const char *name; int argc, closed; VALUE argv[5]; };
static VALUE begin_use(VALUE data)
{
  struct use *u = (struct use *)data;
  return rb_funcallv(u->scheduler, rb_intern(u->name), u->argc, u->argv);
}
static VALUE end_use(VALUE data) { ((struct use *)data)->closed = boule_scheduler_used(); return Qnil; }
static VALUE use(struct use *u)
{
  if (!KNOWS(u->scheduler, "fiber_interrupt")) return begin_use((VALUE)u);
  boule_scheduler_uses(u->scheduler, u->io);
  VALUE result = rb_ensure(begin_use, (VALUE)u, end_use, (VALUE)u);
  if (u->closed) boule_closed_elsewhere();
  return result;
}
VALUE rb_fiber_scheduler_io_wait(VALUE scheduler, VALUE io, VALUE events, VALUE timeout)
{
  return use(&(struct use){scheduler, io, "io_wait", 3, 0, {io, events, timeout}});
}
VALUE rb_fiber_scheduler_io_wait_readable(VALUE scheduler, VALUE io) { return rb_fiber_scheduler_io_wait(scheduler, io, UINT2NUM(RUBY_IO_READABLE), rb_io_timeout(io)); }
VALUE rb_fiber_scheduler_io_wait_writable(VALUE scheduler, VALUE io) { return rb_fiber_scheduler_io_wait(scheduler, io, UINT2NUM(RUBY_IO_WRITABLE), rb_io_timeout(io)); }

#define TRANSFER(which) \
  VALUE rb_fiber_scheduler_io_##which(VALUE scheduler, VALUE io, VALUE buffer, size_t length, size_t offset) \
  { \
    return KNOWS(scheduler, "io_" #which) ? use(&(struct use){scheduler, io, "io_" #which, 4, 0, {io, buffer, SIZET2NUM(length), SIZET2NUM(offset)}}) : Qundef; \
  }
#define TRANSFER_AT(which) \
  VALUE rb_fiber_scheduler_io_##which(VALUE scheduler, VALUE io, rb_off_t from, VALUE buffer, size_t length, size_t offset) \
  { \
    return KNOWS(scheduler, "io_" #which) ? use(&(struct use){scheduler, io, "io_" #which, 5, 0, {io, buffer, OFFT2NUM(from), SIZET2NUM(length), SIZET2NUM(offset)}}) : Qundef; \
  }
TRANSFER(read)
TRANSFER(write)
TRANSFER_AT(pread)
TRANSFER_AT(pwrite)

/* The same with memory of C, which the buffer has only until then */
#define WITH_BUFFER(memory, size, flags, call) \
  VALUE buffer = rb_io_buffer_new((void *)memory, size, flags), result = call; \
  rb_io_buffer_free_locked(buffer); \
  return result;
VALUE rb_fiber_scheduler_io_read_memory(VALUE scheduler, VALUE io, void *p, size_t size, size_t length)
{
  WITH_BUFFER(p, size, RB_IO_BUFFER_LOCKED, rb_fiber_scheduler_io_read(scheduler, io, buffer, length, 0))
}
VALUE rb_fiber_scheduler_io_write_memory(VALUE scheduler, VALUE io, const void *p, size_t size, size_t length)
{
  WITH_BUFFER(p, size, RB_IO_BUFFER_LOCKED | RB_IO_BUFFER_READONLY, rb_fiber_scheduler_io_write(scheduler, io, buffer, length, 0))
}
VALUE rb_fiber_scheduler_io_pread_memory(VALUE scheduler, VALUE io, rb_off_t from, void *p, size_t size, size_t length)
{
  WITH_BUFFER(p, size, RB_IO_BUFFER_LOCKED, rb_fiber_scheduler_io_pread(scheduler, io, from, buffer, length, 0))
}
VALUE rb_fiber_scheduler_io_pwrite_memory(VALUE scheduler, VALUE io, rb_off_t from, const void *p, size_t size, size_t length)
{
  WITH_BUFFER(p, size, RB_IO_BUFFER_LOCKED | RB_IO_BUFFER_READONLY, rb_fiber_scheduler_io_pwrite(scheduler, io, from, buffer, length, 0))
}

/* ---- a function of C that blocks, which a scheduler can run in another thread. Another extension than the one that made it may do that, so the struct has to stay as it is */

enum { QUEUED, STARTING, EXECUTING, COMPLETED, CANCELLED };
struct rb_fiber_scheduler_blocking_operation {
  void *(*function)(void *);
  void *data;
  rb_unblock_function_t *unblock;
  void *more;
  int flags;
  struct rb_fiber_scheduler_blocking_operation_state *state;
  int status, signal; /* what ends a call of the system */
#ifndef _WIN32
  pthread_t thread;
#endif
};
#define OPERATION "Fiber::Scheduler::BlockingOperation"
static const rb_data_type_t operation_type = {OPERATION, {NULL, RUBY_DEFAULT_FREE, NULL}, NULL, NULL, RUBY_TYPED_FREE_IMMEDIATELY};

rb_fiber_scheduler_blocking_operation_t *rb_fiber_scheduler_blocking_operation_extract(VALUE self)
{
  if (!RB_TYPE_P(self, T_DATA) || !RTYPEDDATA_P(self) || strcmp(RTYPEDDATA_TYPE(self)->wrap_struct_name, OPERATION))
    rb_raise(rb_eTypeError, "wrong argument type %"PRIsVALUE" (expected "OPERATION")", rb_obj_class(self));
  return RTYPEDDATA_GET_DATA(self);
}
static int change_status(rb_fiber_scheduler_blocking_operation_t *o, int from, int to)
{
  return __atomic_compare_exchange_n(&o->status, &from, to, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
}
static VALUE call_operation(VALUE self)
{
  rb_fiber_scheduler_blocking_operation_t *o = rb_fiber_scheduler_blocking_operation_extract(self);
  if (o->status != QUEUED) rb_raise(rb_eRuntimeError, "Blocking operation has already been executed!");
  if (!o->function) rb_raise(rb_eRuntimeError, "Blocking operation has no function to execute!");
  if (!o->state) rb_raise(rb_eRuntimeError, "Blocking operation has no result object!");
#ifndef _WIN32
  o->thread = pthread_self();
#endif
  o->status = EXECUTING;
  void *result = rb_nogvl(o->function, o->data, o->unblock, o->more, o->flags);
  o->state->result = result;
  o->state->saved_errno = rb_errno();
  o->status = COMPLETED;
  return Qnil;
}
/* Runs in any thread, without the lock */
int rb_fiber_scheduler_blocking_operation_execute(rb_fiber_scheduler_blocking_operation_t *o)
{
  if (!o || !o->function || !o->state) return -1;
  if (!change_status(o, QUEUED, STARTING)) return -1;
#ifndef _WIN32
  o->thread = pthread_self();
#endif
  __atomic_store_n(&o->status, EXECUTING, __ATOMIC_SEQ_CST);
  o->state->result = o->function(o->data);
  o->state->saved_errno = rb_errno();
  if (change_status(o, EXECUTING, COMPLETED)) return 0;
  o->state->saved_errno = EINTR;
  return -1;
}
int rb_fiber_scheduler_blocking_operation_cancel(rb_fiber_scheduler_blocking_operation_t *o)
{
  if (!o) return -1;
  if (change_status(o, QUEUED, CANCELLED)) return 0;
  while (__atomic_load_n(&o->status, __ATOMIC_SEQ_CST) == STARTING) {} /* it is about to say which thread it is in */
  if (!change_status(o, EXECUTING, CANCELLED)) return 0;
  if (o->unblock && o->unblock != RUBY_UBF_IO) o->unblock(o->more);
#ifndef _WIN32
  else if (o->unblock) pthread_kill(o->thread, o->signal);
#endif
  return 1;
}
VALUE rb_fiber_scheduler_blocking_operation_wait(VALUE scheduler, void *(*f)(void *), void *data, rb_unblock_function_t *unblock, void *more, int flags,
                                                 struct rb_fiber_scheduler_blocking_operation_state *state)
{
#ifdef BOULE_IL /* an extension that is machine code cannot call functions of IL */
  return Qundef;
#else
  static VALUE class;
  if (!KNOWS(scheduler, "blocking_operation_wait")) return Qundef;
  if (!class) {
    class = rb_class_new(rb_cObject);
    rb_gc_register_mark_object(class);
    rb_undef_alloc_func(class);
    rb_define_method(class, "call", (void *)call_operation, 0);
  }
  rb_fiber_scheduler_blocking_operation_t *o;
  VALUE self = TypedData_Make_Struct(class, rb_fiber_scheduler_blocking_operation_t, &operation_type, o);
  *o = (rb_fiber_scheduler_blocking_operation_t){f, data, unblock, more, flags, state, QUEUED, unblock == RUBY_UBF_IO ? boule_wake_signal() : 0};
  VALUE result = CALL(scheduler, "blocking_operation_wait", 1, self);
  int status = __atomic_load_n(&o->status, __ATOMIC_SEQ_CST);
  o->function = NULL; /* what it would use is gone from now on */
  o->state = NULL;
  o->data = o->more = NULL;
  o->unblock = NULL;
  RB_GC_GUARD(self);
  return status == QUEUED ? Qundef : result;
#endif
}

/* ---- IO::Buffer */

VALUE rb_io_buffer_new(void *base, size_t size, enum rb_io_buffer_flags flags) { return boule_buffer_new(base, size, flags); }
VALUE rb_io_buffer_map(VALUE io, size_t size, rb_off_t offset, enum rb_io_buffer_flags flags)
{
  return CALL(rb_cIOBuffer, "map", 4, io, SIZET2NUM(size), OFFT2NUM(offset), INT2NUM(flags));
}
VALUE rb_io_buffer_lock(VALUE self)
{
  if (!boule_buffer_lock(self, 1)) rb_raise(boule_buffer_locked_error(), "Buffer already locked!");
  return self;
}
int rb_io_buffer_try_unlock(VALUE self) { return boule_buffer_lock(self, 0); }
VALUE rb_io_buffer_unlock(VALUE self)
{
  if (!boule_buffer_lock(self, 0)) rb_raise(boule_buffer_locked_error(), "Buffer not locked!");
  return self;
}
VALUE rb_io_buffer_free(VALUE self) { return CALL(self, "free", 0); }
VALUE rb_io_buffer_free_locked(VALUE self) { return rb_io_buffer_free(rb_io_buffer_unlock(self)); }

static int bytes_of(VALUE self, int use, const void **base, size_t *size)
{
  long long n;
  int flags = boule_buffer_bytes(self, use, base, &n);
  *size = n;
  return flags;
}
enum rb_io_buffer_flags rb_io_buffer_get_bytes(VALUE self, void **base, size_t *size) { return bytes_of(self, 0, (const void **)base, size); }
void rb_io_buffer_get_bytes_for_reading(VALUE self, const void **base, size_t *size) { bytes_of(self, 1, base, size); }
void rb_io_buffer_get_bytes_for_writing(VALUE self, void **base, size_t *size) { bytes_of(self, 2, (const void **)base, size); }

VALUE rb_io_buffer_transfer(VALUE self) { return CALL(self, "transfer", 0); }
void rb_io_buffer_resize(VALUE self, size_t size) { CALL(self, "resize", 1, SIZET2NUM(size)); }
void rb_io_buffer_clear(VALUE self, uint8_t value, size_t offset, size_t length) { CALL(self, "clear", 3, INT2FIX(value), SIZET2NUM(offset), SIZET2NUM(length)); }

#define MOVE(which) \
  VALUE rb_io_buffer_##which(VALUE self, VALUE io, size_t length, size_t offset) \
  { \
    VALUE scheduler = rb_fiber_scheduler_current(), result = NIL_P(scheduler) ? Qundef : rb_fiber_scheduler_io_##which(scheduler, rb_io_get_io(io), self, length, offset); \
    return RB_UNDEF_P(result) ? CALL(self, #which, 3, io, SIZET2NUM(length), SIZET2NUM(offset)) : result; \
  }
#define MOVE_AT(which) \
  VALUE rb_io_buffer_##which(VALUE self, VALUE io, rb_off_t from, size_t length, size_t offset) \
  { \
    VALUE scheduler = rb_fiber_scheduler_current(), result = NIL_P(scheduler) ? Qundef : rb_fiber_scheduler_io_##which(scheduler, rb_io_get_io(io), from, self, length, offset); \
    return RB_UNDEF_P(result) ? CALL(self, #which, 4, io, OFFT2NUM(from), SIZET2NUM(length), SIZET2NUM(offset)) : result; \
  }
MOVE(read)
MOVE(write)
MOVE_AT(pread)
MOVE_AT(pwrite)
