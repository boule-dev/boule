/* What profilers use, called by profile_test.rb. Only the test with a timer is not for IL, which no signal reaches */
#include <ruby.h>
#include <ruby/debug.h>
#include <ruby/thread.h>
#include <signal.h>
#include <string.h>
#ifndef _WIN32
#include <pthread.h>
#include <sys/time.h>
#endif

#define MOST 200
static VALUE described(int n, VALUE *frames, int *lines)
{
  VALUE all = rb_ary_new();
  for (int i = 0; i < n; i++) {
    VALUE f = frames[i], a = rb_ary_new();
    rb_ary_push(a, rb_profile_frame_path(f));
    rb_ary_push(a, rb_profile_frame_absolute_path(f));
    rb_ary_push(a, rb_profile_frame_label(f));
    rb_ary_push(a, rb_profile_frame_base_label(f));
    rb_ary_push(a, rb_profile_frame_full_label(f));
    rb_ary_push(a, rb_profile_frame_first_lineno(f));
    rb_ary_push(a, rb_profile_frame_classpath(f));
    rb_ary_push(a, rb_profile_frame_singleton_method_p(f));
    rb_ary_push(a, rb_profile_frame_method_name(f));
    rb_ary_push(a, rb_profile_frame_qualified_method_name(f));
    rb_ary_push(a, INT2NUM(lines[i]));
    rb_ary_push(all, a);
  }
  return all;
}
static VALUE frames(VALUE self, VALUE start, VALUE limit)
{
  VALUE all[MOST];
  int lines[MOST], n = rb_profile_frames(NUM2INT(start), NUM2INT(limit), all, lines);
  return described(n, all, lines);
}
static VALUE thread_frames(VALUE self, VALUE thread)
{
  VALUE all[MOST];
  int lines[MOST], n = rb_profile_thread_frames(thread, 0, MOST, all, lines);
  return described(n, all, lines);
}
/* The address of the frame of the method that calls this, which has to stay the same */
static VALUE first_frame(VALUE self)
{
  VALUE all[3];
  int n = rb_profile_frames(0, 3, all, NULL);
  for (int i = 0; i < n; i++)
    if (rb_str_equal(rb_profile_frame_full_label(all[i]), rb_str_new_cstr("ProfileTest.first_frame")) != Qtrue) continue;
    else return ULL2NUM(all[i + 1]);
  return n ? ULL2NUM(all[0]) : Qnil;
}

static int ran[3];
static VALUE seen;
static void job(void *data) { ran[(intptr_t)data]++; }
static void job2(void *data) { ran[(intptr_t)data]++; rb_ary_push(seen, INT2FIX(2)); }
static void raising(void *data) { rb_ary_push(seen, INT2FIX(3)); rb_raise(rb_eRuntimeError, "lost"); }
static rb_postponed_job_handle_t handles[3];
static VALUE prepare(VALUE self)
{
  handles[0] = rb_postponed_job_preregister(0, job, (void *)0);
  handles[1] = rb_postponed_job_preregister(0, job2, (void *)1);
  handles[2] = rb_postponed_job_preregister(0, raising, NULL);
  return rb_ary_new_from_args(3, handles[0] == rb_postponed_job_preregister(0, job, (void *)0) ? Qtrue : Qfalse, handles[0] != handles[1] ? Qtrue : Qfalse, seen);
}
static VALUE trigger(VALUE self, VALUE i) { rb_postponed_job_trigger(handles[NUM2INT(i)]); return INT2NUM(ran[0]); }
static VALUE counts(VALUE self) { return rb_ary_new_from_args(3, INT2NUM(ran[0]), INT2NUM(ran[1]), rb_ary_dup(seen)); }
static VALUE register_jobs(VALUE self)
{
  int a = rb_postponed_job_register(0, job, (void *)0), b = rb_postponed_job_register_one(0, job2, (void *)1);
  return rb_ary_new_from_args(2, INT2NUM(a), INT2NUM(b));
}

/* Jobs that call a Proc */
static VALUE procs;
static rb_postponed_job_handle_t calling[3];
static int depth, deepest;
static VALUE call_proc(VALUE i) { return rb_funcall(rb_ary_entry(procs, FIX2INT(i)), rb_intern("call"), 0); }
static VALUE one_less(VALUE none) { depth--; return Qnil; }
static void calls(int i)
{
  if (++depth > deepest) deepest = depth;
  rb_ensure(call_proc, INT2FIX(i), one_less, Qnil);
}
static void calls_0(void *none) { calls(0); }
static void calls_1(void *none) { calls(1); }
static void calls_2(void *none) { calls(2); }
static VALUE set_jobs(int argc, VALUE *argv, VALUE self)
{
  static const rb_postponed_job_func_t all[] = {calls_0, calls_1, calls_2};
  procs = rb_ary_new_from_values(argc, argv);
  for (int i = 0; i < 3; i++) calling[i] = rb_postponed_job_preregister(0, all[i], NULL);
  deepest = 0;
  return Qnil;
}
static VALUE call_jobs(int argc, VALUE *argv, VALUE self)
{
  for (int i = 0; i < argc; i++) rb_postponed_job_trigger(calling[NUM2INT(argv[i])]);
  return Qnil;
}
static VALUE how_deep(VALUE self) { return INT2FIX(deepest); }

static VALUE native_p(VALUE self) { return ruby_native_thread_p() ? Qtrue : Qfalse; }
static VALUE fiber_body(VALUE none, VALUE body, int argc, const VALUE *argv, VALUE block) { return rb_funcall(body, rb_intern("call"), 0); }
static VALUE fiber(VALUE self, VALUE body) { return rb_fiber_new(fiber_body, body); }

/* An object that takes a while to free */
static volatile int freed;
static void free_slowly(void *data)
{
  for (volatile int i = 0; i < 20000; i++) {}
  freed++;
  xfree(data);
}
static const rb_data_type_t slow_type = {"slow", {NULL, free_slowly, NULL}, NULL, NULL, 0};
static VALUE slow_object(VALUE self) { return TypedData_Wrap_Struct(rb_cObject, &slow_type, ALLOC(int)); }
static VALUE freed_objects(VALUE self) { return INT2NUM(freed); }

/* A small profiler: a timer whose handler wants a job, which counts the innermost frames */
static VALUE samples;
static VALUE state, sweeping, marking;
static volatile int signals, in_ruby, in_gc, with_state;
static rb_postponed_job_handle_t sampling;
static void sample(void *data)
{
  VALUE all[MOST];
  int n = rb_profile_frames(0, MOST, all, NULL);
  for (int i = 0; i < n; i++) {
    int before = 0; /* a block of the same method, or a call of itself */
    while (all[before] != all[i]) before++;
    if (before < i) continue;
    VALUE name = rb_profile_frame_full_label(all[i]), count = rb_hash_lookup2(samples, name, INT2FIX(0));
    rb_hash_aset(samples, name, LONG2FIX(FIX2LONG(count) + 1));
  }
}
#ifdef _WIN32
static VALUE start(VALUE self, VALUE us) { return Qnil; }
static VALUE stop(VALUE self) { return Qnil; }
#else
static pthread_t sampled;
static void on_timer(int signal)
{
  signals++;
  if (rb_during_gc()) { /* stackprof asks this as well */
    VALUE now = rb_gc_latest_gc_info(state);
    in_gc++;
    if (now == sweeping || now == marking) with_state++;
  }
  if (!ruby_native_thread_p()) { /* as stackprof does: Boule has other threads, too, which can get the signal */
    pthread_kill(sampled, signal);
    return;
  }
  in_ruby++;
  rb_postponed_job_trigger(sampling);
}
static VALUE start(VALUE self, VALUE us)
{
  struct sigaction how = {0};
  how.sa_handler = on_timer;
  how.sa_flags = SA_RESTART;
  sampled = pthread_self();
  sigaction(SIGALRM, &how, NULL);
  samples = rb_hash_new();
  sampling = rb_postponed_job_preregister(0, sample, NULL);
  struct itimerval t = {{0, NUM2INT(us)}, {0, NUM2INT(us)}};
  setitimer(ITIMER_REAL, &t, NULL);
  return Qnil;
}
static VALUE stop(VALUE self)
{
  struct itimerval none = {{0}};
  setitimer(ITIMER_REAL, &none, NULL);
  signal(SIGALRM, SIG_IGN);
  VALUE all = rb_ary_new_from_args(5, samples, INT2NUM(signals), INT2NUM(in_ruby), INT2NUM(in_gc), INT2NUM(with_state));
  signals = in_ruby = in_gc = with_state = 0;
  return all;
}
#endif

static rb_internal_thread_specific_key_t key;
static VALUE specific(VALUE self, VALUE thread, VALUE v)
{
  void *before = rb_internal_thread_specific_get(thread, key);
  rb_internal_thread_specific_set(thread, key, (void *)NUM2LONG(v));
  return rb_ary_new_from_args(2, LONG2NUM((long)before), LONG2NUM((long)rb_internal_thread_specific_get(thread, key)));
}
static VALUE yield_undef(VALUE self) { return rb_yield(Qundef); }

void Init_profile_test(void)
{
  rb_global_variable(&seen);
  rb_global_variable(&samples);
  rb_global_variable(&procs);
  seen = rb_ary_new();
  state = ID2SYM(rb_intern("state"));
  rb_gc_latest_gc_info(state); /* the first time, CRuby makes objects */
  sweeping = ID2SYM(rb_intern("sweeping"));
  marking = ID2SYM(rb_intern("marking"));
  key = rb_internal_thread_specific_key_create();
  VALUE m = rb_define_module("ProfileTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(frames, 2) F(thread_frames, 1) F(first_frame, 0) F(prepare, 0) F(trigger, 1) F(counts, 0) F(register_jobs, 0) F(start, 1) F(stop, 0) F(specific, 2) F(yield_undef, 0)
  F(set_jobs, -1) F(call_jobs, -1) F(how_deep, 0) F(native_p, 0) F(fiber, 1) F(slow_object, 0) F(freed_objects, 0)
}
