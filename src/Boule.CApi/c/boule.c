/* Compiled into every extension: what C# cannot provide, because it has a variable number of arguments, calls a function of C or is a variable. */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/thread.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#undef snprintf /* ruby.h has its own */

/* ---- the classes that have a variable */

#define CLASSES(X) \
  X(rb_mKernel, "Kernel") \
  X(rb_mComparable, "Comparable") \
  X(rb_mEnumerable, "Enumerable") \
  X(rb_mErrno, "Errno") \
  X(rb_mFileTest, "FileTest") \
  X(rb_mGC, "GC") \
  X(rb_mMath, "Math") \
  X(rb_mProcess, "Process") \
  X(rb_mWaitReadable, "IO::WaitReadable") \
  X(rb_mWaitWritable, "IO::WaitWritable") \
  X(rb_cBasicObject, "BasicObject") \
  X(rb_cObject, "Object") \
  X(rb_cArray, "Array") \
  X(rb_cBinding, "Binding") \
  X(rb_cClass, "Class") \
  X(rb_cDir, "Dir") \
  X(rb_cEncoding, "Encoding") \
  X(rb_cEnumerator, "Enumerator") \
  X(rb_cFalseClass, "FalseClass") \
  X(rb_cFile, "File") \
  X(rb_cComplex, "Complex") \
  X(rb_cFloat, "Float") \
  X(rb_cHash, "Hash") \
  X(rb_cIO, "IO") \
  X(rb_cInteger, "Integer") \
  X(rb_cMatch, "MatchData") \
  X(rb_cMethod, "Method") \
  X(rb_cModule, "Module") \
  X(rb_cRefinement, "Refinement") \
  X(rb_cNilClass, "NilClass") \
  X(rb_cNumeric, "Numeric") \
  X(rb_cProc, "Proc") \
  X(rb_cRandom, "Random") \
  X(rb_cRange, "Range") \
  X(rb_cRational, "Rational") \
  X(rb_cRegexp, "Regexp") \
  X(rb_cSet, "Set") \
  X(rb_cStat, "File::Stat") \
  X(rb_cString, "String") \
  X(rb_cStruct, "Struct") \
  X(rb_cSymbol, "Symbol") \
  X(rb_cThread, "Thread") \
  X(rb_cTime, "Time") \
  X(rb_cTrueClass, "TrueClass") \
  X(rb_cUnboundMethod, "UnboundMethod") \
  X(rb_eException, "Exception") \
  X(rb_eStandardError, "StandardError") \
  X(rb_eSystemExit, "SystemExit") \
  X(rb_eInterrupt, "Interrupt") \
  X(rb_eSignal, "SignalException") \
  X(rb_eArgError, "ArgumentError") \
  X(rb_eEOFError, "EOFError") \
  X(rb_eIndexError, "IndexError") \
  X(rb_eStopIteration, "StopIteration") \
  X(rb_eKeyError, "KeyError") \
  X(rb_eRangeError, "RangeError") \
  X(rb_eIOError, "IOError") \
  X(rb_eRuntimeError, "RuntimeError") \
  X(rb_eFrozenError, "FrozenError") \
  X(rb_eSecurityError, "SecurityError") \
  X(rb_eSystemCallError, "SystemCallError") \
  X(rb_eThreadError, "ThreadError") \
  X(rb_eTypeError, "TypeError") \
  X(rb_eZeroDivError, "ZeroDivisionError") \
  X(rb_eNotImpError, "NotImplementedError") \
  X(rb_eNoMemError, "NoMemoryError") \
  X(rb_eNoMethodError, "NoMethodError") \
  X(rb_eFloatDomainError, "FloatDomainError") \
  X(rb_eLocalJumpError, "LocalJumpError") \
  X(rb_eSysStackError, "SystemStackError") \
  X(rb_eRegexpError, "RegexpError") \
  X(rb_eEncodingError, "EncodingError") \
  X(rb_eEncCompatError, "Encoding::CompatibilityError") \
  X(rb_eNoMatchingPatternError, "NoMatchingPatternError") \
  X(rb_eNoMatchingPatternKeyError, "NoMatchingPatternKeyError") \
  X(rb_eScriptError, "ScriptError") \
  X(rb_eNameError, "NameError") \
  X(rb_eSyntaxError, "SyntaxError") \
  X(rb_eLoadError, "LoadError") \
  X(rb_eMathDomainError, "Math::DomainError") \

#define VARIABLE(name, constant) VALUE name;
CLASSES(VARIABLE)
VALUE rb_stdin, rb_stdout, rb_stderr; /* STDIN and so on, also if the program changes $stdout */

VALUE boule_constant(const char *path);

void boule_start(void)
{
#define LOOK_UP(name, constant) name = boule_constant(constant);
  CLASSES(LOOK_UP)
  LOOK_UP(rb_stdin, "STDIN") LOOK_UP(rb_stdout, "STDOUT") LOOK_UP(rb_stderr, "STDERR")
}

/* ---- calls from C# */

#define A1 a[0]
#define A2 A1, a[1]
#define A3 A2, a[2]
#define A4 A3, a[3]
#define A5 A4, a[4]
#define A6 A5, a[5]
#define A7 A6, a[6]
#define A8 A7, a[7]
#define A9 A8, a[8]
#define A10 A9, a[9]
#define A11 A10, a[10]
#define A12 A11, a[11]
#define A13 A12, a[12]
#define A14 A13, a[13]
#define A15 A14, a[14]
#define V1 VALUE
#define V2 V1, VALUE
#define V3 V2, VALUE
#define V4 V3, VALUE
#define V5 V4, VALUE
#define V6 V5, VALUE
#define V7 V6, VALUE
#define V8 V7, VALUE
#define V9 V8, VALUE
#define V10 V9, VALUE
#define V11 V10, VALUE
#define V12 V11, VALUE
#define V13 V12, VALUE
#define V14 V13, VALUE
#define V15 V14, VALUE
#define WITH(n) case n: return ((VALUE (*)(VALUE, V##n))f)(self, A##n);

VALUE boule_call_method(void *f, int arity, int argc, const VALUE *a, VALUE self)
{
  switch (arity) {
    case -2: return ((VALUE (*)(VALUE, VALUE))f)(self, a[0]);
    case -1: return ((VALUE (*)(int, const VALUE *, VALUE))f)(argc, a, self);
    case 0: return ((VALUE (*)(VALUE))f)(self);
    WITH(1) WITH(2) WITH(3) WITH(4) WITH(5) WITH(6) WITH(7) WITH(8) WITH(9) WITH(10) WITH(11) WITH(12) WITH(13) WITH(14) WITH(15)
  }
  return Qnil;
}

VALUE boule_call_block(rb_block_call_func_t f, VALUE yielded, VALUE data, int argc, const VALUE *argv, VALUE block)
{
  return f(yielded, data, argc, argv, block);
}

void boule_call_data(void (*f)(void *), void *data) { f(data); }

void boule_call_init(void (*f)(void)) { f(); }

/* ---- functions with a variable number of arguments */

#undef rb_funcall
VALUE rb_funcall(VALUE receiver, ID method, int n, ...)
{
  VALUE *a = ALLOCA_N(VALUE, n + 1);
  va_list l;
  va_start(l, n);
  for (int i = 0; i < n; i++)
    a[i] = va_arg(l, VALUE);
  va_end(l);
  return rb_funcallv(receiver, method, n, a);
}

#undef rb_ary_new_from_args
VALUE rb_ary_new_from_args(long n, ...)
{
  VALUE all = rb_ary_new_capa(n);
  va_list l;
  va_start(l, n);
  for (long i = 0; i < n; i++)
    rb_ary_push(all, va_arg(l, VALUE));
  va_end(l);
  return all;
}

#undef rb_yield_values
VALUE rb_yield_values(int n, ...)
{
  VALUE *a = ALLOCA_N(VALUE, n + 1);
  va_list l;
  va_start(l, n);
  for (int i = 0; i < n; i++)
    a[i] = va_arg(l, VALUE);
  va_end(l);
  return rb_yield_values2(n, a);
}

void boule_str_add(VALUE s, VALUE t, long width, long most);

/* printf, and %"PRIsVALUE" for to_s of an object, with + for inspect */
VALUE rb_vsprintf(const char *format, va_list l)
{
  VALUE s = rb_str_new(0, 0);
  for (const char *p = format; *p;) {
    size_t plain = strcspn(p, "%");
    if (plain) {
      rb_str_cat(s, p, plain);
      p += plain;
      continue;
    }
    char spec[64], small[128];
    int n = 0, longs = 0;
    spec[n++] = *p++;
    while (*p && strchr("-+ #0123456789.*'", *p) && n < 40) {
      if (*p == '*')
        n += snprintf(spec + n, sizeof spec - n, "%d", va_arg(l, int));
      else
        spec[n++] = *p;
      p++;
    }
    for (; *p && strchr("hlqjzt", *p); p++) {
      if (*p != 'h')
        longs++;
      if (n < 60)
        spec[n++] = *p;
    }
    char c = *p;
    if (!c)
      break;
    p++;
    spec[n++] = c;
    spec[n] = 0;
    if (c == 'i' && *p == '\v') {
      p++;
      VALUE v = va_arg(l, VALUE), t = strchr(spec, '+') ? rb_inspect(v) : rb_obj_as_string(v);
      const char *dot = strchr(spec, '.'), *digits = spec + 1 + strspn(spec + 1, "-+ #0");
      long width = labs(atol(digits));
      if (strchr(spec, '-') && !(dot && strchr(spec, '-') > dot))
        width = -width;
      boule_str_add(s, t, width, dot ? atol(dot + 1) : -1);
      continue;
    }
    va_list again;
    va_copy(again, l);
    char *to = small;
    size_t room = sizeof small;
    int size;
    for (;;) {
      switch (c) {
        case 'd': case 'i': case 'u': case 'x': case 'X': case 'o': case 'c':
          size = longs ? snprintf(to, room, spec, va_arg(l, long)) : snprintf(to, room, spec, va_arg(l, int));
          break;
        case 'e': case 'E': case 'f': case 'F': case 'g': case 'G': case 'a': case 'A':
          size = snprintf(to, room, spec, va_arg(l, double));
          break;
        case 's': case 'p':
          size = snprintf(to, room, spec, va_arg(l, void *));
          break;
        default:
          size = snprintf(to, room, "%%");
      }
      if (size < (int)room)
        break;
      va_end(l);
      va_copy(l, again);
      to = ruby_xmalloc(room = size + 1);
    }
    va_end(again);
    if (size > 0)
      rb_str_cat(s, to, size);
    if (to != small)
      ruby_xfree(to);
  }
  return s;
}

VALUE rb_sprintf(const char *format, ...)
{
  va_list l;
  va_start(l, format);
  VALUE s = rb_vsprintf(format, l);
  va_end(l);
  return s;
}

void rb_raise(VALUE class, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  VALUE s = rb_vsprintf(format, l);
  va_end(l);
  rb_exc_raise(rb_exc_new_str(class, s));
}

/* ---- encodings. Boule has numbers for them, in the same way as CRuby */

const char *boule_enc_name(int index);
int boule_enc_lengths(int index);
static OnigEncodingType encodings[256];

static rb_encoding *encoding(int i)
{
  if (i < 0 || i >= 256)
    return 0;
  if (!encodings[i].name) {
    encodings[i].ruby_encoding_index = i;
    int lengths = boule_enc_lengths(i);
    encodings[i].min_enc_len = lengths >> 8;
    encodings[i].max_enc_len = lengths & 255;
    encodings[i].name = boule_enc_name(i);
  }
  return &encodings[i];
}

#undef rb_ascii8bit_encindex
#undef rb_utf8_encindex
#undef rb_usascii_encindex
#undef rb_enc_str_new
#undef rb_enc_str_new_static
#undef rb_utf8_str_new
#undef rb_utf8_str_new_cstr
#undef rb_utf8_str_new_static
int rb_ascii8bit_encindex(void) { return 0; }
int rb_utf8_encindex(void) { return 1; }
int rb_usascii_encindex(void) { return 2; }
rb_encoding *rb_ascii8bit_encoding(void) { return encoding(0); }
rb_encoding *rb_utf8_encoding(void) { return encoding(1); }
rb_encoding *rb_usascii_encoding(void) { return encoding(2); }
rb_encoding *rb_enc_from_index(int i) { return encoding(i); }
rb_encoding *rb_enc_get(VALUE o) { return encoding(rb_enc_get_index(o)); }
VALUE rb_enc_associate(VALUE o, rb_encoding *e) { return rb_enc_associate_index(o, rb_enc_to_index(e)); }
#undef rb_enc_to_index
int rb_enc_to_index(rb_encoding *e) { return e ? e->ruby_encoding_index : 0; }
VALUE rb_enc_str_new(const char *p, long n, rb_encoding *e) { return rb_enc_associate(rb_str_new(p, n), e); }
VALUE rb_enc_str_new_static(const char *p, long n, rb_encoding *e) { return rb_enc_str_new(p, n, e); }
VALUE rb_utf8_str_new(const char *p, long n) { return rb_enc_str_new(p, n, encoding(1)); }
VALUE rb_utf8_str_new_static(const char *p, long n) { return rb_utf8_str_new(p, n); }
VALUE rb_utf8_str_new_cstr(const char *p) { return rb_utf8_str_new(p, strlen(p)); }

/* ---- the GVL */

void boule_leave(void);
void boule_return(void);

void *rb_thread_call_without_gvl(void *(*f)(void *), void *data, rb_unblock_function_t *unblock, void *more)
{
  boule_leave();
  void *result = f(data);
  boule_return();
  return result;
}

void *rb_thread_call_with_gvl(void *(*f)(void *), void *data)
{
  boule_return();
  void *result = f(data);
  boule_leave();
  return result;
}

/* ---- what CRuby has as a macro as well, or as another name */

#undef rb_ary_new
#undef rb_str_new_cstr
#undef rb_str_new_static
#undef rb_string_value_cstr
#undef rb_define_method
#undef rb_define_private_method
#undef rb_define_protected_method
#undef rb_define_singleton_method
#undef rb_define_module_function
#undef rb_define_global_function
#undef rb_intern
#undef rb_intern2
#undef rb_str_cat_cstr

VALUE rb_ary_new(void) { return rb_ary_new_capa(0); }
VALUE rb_str_new_static(const char *p, long n) { return rb_str_new(p, n); }
VALUE rb_str_new_cstr(const char *p) { return rb_str_new(p, strlen(p)); }
ID rb_intern(const char *p) { return rb_intern2(p, strlen(p)); }
void rb_ext_ractor_safe(bool safe) {}

char *rb_string_value_cstr(volatile VALUE *v)
{
  char *p = rb_string_value_ptr(v);
  if (memchr(p, 0, RSTRING_LEN(*v)))
    rb_raise(rb_eArgError, "string contains null byte");
  return p;
}

long rb_fix2int(VALUE v) { return rb_num2int(v); }

enum { PUBLIC, PRIVATE, PROTECTED };
void boule_define(VALUE module, const char *name, void *f, int arity, int visibility);

void rb_define_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { boule_define(k, n, (void *)f, arity, PUBLIC); }
void rb_define_private_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { boule_define(k, n, (void *)f, arity, PRIVATE); }
void rb_define_protected_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { boule_define(k, n, (void *)f, arity, PROTECTED); }
void rb_define_singleton_method(VALUE o, const char *n, VALUE (*f)(ANYARGS), int arity) { boule_define(rb_singleton_class(o), n, (void *)f, arity, PUBLIC); }

void rb_define_module_function(VALUE m, const char *n, VALUE (*f)(ANYARGS), int arity)
{
  rb_define_private_method(m, n, f, arity);
  rb_define_singleton_method(m, n, f, arity);
}

void rb_define_global_function(const char *n, VALUE (*f)(ANYARGS), int arity) { rb_define_module_function(rb_mKernel, n, f, arity); }
