/* Compiled into every extension: what C# cannot provide, because it has a variable number of arguments, calls a function of C or is a variable. */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/thread.h>
#include <ruby/vm.h>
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
static void flush(ruby_vm_t *vm) { fflush(0); }

void boule_start(void)
{
#define LOOK_UP(name, constant) name = boule_constant(constant);
  CLASSES(LOOK_UP)
  LOOK_UP(rb_stdin, "STDIN") LOOK_UP(rb_stdout, "STDOUT") LOOK_UP(rb_stderr, "STDERR")
  ruby_vm_at_exit(flush); /* what printf still has */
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


/* Calls a function whatever arguments and result it has: those that are too many are left out, and missing ones are 0, as on a real machine. There is an
   empty function of each type to compare with, since only Rilica's table knows the type of f. */
#ifdef BOULE_NATIVE /* the machine does as is said above by itself */
#define boule_same_type(f, g) 1
#else
int boule_same_type(void *f, void *g);
#endif
#define TYPES(X) \
  X(0, (void), ()) \
  X(1, (VALUE x), (a[0])) \
  X(2, (VALUE x, VALUE y), (a[0], a[1])) \
  X(3, (VALUE x, VALUE y, VALUE z), (a[0], a[1], a[2])) \
  X(4, (VALUE x, VALUE y, VALUE z, VALUE u), (a[0], a[1], a[2], a[3])) \
  X(5, (VALUE x, VALUE y, VALUE z, VALUE u, VALUE v), (a[0], a[1], a[2], a[3], a[4])) \
  X(6, (VALUE x, VALUE y, VALUE z, VALUE u, VALUE v, VALUE w), (a[0], a[1], a[2], a[3], a[4], a[5])) \
  X(int, (int x), ((int)a[0])) \
  X(st, (VALUE x, VALUE y, VALUE z, int u), (a[0], a[1], a[2], (int)a[3])) \
  X(block3, (VALUE x, VALUE y, int n), (a[0], a[1], (int)a[2])) \
  X(block4, (VALUE x, VALUE y, int n, const VALUE *v), (a[0], a[1], (int)a[2], (const VALUE *)a[3])) \
  X(block5, (VALUE x, VALUE y, int n, const VALUE *v, VALUE b), (a[0], a[1], (int)a[2], (const VALUE *)a[3], a[4])) \
  X(method2, (int n, const VALUE *v), ((int)a[0], (const VALUE *)a[1])) \
  X(method3, (int n, const VALUE *v, VALUE s), ((int)a[0], (const VALUE *)a[1], a[2]))
#define EMPTY_ONES(name, parameters, arguments) \
  static VALUE value_##name parameters { return 0; } \
  static int int_##name parameters { return 0; } \
  static void void_##name parameters {}
TYPES(EMPTY_ONES)

VALUE boule_call_any(void *f, int n, const VALUE *given)
{
  VALUE a[6] = {0};
  for (int i = 0; i < n && i < 6; i++) a[i] = given[i];
#ifdef BOULE_NATIVE
  return ((VALUE (*)(VALUE, VALUE, VALUE, VALUE, VALUE, VALUE))f)(a[0], a[1], a[2], a[3], a[4], a[5]);
#endif
  switch (n) { /* the usual ones first */
    case 1: if (boule_same_type(f, value_1)) return ((VALUE (*)(VALUE))f)(a[0]); break;
    case 2: if (boule_same_type(f, value_2)) return ((VALUE (*)(VALUE, VALUE))f)(a[0], a[1]); break;
    case 3: if (boule_same_type(f, int_3)) return ((int (*)(VALUE, VALUE, VALUE))f)(a[0], a[1], a[2]); break;
  }
#define TRY(name, parameters, arguments) \
  if (boule_same_type(f, value_##name)) return ((VALUE (*) parameters)f) arguments; \
  if (boule_same_type(f, int_##name)) return ((int (*) parameters)f) arguments; \
  if (boule_same_type(f, void_##name)) { ((void (*) parameters)f) arguments; return n == 3 ? ST_CONTINUE : Qnil; }
  TYPES(TRY)
  rb_raise(rb_eNotImpError, "a function of C is used as if it had other arguments, and Boule cannot call it that way");
}

VALUE boule_call_block(rb_block_call_func_t f, VALUE yielded, VALUE data, int argc, const VALUE *argv, VALUE block)
{
  if (boule_same_type(f, value_block5)) return f(yielded, data, argc, argv, block);
  VALUE a[] = {yielded, data, argc, (VALUE)argv, block};
  return boule_call_any(f, 5, a);
}

/* Whether rb_define_method got a function that fits its arity */
static int fits(void *f, int arity)
{
  switch (arity) {
    case -2: return boule_same_type(f, value_2);
    case -1: return boule_same_type(f, value_method3);
    case 0: return boule_same_type(f, value_1);
    case 1: return boule_same_type(f, value_2);
    case 2: return boule_same_type(f, value_3);
    case 3: return boule_same_type(f, value_4);
    case 4: return boule_same_type(f, value_5);
    case 5: return boule_same_type(f, value_6);
  }
  return 1;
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
VALUE rb_str_vcatf(VALUE s, const char *format, va_list l)
{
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
      else if (p[-1] == 'h')
        continue; /* hh is the same as h in Ruby */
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
        case 'p': { /* always 16 digits in Ruby */
          char address[19], *dot = strchr(spec, '.');
          snprintf(address, sizeof address, "0x%016lx", va_arg(l, long));
          strcpy(dot ? dot : spec + n - 1, "s");
          size = snprintf(to, room, spec, address);
          break;
        }
        case 's':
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

VALUE rb_vsprintf(const char *format, va_list l) { return rb_str_vcatf(rb_str_new(0, 0), format, l); }
VALUE rb_enc_vsprintf(rb_encoding *e, const char *format, va_list l) { return rb_enc_associate(rb_vsprintf(format, l), e); }

VALUE rb_str_catf(VALUE s, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  rb_str_vcatf(s, format, l);
  va_end(l);
  return s;
}

VALUE rb_enc_sprintf(rb_encoding *e, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  VALUE s = rb_enc_vsprintf(e, format, l);
  va_end(l);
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

void rb_enc_raise(rb_encoding *e, VALUE class, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  VALUE s = rb_enc_vsprintf(e, format, l);
  va_end(l);
  rb_exc_raise(rb_exc_new_str(class, s));
}

VALUE rb_exc_new(VALUE class, const char *p, long n) { return rb_exc_new_str(class, rb_str_new(p, n)); }

#define MESSAGE(s, format) \
  va_list l; \
  va_start(l, format); \
  VALUE s = rb_vsprintf(format, l); \
  va_end(l);

void boule_fatal(VALUE message);
void boule_bug(VALUE message);
void boule_warn(VALUE message, int always);
void rb_fatal(const char *format, ...) { MESSAGE(s, format) boule_fatal(s); __builtin_unreachable(); }
#undef rb_bug
void rb_bug(const char *format, ...) { MESSAGE(s, format) boule_bug(s); __builtin_unreachable(); }
void rb_warn(const char *format, ...) { MESSAGE(s, format) boule_warn(s, 1); }
void rb_warning(const char *format, ...) { MESSAGE(s, format) boule_warn(s, 0); }

typedef VALUE body(VALUE), handler(VALUE, VALUE);
VALUE boule_rescue(body *b, VALUE data, handler *h, VALUE more, int n, const VALUE *classes);

VALUE rb_rescue(body *b, VALUE data, handler *h, VALUE more) { return boule_rescue(b, data, h, more, 1, &rb_eStandardError); }

/* An array of the arguments up to a zero, and their number */
#define UNTIL_ZERO(type, last, all, n) \
  int n = 0; \
  va_list l; \
  va_start(l, last); \
  while (va_arg(l, type)) \
    n++; \
  va_end(l); \
  type *all = ALLOCA_N(type, n + 1); \
  va_start(l, last); \
  for (int i = 0; i < n; i++) \
    all[i] = va_arg(l, type); \
  va_end(l);

VALUE rb_rescue2(body *b, VALUE data, handler *h, VALUE more, ...)
{
  UNTIL_ZERO(VALUE, more, classes, n)
  return boule_rescue(b, data, h, more, n, classes);
}

/* ---- Struct */

VALUE boule_struct_define(VALUE scope, const char *name, int n, const char **members);
int boule_struct_members(VALUE class);

VALUE rb_struct_define(const char *name, ...)
{
  UNTIL_ZERO(const char *, name, members, n)
  return boule_struct_define(0, name, n, members);
}

VALUE rb_struct_define_under(VALUE scope, const char *name, ...)
{
  UNTIL_ZERO(const char *, name, members, n)
  return boule_struct_define(scope, name, n, members);
}

VALUE rb_struct_new(VALUE class, ...)
{
  int n = boule_struct_members(class);
  VALUE *a = ALLOCA_N(VALUE, n + 1);
  va_list l;
  va_start(l, class);
  for (int i = 0; i < n; i++)
    a[i] = va_arg(l, VALUE);
  va_end(l);
  return rb_class_new_instance(n, a, class);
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
VALUE boule_encoding(int index);
VALUE rb_enc_from_encoding(rb_encoding *e) { return e ? boule_encoding(e->ruby_encoding_index) : Qnil; }
rb_encoding *rb_enc_find(const char *name) { int i = rb_enc_find_index(name); return encoding(i < 0 ? 0 : i); } /* BINARY if there is none, as in CRuby */
rb_encoding *rb_to_encoding(VALUE v)
{
  int i = rb_to_encoding_index(v);
  if (i < 0)
    rb_raise(rb_eArgError, "unknown encoding name - %"PRIsVALUE, v);
  return encoding(i);
}
VALUE rb_enc_str_new(const char *p, long n, rb_encoding *e) { return rb_enc_associate(rb_str_new(p, n), e); }
VALUE rb_enc_str_new_static(const char *p, long n, rb_encoding *e) { return rb_enc_str_new(p, n, e); }
VALUE rb_utf8_str_new(const char *p, long n) { return rb_enc_str_new(p, n, encoding(1)); }
VALUE rb_utf8_str_new_static(const char *p, long n) { return rb_utf8_str_new(p, n); }
VALUE rb_utf8_str_new_cstr(const char *p) { return rb_utf8_str_new(p, strlen(p)); }

long boule_enc_strlen(const char *p, long n, int index);
long rb_enc_strlen(const char *p, const char *end, rb_encoding *e) { return boule_enc_strlen(p, end - p, rb_enc_to_index(e)); }
#undef rb_intern3
ID rb_intern3(const char *p, long n, rb_encoding *e) { return rb_sym2id(rb_str_intern(rb_enc_str_new(p, n, e))); }
VALUE rb_enc_interned_str(const char *p, long n, rb_encoding *e) { return rb_str_to_interned_str(rb_enc_str_new(p, n, e ? e : encoding(0))); } /* BINARY */
VALUE rb_enc_interned_str_cstr(const char *p, rb_encoding *e) { return rb_enc_interned_str(p, strlen(p), e); }
VALUE rb_interned_str(const char *p, long n)
{
  for (long i = 0; i < n; i++)
    if (p[i] & 0x80)
      return rb_enc_interned_str(p, n, encoding(0)); /* BINARY */
  return rb_enc_interned_str(p, n, encoding(2)); /* US-ASCII */
}
VALUE rb_interned_str_cstr(const char *p) { return rb_interned_str(p, strlen(p)); }

int boule_default_encoding(int internal);
rb_encoding *rb_default_internal_encoding(void) { return encoding(boule_default_encoding(1)); }
rb_encoding *rb_default_external_encoding(void) { return encoding(boule_default_encoding(0)); }
VALUE rb_enc_default_internal(void) { return rb_enc_from_encoding(rb_default_internal_encoding()); }
VALUE rb_enc_default_external(void) { return rb_enc_from_encoding(rb_default_external_encoding()); }
VALUE rb_enc_str_buf_cat(VALUE s, const char *p, long n, rb_encoding *e) { return rb_str_append(s, rb_enc_str_new(p, n, e)); }
VALUE boule_str_convert(VALUE s, int from, int to);
VALUE rb_str_conv_enc(VALUE s, rb_encoding *from, rb_encoding *to)
{
  return to ? boule_str_convert(s, rb_enc_to_index(from ? from : rb_enc_get(s)), rb_enc_to_index(to)) : s;
}
#undef rb_external_str_new_with_enc
VALUE rb_external_str_new_with_enc(const char *p, long n, rb_encoding *e)
{
  VALUE s = rb_enc_str_new(p, n, e);
  if (p && e == encoding(2) && rb_enc_str_coderange(s) != ENC_CODERANGE_7BIT) return rb_str_new(p, n);
  return p && e != encoding(0) ? rb_str_conv_enc(s, e, rb_default_internal_encoding()) : s;
}
#undef rb_external_str_new
#undef rb_external_str_new_cstr
VALUE rb_external_str_new(const char *p, long n) { return rb_external_str_new_with_enc(p, n, rb_default_external_encoding()); }
VALUE rb_external_str_new_cstr(const char *p) { return rb_external_str_new(p, strlen(p)); }

/* ---- arguments */

NORETURN(static void keyword_error(const char *what, VALUE keys));
static void keyword_error(const char *what, VALUE keys)
{
  VALUE list = rb_ary_new();
  for (long i = 0; i < RARRAY_LEN(keys); i++) rb_ary_push(list, rb_inspect(rb_ary_entry(keys, i)));
  rb_raise(rb_eArgError, "%s keyword%s: %"PRIsVALUE, what, RARRAY_LEN(keys) == 1 ? "" : "s", rb_ary_join(list, rb_str_new(", ", 2)));
}

/* Takes the known keywords out of the Hash if there is a place for the values */
static int keyword(VALUE hash, ID name, VALUE *value)
{
  VALUE v = hash ? rb_hash_lookup2(hash, ID2SYM(name), Qundef) : Qundef;
  if (value) {
    *value = v;
    if (v != Qundef) rb_hash_delete(hash, ID2SYM(name));
  }
  return v != Qundef;
}
static int add_key(VALUE k, VALUE v, VALUE keys) { rb_ary_push(keys, k); return ST_CONTINUE; }

int rb_get_kwargs(VALUE hash, const ID *names, int required, int optional, VALUE *values)
{
  int found = 0, rest = optional < 0;
  if (rest) optional = -1 - optional;
  if (NIL_P(hash)) hash = 0;
  VALUE keys = rb_ary_new();
  for (int i = 0; i < required; i++)
    if (keyword(hash, names[i], values ? values + i : 0)) found++;
    else rb_ary_push(keys, ID2SYM(names[i]));
  if (RARRAY_LEN(keys)) keyword_error("missing", keys);
  for (int i = required; i < required + optional; i++) found += keyword(hash, names[i], values ? values + i : 0);
  if (!rest && hash && RHASH_SIZE(hash) > (unsigned)(values ? 0 : found)) {
    if (!values)
      for (int i = 0; i < required + optional; i++) rb_hash_delete(hash, ID2SYM(names[i]));
    rb_hash_foreach(hash, add_key, keys);
    keyword_error("unknown", keys);
  }
  return found;
}

static int by_symbol(VALUE k, VALUE v, VALUE parts)
{
  VALUE *part = (VALUE *)parts + !SYMBOL_P(k);
  if (!*part) *part = rb_hash_new();
  rb_hash_aset(*part, k, v);
  return ST_CONTINUE;
}
VALUE rb_extract_keywords(VALUE *hash)
{
  VALUE parts[2] = {0, 0}, all = *hash;
  if (!RHASH_EMPTY_P(all)) rb_hash_foreach(all, by_symbol, (VALUE)parts);
  *hash = parts[1];
  return RHASH_EMPTY_P(all) ? all : parts[0];
}

/* For a format that the compiler does not know. With one that it does, the header has a function that it expands */
#undef rb_scan_args
#undef rb_scan_args_kw
static int scan_args(int keywords, int argc, const VALUE *argv, const char *format, va_list l)
{
#define DIGIT(n) (*p >= '0' && *p <= '9' ? *p++ - '0' : (n))
#define IS(c) (*p == (c) ? p++, 1 : 0)
#define NEXT(v) do { VALUE *to = va_arg(l, VALUE *), given = (v); if (to) *to = given; } while (0)
  const char *p = format;
  int lead = DIGIT(0), optional = DIGIT(0), splat = IS('*'), trail = DIGIT(0), hash = IS(':'), block = IS('&'), i = 0;
  if (*p) rb_fatal("bad scan arg format: %s", format);
  VALUE options = Qnil;
  if (hash && argc && rb_scan_args_keyword_p(keywords, argv[argc - 1])) options = rb_hash_dup(argv[--argc]);
  rb_check_arity(argc, lead + trail, splat ? UNLIMITED_ARGUMENTS : lead + trail + optional);
  while (lead--) NEXT(argv[i++]);
  while (optional--) NEXT(i < argc - trail ? argv[i++] : Qnil);
  if (splat) {
    int n = argc - i - trail;
    NEXT(rb_ary_new_from_values(n, argv + i));
    i += n;
  }
  while (trail--) NEXT(argv[i++]);
  if (hash) NEXT(options);
  if (block) NEXT(rb_block_given_p() ? rb_block_proc() : Qnil);
  return argc;
}
int rb_scan_args(int argc, const VALUE *argv, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  argc = scan_args(RB_SCAN_ARGS_PASS_CALLED_KEYWORDS, argc, argv, format, l);
  va_end(l);
  return argc;
}
int rb_scan_args_kw(int keywords, int argc, const VALUE *argv, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  argc = scan_args(keywords, argc, argv, format, l);
  va_end(l);
  return argc;
}

int rb_range_values(VALUE range, VALUE *from, VALUE *to, int *exclusive);
VALUE rb_range_beg_len(VALUE range, long *begin, long *length, long all, int how)
{
  VALUE b, e;
  int exclusive;
  if (!rb_range_values(range, &b, &e, &exclusive)) return Qfalse;
  long from = NIL_P(b) ? 0 : NUM2LONG(b), to = NIL_P(e) ? -1 : NUM2LONG(e);
  if (from < 0) from += all;
  if (to < 0) to += all;
  if ((NIL_P(e) || !exclusive) && to < LONG_MAX) to++;
  int limited = how == 0 || how == 2;
  if (from < 0 || (limited && from > all)) {
    if (how) rb_raise(rb_eRangeError, "%+"PRIsVALUE" out of range", range);
    return Qnil;
  }
  if (limited && to > all) to = all;
  *begin = from;
  *length = to > from ? to - from : 0;
  return Qtrue;
}

#undef rb_str_cat_cstr
#undef rb_str_cat2
VALUE rb_str_cat_cstr(VALUE s, const char *p) { return rb_str_cat(s, p, strlen(p)); }
VALUE rb_str_cat2(VALUE s, const char *p) { return rb_str_cat_cstr(s, p); }
void rb_need_block(void) { if (!rb_block_given_p()) rb_raise(rb_eLocalJumpError, "no block given"); }
void rb_memerror(void) { rb_raise(rb_eNoMemError, "failed to allocate memory"); }

#include "st.c"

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
#undef rb_exc_new_cstr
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
VALUE rb_exc_new_cstr(VALUE class, const char *p) { return rb_exc_new(class, p, strlen(p)); }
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
static void define(VALUE module, const char *name, void *f, int arity, int visibility)
{
  boule_define(module, name, f, arity, visibility | (fits(f, arity) ? 0 : 4)); /* 4: call it with boule_call_any */
}

void rb_define_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { define(k, n, (void *)f, arity, PUBLIC); }
void rb_define_private_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { define(k, n, (void *)f, arity, PRIVATE); }
void rb_define_protected_method(VALUE k, const char *n, VALUE (*f)(ANYARGS), int arity) { define(k, n, (void *)f, arity, PROTECTED); }
void rb_define_singleton_method(VALUE o, const char *n, VALUE (*f)(ANYARGS), int arity) { define(rb_singleton_class(o), n, (void *)f, arity, PUBLIC); }

void rb_define_module_function(VALUE m, const char *n, VALUE (*f)(ANYARGS), int arity)
{
  rb_define_private_method(m, n, f, arity);
  rb_define_singleton_method(m, n, f, arity);
}

void rb_define_global_function(const char *n, VALUE (*f)(ANYARGS), int arity) { rb_define_module_function(rb_mKernel, n, f, arity); }
