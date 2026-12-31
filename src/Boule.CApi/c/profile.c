/* What profilers use. The functions that they call in the handlers of signals are only C, since .NET does not survive a call from there. Part of boule.c */

#include <ruby/debug.h>
#ifdef __linux__
#include <sys/syscall.h>
#endif

#if defined(BOULE_IL) || defined(_WIN32)
#define HAS_SIGNALS 0 /* that reach this code */
static void find_shared(void) {}
#else
#define HAS_SIGNALS 1

/* SharedMemory in C# */
#define SHARED_LENGTH 512
long long *boule_shared(void);
static long long *shared;
static void find_shared(void)
{
  boule_sym_none = ID2SYM(rb_intern("none"));
  boule_sym_sweeping = ID2SYM(rb_intern("sweeping"));
  boule_sym_state = ID2SYM(rb_intern("state"));
  shared = boule_shared();
}

/* What C# has as NativeId of a thread */
static long long own_number(void)
{
#ifdef __APPLE__
  uint64_t n = 0;
  pthread_threadid_np(NULL, &n);
  return n;
#else
  return syscall(SYS_gettid);
#endif
}

int rb_during_gc(void)
{
  long long freeing = shared ? __atomic_load_n(shared, __ATOMIC_ACQUIRE) : 0;
  return freeing && freeing == own_number();
}
int ruby_native_thread_p(void)
{
  long long own = own_number();
  for (long long *part = shared; part; part = (long long *)__atomic_load_n(part + 1, __ATOMIC_ACQUIRE))
    for (int i = 2; i < SHARED_LENGTH; i++)
      if (__atomic_load_n(part + i, __ATOMIC_ACQUIRE) == own) return 1;
  return 0;
}
#endif

/* ---- jobs, which a thread runs as soon as it looks for interrupts */

#define MOST_JOBS 32 /* as in CRuby */
int boule_add_jobs(void (*run)(void *));
void boule_want_jobs(int number, long long thread);
static struct { rb_postponed_job_func_t f; void *data; int wanted; } jobs[MOST_JOBS];
static int job_count, job_number;

static void run_jobs(void *none)
{
  for (int i = __atomic_load_n(&job_count, __ATOMIC_ACQUIRE); i-- > 0;)
    if (__atomic_exchange_n(&jobs[i].wanted, 0, __ATOMIC_ACQ_REL)) jobs[i].f(jobs[i].data); /* if one raises an error, boule_want_jobs comes for the others */
}

#if HAS_SIGNALS
/* A handler can only write to a pipe. This thread reads that, and tells .NET */
static int bell[2];
static void *listen_for_jobs(void *none)
{
  long long thread;
  ssize_t n;
  while ((n = read(bell[0], &thread, sizeof thread)) == sizeof thread || (n < 0 && rb_errno() == EINTR))
    if (n > 0) boule_want_jobs(job_number, thread);
  return NULL;
}
static void start_listening(void)
{
  pthread_t thread;
  pthread_attr_t how;
  sigset_t all, before;
  if (rb_cloexec_pipe(bell)) rb_sys_fail("pipe");
  rb_update_max_fd(bell[0]);
  rb_update_max_fd(bell[1]);
  fcntl(bell[0], F_SETFL, 0); /* rb_cloexec_pipe makes both not wait, which only a handler needs */
  fcntl(bell[1], F_SETFL, O_NONBLOCK);
  sigfillset(&all);
  pthread_sigmask(SIG_BLOCK, &all, &before); /* it is not to be the one that gets them */
  pthread_attr_init(&how);
  pthread_attr_setdetachstate(&how, PTHREAD_CREATE_DETACHED);
  int error = pthread_create(&thread, &how, listen_for_jobs, NULL);
  pthread_attr_destroy(&how);
  pthread_sigmask(SIG_SETMASK, &before, NULL);
  if (error) rb_syserr_fail(error, "pthread_create");
}
#endif

static int job_of(rb_postponed_job_func_t f)
{
  for (int i = 0; i < __atomic_load_n(&job_count, __ATOMIC_ACQUIRE); i++)
    if (jobs[i].f == f) return i;
  return -1;
}
rb_postponed_job_handle_t rb_postponed_job_preregister(unsigned int flags, rb_postponed_job_func_t f, void *data)
{
  int i = job_of(f);
  if (i < 0) {
    if (job_count == MOST_JOBS) return POSTPONED_JOB_HANDLE_INVALID;
    if (!job_count) {
      job_number = boule_add_jobs(run_jobs);
#if HAS_SIGNALS
      start_listening();
#endif
    }
    i = job_count;
    jobs[i].f = f;
    __atomic_store_n(&job_count, i + 1, __ATOMIC_RELEASE);
  }
  jobs[i].data = data;
  return i;
}
void rb_postponed_job_trigger(rb_postponed_job_handle_t job)
{
  if (job >= (unsigned int)job_count) rb_bug("rb_postponed_job_trigger: there is no job %u", job);
  __atomic_store_n(&jobs[job].wanted, 1, __ATOMIC_RELEASE);
#if HAS_SIGNALS
  int error = rb_errno();
  long long thread = own_number();
  if (write(bell[1], &thread, sizeof thread)) rb_errno_set(error); /* if the pipe is full, it will be read soon anyway */
#else
  boule_want_jobs(job_number, 0);
#endif
}
/* A handler can only call these two if the function was there before */
int rb_postponed_job_register(unsigned int flags, rb_postponed_job_func_t f, void *data)
{
  rb_postponed_job_handle_t job = rb_postponed_job_preregister(flags, f, data);
  if (job == POSTPONED_JOB_HANDLE_INVALID) return 0;
  rb_postponed_job_trigger(job);
  return 1;
}
int rb_postponed_job_register_one(unsigned int flags, rb_postponed_job_func_t f, void *data) { return rb_postponed_job_register(flags, f, data); }

/* ---- frames. The numbers are those of boule_profile_frame */

VALUE boule_profile_frame(VALUE frame, int what);
VALUE rb_profile_frame_path(VALUE frame) { return boule_profile_frame(frame, 0); }
VALUE rb_profile_frame_absolute_path(VALUE frame) { return boule_profile_frame(frame, 1); }
VALUE rb_profile_frame_label(VALUE frame) { return boule_profile_frame(frame, 2); }
VALUE rb_profile_frame_base_label(VALUE frame) { return boule_profile_frame(frame, 3); }
VALUE rb_profile_frame_full_label(VALUE frame) { return boule_profile_frame(frame, 4); }
VALUE rb_profile_frame_first_lineno(VALUE frame) { return boule_profile_frame(frame, 5); }
VALUE rb_profile_frame_classpath(VALUE frame) { return boule_profile_frame(frame, 6); }
VALUE rb_profile_frame_singleton_method_p(VALUE frame) { return boule_profile_frame(frame, 7); }
VALUE rb_profile_frame_method_name(VALUE frame) { return boule_profile_frame(frame, 8); }
VALUE rb_profile_frame_qualified_method_name(VALUE frame) { return boule_profile_frame(frame, 9); }
