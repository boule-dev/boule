/* Compiled into every extension: what C# cannot provide, because it has a variable number of arguments, calls a function of C or is a variable. */
#ifndef _WIN32 /* where the linker takes the first of several functions, and exports only what it is told */
#include "weak.h"
#endif
#if defined(BOULE_NATIVE) && !defined(_WIN32)
/* Hidden: macOS otherwise uses one copy of a weak function for all extensions, that of the first. The headers of Ruby include errno.h in between, which is not theirs */
#include <ruby/config.h> /* first: it defines _GNU_SOURCE */
#include <errno.h>
#undef RUBY_SYMBOL_EXPORT_BEGIN
#undef RUBY_SYMBOL_EXPORT_END
#define RUBY_SYMBOL_EXPORT_BEGIN _Pragma("GCC visibility push(hidden)")
#define RUBY_SYMBOL_EXPORT_END _Pragma("GCC visibility pop")
#define HIDDEN __attribute__((visibility("hidden"))) /* for functions that are in no header */
#else
#define HIDDEN
#endif
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/fiber/scheduler.h>
#include <ruby/io.h>
#include <ruby/ractor.h>
#include <ruby/re.h>
#include <ruby/thread.h>
#include <ruby/vm.h>
#include <ruby/util.h>
#include <errno.h>
#include <fcntl.h>
#include <locale.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#undef snprintf /* ruby.h has its own */
#undef vsnprintf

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
  X(rb_cIOBuffer, "IO::Buffer") \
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
  X(rb_eIOTimeoutError, "IO::TimeoutError") \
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
  X(rb_eFatal, "fatal") \

#define VARIABLE(name, constant) VALUE name;
CLASSES(VARIABLE)
VALUE rb_stdin, rb_stdout, rb_stderr; /* the values of $stdin and so on */

VALUE boule_constant(const char *path);
void boule_follow(const char *name, VALUE *variable);
static void flush(ruby_vm_t *vm) { fflush(0); }

#ifdef _WIN32
static void start_windows(void);
#else
static void start_windows(void) {}
#endif
static void find_shared(void); /* in profile.c */
void boule_start(void)
{
  start_windows();
  find_shared();
#define LOOK_UP(name, constant) name = boule_constant(constant);
  CLASSES(LOOK_UP)
  boule_follow("$stdin", &rb_stdin);
  boule_follow("$stdout", &rb_stdout);
  boule_follow("$stderr", &rb_stderr);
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

/* ---- printf as Ruby has it, for rb_sprintf and all that take such a format, and for snprintf, which ruby.h defines as ruby_snprintf */

struct sink {
  VALUE s; /* the String, or 0 if it goes to `at` */
  char *at, *end;
  long all; /* bytes so far, also those without room */
  char own[240]; /* for a String: each call of rb_str_cat takes a while */
};

static void hand_over(struct sink *k)
{
  if (k->at > k->own)
    rb_str_cat(k->s, k->own, k->at - k->own);
  k->at = k->own;
}

static void put(struct sink *k, const char *p, long n)
{
  k->all += n;
  if (k->s && n > k->end - k->at) {
    hand_over(k);
    if (n >= (long)sizeof k->own) {
      rb_str_cat(k->s, p, n);
      return;
    }
  }
  if (n > k->end - k->at)
    n = k->end - k->at;
  if (n > 0) {
    memcpy(k->at, p, n);
    k->at += n;
  }
}

static void pad(struct sink *k, char c, long n)
{
  char many[32];
  memset(many, c, sizeof many);
  for (; n > 0; n -= sizeof many)
    put(k, many, n < (long)sizeof many ? n : (long)sizeof many);
}

/* Whether all of it can be printed, in the encoding of the output */
static int printable(VALUE s)
{
  rb_encoding *e = rb_enc_get(s), *output = rb_default_internal_encoding();
  int ascii = rb_enc_str_coderange(s) == ENC_CODERANGE_7BIT;
  if (!ascii && e != (output ? output : rb_default_external_encoding()))
    return 0;
  for (const char *p = RSTRING_PTR(s), *end = p + RSTRING_LEN(s); p < end;) {
    int n = ascii ? ONIGENC_CONSTRUCT_MBCLEN_CHARFOUND(1) : rb_enc_precise_mbclen(p, end, e);
    if (!MBCLEN_CHARFOUND_P(n) || !(ascii ? ISPRINT(*p) : rb_enc_isprint(rb_enc_mbc_to_codepoint(p, end, e), e)))
      return 0;
    p += MBCLEN_CHARFOUND_LEN(n);
  }
  return 1;
}

/* Everything but the printable characters of ASCII as escapes. Unlike inspect, this leaves quotes and backslashes alone */
static VALUE in_ascii(VALUE s)
{
  static const char plain[] = "\n\r\t\f\v\b\a\033\177", *const escapes[] = {"\\n", "\\r", "\\t", "\\f", "\\v", "\\b", "\\a", "\\e", "\\c?"};
  rb_encoding *e = rb_enc_get(s);
  int unicode = ONIGENC_IS_UNICODE(e), ascii = rb_enc_asciicompat(e);
  VALUE all = rb_enc_str_new(0, 0, rb_usascii_encoding());
  for (const char *p = RSTRING_PTR(s), *end = p + RSTRING_LEN(s); p < end;) {
    char text[16];
    int n = rb_enc_precise_mbclen(p, end, e);
    if (!MBCLEN_CHARFOUND_P(n)) {
      snprintf(text, sizeof text, "\\x%02X", *p++ & 0xff);
      rb_str_cat_cstr(all, text);
      continue;
    }
    unsigned int c = rb_enc_mbc_to_codepoint(p, end, e);
    const char *known = c && c < 128 ? strchr(plain, c) : NULL;
    p += MBCLEN_CHARFOUND_LEN(n);
    if (known || !c) {
      rb_str_cat_cstr(all, c ? escapes[known - plain] : "\\0");
      continue;
    }
    snprintf(text, sizeof text, (unicode || ascii) && c < 127 && ISPRINT(c) ? "%c" : unicode ? c < 0x10000 ? "\\u%04X" : "\\u{%X}" : c < 0x100 ? "\\x%02X" : "\\x{%X}", c);
    rb_str_cat_cstr(all, text);
  }
  RB_GC_GUARD(s);
  return all;
}

/* An object in a format: + is for inspect. With a space, a text that cannot be printed is escaped, but there are no quotes around it */
static VALUE shown(VALUE v, char sign)
{
  if (sign == '+')
    return rb_inspect(v);
  VALUE s = SYMBOL_P(v) ? rb_sym2str(v) : rb_obj_as_string(v);
  if (sign != ' ' || (printable(s) && (!SYMBOL_P(v) || rb_enc_symname2_p(RSTRING_PTR(s), RSTRING_LEN(s), rb_enc_get(s)))))
    return s;
  return in_ascii(s);
}

#ifdef _WIN32 /* a long double of gcc is none of Microsoft's */
#define snprintf_long __mingw_snprintf
#else
#define snprintf_long snprintf
#endif

static void format_to(struct sink *k, const char *p, va_list l)
{
  while (*p) {
    size_t plain = strcspn(p, "%");
    if (plain) {
      put(k, p, plain);
      p += plain;
      continue;
    }
    p++;
    int left = 0, zeros = 0, other = 0, width = 0, most = -1;
    int half = 0, longs = 0, large = 0; /* 1 for a long, 2 for what has 64 bits everywhere; large for a long double */
    char sign = 0;
    for (;; p++) { /* in any order, as in Ruby */
      if (*p == '-') left = 1;
      else if (*p == '+') sign = '+';
      else if (*p == ' ') sign = sign ? sign : ' ';
      else if (*p == '#') other = 1;
      else if (*p == '0') zeros = 1;
      else if (*p == '*') {
        width = va_arg(l, int);
        if (width < 0) {
          left = 1;
          width = -width;
        }
      }
      else if (*p >= '1' && *p <= '9') {
        for (width = 0; *p >= '0' && *p <= '9'; p++) width = 10 * width + (*p - '0');
        p--;
      }
      else if (*p == '.' && p[1] == '*') {
        p++;
        most = va_arg(l, int);
        if (most < 0) most = -1;
      }
      else if (*p == '.') {
        for (most = 0; p[1] >= '0' && p[1] <= '9'; p++) most = 10 * most + (p[1] - '0');
      }
      else if (*p == 'h') half = 1; /* hh is the same as h in Ruby */
      else if (*p == 'l') longs++;
      else if (*p == 'L') large = 1; /* in Ruby it takes a double, which is another argument where a long double has more bits. IL has 16 bytes on every system */
      else if (*p && strchr("qjzt", *p)) longs = 2;
#ifdef _WIN32
      else if (*p == 'I') {
        longs = !strncmp(p + 1, "32", 2) ? 1 : 2;
        if (!strncmp(p + 1, "32", 2) || !strncmp(p + 1, "64", 2)) p += 2;
      }
#endif
      else break;
    }
    char c = *p;
    if (!c)
      return;
    p++;
    if (c == 'i' && *p == '\v' && k->s) {
      p++;
      hand_over(k);
      VALUE t = shown(va_arg(l, VALUE), sign);
      StringValueCStr(t); /* raises if there is a zero in it */
      long n = RSTRING_LEN(t);
      if (zeros && !left)
        pad(k, '0', width - (most >= 0 && most < n ? most : n));
      hand_over(k);
      n = RSTRING_LEN(k->s);
      boule_str_add(k->s, t, left ? -(long)width : zeros ? 0 : width, most);
      k->all += RSTRING_LEN(k->s) - n;
      continue;
    }

    char small[512], *big = NULL;
    const char *body = small, *prefix = "";
    long size, digits = 0; /* as many at least, with zeros */
    unsigned long long number = 0;
    int base = 0;
    if (c == 'D' || c == 'O' || c == 'U') {
      c += 'a' - 'A';
      if (!longs) longs = 1;
    }
    switch (c) {
      case 'd': case 'i': {
        long long x = longs > 1 ? va_arg(l, long long) : longs ? va_arg(l, long) : va_arg(l, int);
        if (half && !longs) x = (short)x;
        if (x < 0) sign = '-';
        number = x < 0 ? -(unsigned long long)x : (unsigned long long)x;
        base = 10;
        break;
      }
      case 'u': case 'o': case 'x': case 'X':
        number = longs > 1 ? va_arg(l, unsigned long long) : longs ? va_arg(l, unsigned long) : va_arg(l, unsigned int);
        if (half && !longs) number = (unsigned short)number;
        base = c == 'u' ? 10 : c == 'o' ? 8 : 16;
        sign = 0;
        if (other && number && base == 16) prefix = c == 'x' ? "0x" : "0X";
        break;
      case 'p': /* always 16 digits in Ruby */
        number = (uintptr_t)va_arg(l, void *);
        base = 16;
        most = 16;
        sign = 0;
        prefix = "0x";
        break;
      case 'e': case 'E': case 'f': case 'F': case 'g': case 'G': case 'a': case 'A': {
        long double wide = 0;
        double x;
        if (large) x = (double)(wide = va_arg(l, long double));
        else x = va_arg(l, double);
        if (c == 'a' || c == 'A') large = 0; /* there are several ways to write the same number. What a double has no room for becomes Inf or 0 */
        int moved = 0; /* this many powers of two: C has several ways to write a very small number, Ruby always starts with 0x1 */
        if ((c == 'a' || c == 'A') && __builtin_fpclassify(0, 1, 2, 3, 4, x) == 3) {
          moved = 1022;
          x *= 0x1p1022;
        }
        int finite = large ? __builtin_isfinite(wide) : __builtin_isfinite(x);
        if (!finite) {
          body = __builtin_isnan(x) ? "NaN" : "Inf";
          size = 3;
          if (x < 0) sign = '-';
          break;
        }
        if (__builtin_signbit(x)) {
          sign = '-';
          x = -x;
          wide = -wide;
        }
        char all[24], *spec = all + sizeof all; /* from its end */
        *--spec = 0;
        *--spec = c;
        if (large) *--spec = 'L';
        if (most >= 0) {
          int rest = most;
          do *--spec = '0' + rest % 10;
          while (rest /= 10);
          *--spec = '.';
        }
        if (other) *--spec = '#';
        *--spec = '%';
        size = large ? snprintf_long(small, sizeof small, spec, wide) : snprintf(small, sizeof small, spec, x);
        char *text = small;
        if (size >= (long)sizeof small - 4) { /* 4: for a longer exponent, below */
          body = text = big = malloc(size + 5); /* not ruby_xmalloc: a signal handler can call nothing of .NET. malloc is not always safe there either, so small has room for each double without a precision */
          if (!big) return;
          if (large) snprintf_long(big, size + 1, spec, wide);
          else snprintf(big, size + 1, spec, x);
        }
        if (c == 'a' || c == 'A') { /* zeros come after it */
          prefix = c == 'a' ? "0x" : "0X";
          body += 2;
          size -= 2;
          char *power = moved ? strpbrk(text, "pP") + 1 : NULL;
          if (moved) size = power - body + snprintf(power, 6, "%d", atoi(power) - moved);
        }
        break;
      }
      case 's':
        body = va_arg(l, const char *);
        if (!body) body = "(null)";
        if (most >= 0) {
          const char *end = memchr(body, 0, most);
          size = end ? end - body : most;
          sign = 0;
        }
        else size = strlen(body);
        break;
      case 'n':
        if (longs > 1) *va_arg(l, long long *) = k->all;
        else if (longs) *va_arg(l, long *) = k->all;
        else if (half) *va_arg(l, short *) = (short)k->all;
        else *va_arg(l, int *) = (int)k->all;
        continue;
      default: /* % and what has no meaning */
        small[0] = c == 'c' ? (char)va_arg(l, int) : c;
        size = 1;
        sign = 0;
    }
    if (base) {
      char *q = small + sizeof small;
      if (number || most)
        do *--q = (c == 'X' ? "0123456789ABCDEF" : "0123456789abcdef")[number % base];
        while (number /= base);
      if (other && base == 8 && q < small + sizeof small && *q != '0') *--q = '0';
      body = q;
      size = small + sizeof small - q;
      if (most >= 0) {
        digits = most - size;
        zeros = 0;
      }
    }
    long rest = width - (sign != 0) - (long)strlen(prefix) - (digits > 0 ? digits : 0) - size;
    if (!left && !zeros) pad(k, ' ', rest);
    if (sign) put(k, &sign, 1);
    put(k, prefix, strlen(prefix));
    if (!left && zeros) pad(k, '0', rest);
    pad(k, '0', digits);
    put(k, body, size);
    if (left) pad(k, ' ', rest);
    free(big);
  }
}

VALUE rb_str_vcatf(VALUE s, const char *format, va_list l)
{
  struct sink k;
  k.s = s;
  k.at = k.own;
  k.end = k.own + sizeof k.own;
  k.all = 0;
  format_to(&k, format, l);
  hand_over(&k);
  return s;
}

int ruby_vsnprintf(char *to, size_t room, const char *format, va_list l)
{
  if (to && (ptrdiff_t)room < 1)
    return -1;
  struct sink k;
  k.s = 0;
  k.at = to;
  k.end = to ? to + room - 1 : NULL;
  k.all = 0;
  format_to(&k, format, l);
  if (to)
    *k.at = 0;
  return (int)k.all;
}

int ruby_snprintf(char *to, size_t room, const char *format, ...)
{
  va_list l;
  va_start(l, format);
  int n = ruby_vsnprintf(to, room, format, l);
  va_end(l);
  return n;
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

void boule_category_warn(VALUE message, int category, int always);
void rb_category_warn(rb_warning_category_t category, const char *format, ...) { MESSAGE(s, format) boule_category_warn(s, category, 1); }
void rb_category_warning(rb_warning_category_t category, const char *format, ...) { MESSAGE(s, format) boule_category_warn(s, category, 0); }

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
/* Oniguruma can be part of an extension: commonmarker has it. Its functions then win */
#ifdef _WIN32
#define UNLESS_THERE
#else
#define UNLESS_THERE HIDDEN __attribute__((weak))
#endif
UNLESS_THERE OnigCaseFoldType OnigDefaultCaseFoldFlag = ONIGENC_CASE_FOLD_MIN;

/* The functions of an encoding that macros call */
int boule_enc_length(const char *p, long n, int index);
int boule_enc_code(const char *p, long n, int index);
int boule_enc_put(int code, char *to, int index);
char *boule_enc_start(const char *start, const char *at, const char *end, int index);
int boule_enc_dummy(int index);
static int enc_length(const OnigUChar *p, const OnigUChar *end, OnigEncoding e) { return boule_enc_length((const char *)p, end - p, e->ruby_encoding_index); }
static OnigCodePoint enc_code(const OnigUChar *p, const OnigUChar *end, OnigEncoding e) { return boule_enc_code((const char *)p, end - p, e->ruby_encoding_index); }
static int enc_code_length(OnigCodePoint code, OnigEncoding e) { return boule_enc_put(code, 0, e->ruby_encoding_index); }
static int enc_put(OnigCodePoint code, OnigUChar *to, OnigEncoding e) { return boule_enc_put(code, (char *)to, e->ruby_encoding_index); }
static int enc_newline(const OnigUChar *p, const OnigUChar *end, OnigEncoding e) { return p < end && enc_code(p, end, e) == '\n'; }
int boule_enc_ctype(int code, int type, int index);
int boule_enc_fold(const char *p, long n, char *to, int index);
static int enc_ctype(OnigCodePoint code, OnigCtype type, OnigEncoding e) { return boule_enc_ctype(code, type, e->ruby_encoding_index); }
static int enc_fold(OnigCaseFoldType flag, const OnigUChar **p, const OnigUChar *end, OnigUChar *to, OnigEncoding e)
{
  int n = enc_length(*p, end, e), length = MBCLEN_CHARFOUND_P(n) ? MBCLEN_CHARFOUND_LEN(n) : 1;
  const OnigUChar *at = *p;
  *p += length;
  return boule_enc_fold((const char *)at, length, (char *)to, e->ruby_encoding_index);
}
static OnigUChar *enc_start(const OnigUChar *start, const OnigUChar *at, const OnigUChar *end, OnigEncoding e)
{
  return (OnigUChar *)boule_enc_start((const char *)start, (const char *)at, (const char *)end, e->ruby_encoding_index);
}

static rb_encoding *encoding(int i)
{
  if (i < 0 || i >= 256)
    return 0;
  if (!encodings[i].name) {
    encodings[i].ruby_encoding_index = i;
    int lengths = boule_enc_lengths(i);
    encodings[i].min_enc_len = lengths >> 8;
    encodings[i].max_enc_len = lengths & 255;
    encodings[i].precise_mbc_enc_len = enc_length;
    encodings[i].mbc_to_code = enc_code;
    encodings[i].code_to_mbclen = enc_code_length;
    encodings[i].code_to_mbc = enc_put;
    encodings[i].is_mbc_newline = enc_newline;
    encodings[i].left_adjust_char_head = enc_start;
    encodings[i].is_code_ctype = enc_ctype;
    encodings[i].mbc_case_fold = enc_fold;
    const char *name = boule_enc_name(i);
    /* not of those that stand for others, such as UTF-16 without LE or BE */
    if ((!strncmp(name, "UTF", 3) || !strncmp(name, "UCS", 3) || !strncmp(name, "CESU", 4)) && !boule_enc_dummy(i)) encodings[i].flags = ONIGENC_FLAG_UNICODE;
    encodings[i].name = name; /* the last one: it says that the others are there */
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

rb_encoding *rb_locale_encoding(void) { return encoding(rb_locale_encindex()); }
rb_encoding *rb_filesystem_encoding(void) { return encoding(rb_filesystem_encindex()); }
#undef rb_locale_str_new
#undef rb_locale_str_new_cstr
#undef rb_filesystem_str_new
#undef rb_filesystem_str_new_cstr
VALUE rb_locale_str_new(const char *p, long n) { return rb_external_str_new_with_enc(p, n, rb_locale_encoding()); }
VALUE rb_locale_str_new_cstr(const char *p) { return rb_locale_str_new(p, strlen(p)); }
VALUE rb_filesystem_str_new(const char *p, long n) { return rb_external_str_new_with_enc(p, n, rb_filesystem_encoding()); }
VALUE rb_filesystem_str_new_cstr(const char *p) { return rb_filesystem_str_new(p, strlen(p)); }
VALUE rb_get_path_no_checksafe(VALUE v) { return rb_get_path(v); }

#undef rb_str_export_to_enc
VALUE rb_str_export_to_enc(VALUE s, rb_encoding *e) { return rb_str_conv_enc(s, rb_enc_get(s), e); }

#undef rb_usascii_str_new
#undef rb_usascii_str_new_static
#undef rb_usascii_str_new_cstr
#undef rb_enc_str_new_cstr
VALUE rb_usascii_str_new(const char *p, long n) { return rb_enc_str_new(p, n, encoding(2)); }
VALUE rb_usascii_str_new_static(const char *p, long n) { return rb_usascii_str_new(p, n); }
VALUE rb_usascii_str_new_cstr(const char *p) { return rb_usascii_str_new(p, strlen(p)); }
VALUE rb_enc_str_new_cstr(const char *p, rb_encoding *e)
{
  if (rb_enc_mbminlen(e) != 1) rb_raise(rb_eArgError, "wide char encoding given");
  return rb_enc_str_new(p, strlen(p), e);
}

int rb_enc_dummy_p(rb_encoding *e) { return boule_enc_dummy(rb_enc_to_index(e)); }
rb_encoding *rb_find_encoding(VALUE v) { return encoding(rb_to_encoding_index(v)); } /* 0 if there is none */
void rb_enc_copy(VALUE to, VALUE from) { rb_enc_associate_index(to, rb_enc_get_index(from)); }
int boule_enc_compatible(VALUE a, VALUE b, int must);
rb_encoding *rb_enc_compatible(VALUE a, VALUE b) { return encoding(boule_enc_compatible(a, b, 0)); }
rb_encoding *rb_enc_check(VALUE a, VALUE b) { return encoding(boule_enc_compatible(a, b, 1)); }

int rb_enc_precise_mbclen(const char *p, const char *end, rb_encoding *e)
{
  return p < end ? boule_enc_length(p, end - p, rb_enc_to_index(e)) : ONIGENC_CONSTRUCT_MBCLEN_NEEDMORE(1);
}
int rb_enc_mbclen(const char *p, const char *end, rb_encoding *e)
{
  int n = rb_enc_precise_mbclen(p, end, e), least = rb_enc_mbminlen(e);
  return MBCLEN_CHARFOUND_P(n) ? MBCLEN_CHARFOUND_LEN(n) : least <= end - p ? least : (int)(end - p);
}
unsigned int rb_enc_codepoint_len(const char *p, const char *end, int *length, rb_encoding *e)
{
  if (p >= end) rb_raise(rb_eArgError, "empty string");
  int n = rb_enc_precise_mbclen(p, end, e);
  if (!MBCLEN_CHARFOUND_P(n)) rb_raise(rb_eArgError, "invalid byte sequence in %s", rb_enc_name(e));
  if (length) *length = MBCLEN_CHARFOUND_LEN(n);
  return rb_enc_mbc_to_codepoint(p, end, e);
}
int rb_enc_codelen(int c, rb_encoding *e)
{
  int n = rb_enc_code_to_mbclen(c, e);
  if (n == 0) rb_raise(rb_eArgError, "invalid codepoint 0x%x in %s", c, rb_enc_name(e));
  return n;
}
VALUE boule_enc_character(int code, int index);
VALUE rb_enc_uint_chr(unsigned int code, rb_encoding *e) { return boule_enc_character(code, rb_enc_to_index(e)); }
UNLESS_THERE OnigUChar *onigenc_get_left_adjust_char_head(OnigEncoding e, const OnigUChar *start, const OnigUChar *at, const OnigUChar *end) { return enc_start(start, at, end, e); }
UNLESS_THERE OnigUChar *onigenc_get_right_adjust_char_head(OnigEncoding e, const OnigUChar *start, const OnigUChar *at, const OnigUChar *end)
{
  OnigUChar *p = enc_start(start, at, end, e);
  if (p >= at) return p;
  int n = rb_enc_mbminlen(e) == rb_enc_mbmaxlen(e) ? rb_enc_mbminlen(e) : enc_length(p, end, e);
  return MBCLEN_NEEDMORE_P(n) ? (OnigUChar *)end : p + (n > 0 ? n : 1); /* with 2 or 4 bytes for each character, it can be past the end, as in CRuby */
}

VALUE rb_str_buf_cat_ascii(VALUE s, const char *p)
{
  rb_encoding *e = rb_enc_get(s);
  if (rb_enc_asciicompat(e)) return rb_str_cat(s, p, strlen(p));
  for (char character[8]; *p; p++) rb_str_cat(s, character, rb_enc_mbcput((unsigned char)*p, character, e));
  return s;
}

VALUE rb_reg_new_str(VALUE source, int options);
VALUE rb_enc_reg_new(const char *p, long n, rb_encoding *e, int options) { return rb_reg_new_str(rb_enc_str_new(p, n, e), options); }
VALUE rb_reg_new(const char *p, long n, int options) { return rb_enc_reg_new(p, n, encoding(0), options); }

/* ---- IO */

VALUE boule_open_mode(VALUE *mode, VALUE options, int *result);
void rb_io_extract_modeenc(VALUE *mode, VALUE *permissions, VALUE options, int *flags, enum rb_io_mode *how, struct rb_io_encoding *conversion)
{
  int r[5];
  conversion->ecopts = boule_open_mode(mode, options, r);
  conversion->enc = encoding(r[1]);
  conversion->enc2 = encoding(r[2]);
  conversion->ecflags = r[3];
  *how = r[0];
  *flags = (r[0] & FMODE_READWRITE) == FMODE_READWRITE ? O_RDWR : r[0] & FMODE_WRITABLE ? O_WRONLY : O_RDONLY;
  if (r[0] & FMODE_APPEND) *flags |= O_APPEND;
  if (r[0] & FMODE_TRUNC) *flags |= O_TRUNC;
  if (r[0] & FMODE_CREATE) *flags |= O_CREAT;
  if (r[0] & FMODE_EXCL) *flags |= O_EXCL;
  if (r[4]) *mode = INT2FIX(*flags);
  VALUE given = NIL_P(options) ? Qnil : rb_hash_aref(options, ID2SYM(rb_intern("perm")));
  if (!NIL_P(given) && permissions) {
    if (!NIL_P(*permissions)) rb_raise(rb_eArgError, "perm specified twice");
    *permissions = given;
  }
}

VALUE rb_io_taint_check(VALUE io) { rb_check_frozen(io); return io; }
VALUE rb_io_addstr(VALUE io, VALUE s) { rb_io_write(io, s); return io; }
VALUE rb_f_sprintf(int argc, const VALUE *argv);
VALUE rb_io_printf(int argc, const VALUE *argv, VALUE io) { rb_io_write(io, rb_f_sprintf(argc, argv)); return Qnil; }
void rb_eof_error(void) { rb_raise(rb_eEOFError, "end of file reached"); }

/* ---- errors of the system */

VALUE rb_syserr_new(int number, const char *message) { return rb_syserr_new_str(number, message ? rb_str_new(message, strlen(message)) : Qnil); }
void rb_syserr_fail_str(int number, VALUE message) { rb_exc_raise(rb_syserr_new_str(number, message)); }
void rb_syserr_fail(int number, const char *message) { rb_exc_raise(rb_syserr_new(number, message)); }

#undef errno /* ruby.h makes it a call of this */
#ifdef __APPLE__
#define __errno_location __error
#elif defined(_WIN32)
#define __errno_location _errno
#endif
#ifndef _WIN32
extern int *__errno_location(void);
#endif
int *rb_errno_ptr(void) { return __errno_location(); }
int rb_errno(void) { return *rb_errno_ptr(); }
void rb_errno_set(int number) { *rb_errno_ptr() = number; }

static int last_error(const char *message)
{
  int number = rb_errno();
  rb_errno_set(0);
  if (!number) rb_bug("rb_sys_fail(%s) - errno == 0", message ? message : "");
  return number;
}
#undef rb_sys_fail
#undef rb_sys_fail_str
void rb_sys_fail(const char *message) { rb_syserr_fail(last_error(message), message); }
void rb_sys_fail_str(VALUE message) { rb_syserr_fail_str(last_error(NIL_P(message) ? 0 : RSTRING_PTR(message)), message); }
void rb_notimplement(void)
{
  rb_raise(rb_eNotImpError, "%"PRIsVALUE"() function is unimplemented on this machine", rb_id2str(rb_frame_this_func()));
}
/* As a method: respond_to? says no then */
#ifdef _WIN32 /* the headers have a pointer to it there */
#undef rb_f_notimplement
#endif
VALUE rb_f_notimplement(int argc, const VALUE *argv, VALUE self, VALUE marker) { rb_notimplement(); }
#ifdef _WIN32
VALUE (*const rb_f_notimplement_)(int, const VALUE *, VALUE, VALUE marker) = rb_f_notimplement;
#endif

/* Only for reading */
VALUE *rb_ruby_verbose_ptr(void)
{
  static VALUE verbose;
  verbose = rb_gv_get("$VERBOSE");
  return &verbose;
}

/* ---- numbers */

static VALUE label(VALUE v) { return SPECIAL_CONST_P(v) || RB_FLOAT_TYPE_P(v) ? rb_inspect(v) : rb_obj_class(v); }
void rb_cmperr(VALUE x, VALUE y) { rb_raise(rb_eArgError, "comparison of %"PRIsVALUE" with %"PRIsVALUE" failed", rb_obj_class(x), label(y)); }

/* The two numbers that y.coerce(x) returns. 0 if there is no such method or it returns nil, unless they have to be there */
static int coerce(VALUE *x, VALUE *y, int must)
{
  VALUE both = rb_check_funcall(*y, rb_intern("coerce"), 1, x);
  if (both == Qundef && must) rb_raise(rb_eTypeError, "%"PRIsVALUE" can't be coerced into %"PRIsVALUE, SYMBOL_P(*y) ? rb_inspect(*y) : label(*y), rb_obj_class(*x));
  if (both == Qundef || (NIL_P(both) && !must)) return 0;
  if (!RB_TYPE_P(both, T_ARRAY) || RARRAY_LEN(both) != 2) rb_raise(rb_eTypeError, "coerce must return [x, y]");
  *x = rb_ary_entry(both, 0);
  *y = rb_ary_entry(both, 1);
  return 1;
}
VALUE rb_num_coerce_bin(VALUE x, VALUE y, ID operator) { coerce(&x, &y, 1); return rb_funcallv(x, operator, 1, &y); }
VALUE rb_num_coerce_cmp(VALUE x, VALUE y, ID operator) { return coerce(&x, &y, 0) ? rb_funcallv(x, operator, 1, &y) : Qnil; }
VALUE rb_num_coerce_relop(VALUE x, VALUE y, ID operator)
{
  VALUE a = x, b = y, result = rb_num_coerce_cmp(x, y, operator);
  if (NIL_P(result)) rb_cmperr(a, b);
  return result;
}

/* The result of <=> as -1, 0 or 1 */
int rb_cmpint(VALUE result, VALUE a, VALUE b)
{
  if (NIL_P(result)) rb_cmperr(a, b);
  if (FIXNUM_P(result)) return (FIX2LONG(result) > 0) - (FIX2LONG(result) < 0);
  if (RB_TYPE_P(result, T_BIGNUM)) return rb_big_sign(result) ? 1 : -1;
  VALUE zero = INT2FIX(0);
  return RTEST(rb_funcallv(result, '>', 1, &zero)) ? 1 : RTEST(rb_funcallv(result, '<', 1, &zero)) ? -1 : 0;
}

/* The number at the start of a text, which ends after n characters (if n is not negative) or at the first that is no digit */
unsigned long ruby_scan_digits(const char *text, ssize_t n, int base, size_t *length, int *overflow)
{
  unsigned long all = 0;
  const char *p = text;
  *overflow = 0;
  for (; n < 0 || p < text + n; p++) {
    int c = (unsigned char)*p, digit = c >= '0' && c <= '9' ? c - '0' : (c | 32) >= 'a' && (c | 32) <= 'z' ? (c | 32) - 'a' + 10 : 99;
    if (digit >= base) break;
    if (__builtin_mul_overflow(all, (unsigned long)base, &all) | __builtin_add_overflow(all, (unsigned long)digit, &all)) *overflow = 1;
  }
  *length = p - text;
  return all;
}
unsigned long ruby_scan_hex(const char *p, size_t n, size_t *length) { int overflow; return ruby_scan_digits(p, n, 16, length, &overflow); }
unsigned long ruby_scan_oct(const char *p, size_t n, size_t *length) { int overflow; return ruby_scan_digits(p, n, 8, length, &overflow); }

/* strtoul, whatever the locale is */
unsigned long ruby_strtoul(const char *text, char **end, int base)
{
  if (base < 0 || base == 1 || base > 36) {
    rb_errno_set(EINVAL);
    return 0;
  }
  const char *p = text, *found = text;
  while (*p == ' ' || (*p >= '\t' && *p <= '\r')) p++;
  int negative = *p == '-', overflow;
  if (*p == '-' || *p == '+') p++;
  if (*p == '0') {
    found = p + 1;
    if ((base == 0 || base == 16) && (p[1] | 32) == 'x') {
      base = 16;
      p += 2;
    }
    else if (base == 0) base = 8;
  }
  else if (base == 0) base = 10;
  size_t n;
  unsigned long all = ruby_scan_digits(p, -1, base, &n, &overflow);
  if (n) found = p + n;
  if (end) *end = (char *)found;
  if (overflow) {
    rb_errno_set(ERANGE);
    return ULONG_MAX;
  }
  return negative ? -all : all;
}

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
int boule_wait_begin(void *unblock, void *data, int fail);
void boule_wait_end(int check);

void *rb_nogvl(void *(*f)(void *), void *data, rb_unblock_function_t *unblock, void *more, int flags)
{
  if (flags & RB_NOGVL_OFFLOAD_SAFE) {
    VALUE scheduler = rb_fiber_scheduler_current();
    struct rb_fiber_scheduler_blocking_operation_state state = {0};
    if (!NIL_P(scheduler) && !RB_UNDEF_P(rb_fiber_scheduler_blocking_operation_wait(scheduler, f, data, unblock, more, flags, &state))) {
      rb_errno_set(state.saved_errno);
      return state.result;
    }
  }
  int fail = flags & RB_NOGVL_INTR_FAIL;
  if (!boule_wait_begin((void *)unblock, more, fail)) return NULL;
  void *result = f(data);
  int number = rb_errno();
  boule_wait_end(!fail);
  rb_errno_set(number);
  return result;
}

void *rb_thread_call_without_gvl(void *(*f)(void *), void *data, rb_unblock_function_t *unblock, void *more) { return rb_nogvl(f, data, unblock, more, 0); }
void *rb_thread_call_without_gvl2(void *(*f)(void *), void *data, rb_unblock_function_t *unblock, void *more) { return rb_nogvl(f, data, unblock, more, RB_NOGVL_INTR_FAIL); }

void *rb_thread_call_with_gvl(void *(*f)(void *), void *data)
{
  boule_return();
  void *result = f(data);
  boule_leave();
  return result;
}

long long boule_wait_for_file(int file, int events, double seconds);
int rb_wait_for_single_fd(int file, int events, struct timeval *t)
{
  int result = boule_wait_for_file(file, events, t ? t->tv_sec + t->tv_usec / 1e6 : -1);
  if (result < 0) rb_errno_set(EBADF);
  return result;
}
int rb_thread_wait_fd(int file) { return rb_wait_for_single_fd(file, RUBY_IO_READABLE, NULL); }
int rb_thread_fd_writable(int file) { return rb_wait_for_single_fd(file, RUBY_IO_WRITABLE, NULL); }

#ifdef _WIN32
/* Sets of sockets, as Windows has them */
void rb_fd_init(rb_fdset_t *set) { set->capa = 0; set->fdset = xcalloc(1, sizeof(fd_set)); }
void rb_fd_term(rb_fdset_t *set) { xfree(set->fdset); set->fdset = NULL; set->capa = 0; }
static void set_resize(rb_fdset_t *set, int count)
{
  if (count <= FD_SETSIZE || count <= set->capa) return;
  set->capa = (count + FD_SETSIZE - 1) / FD_SETSIZE * FD_SETSIZE;
  set->fdset = xrealloc(set->fdset, offsetof(fd_set, fd_array) + set->capa * sizeof(SOCKET));
}
void rb_fd_set(int file, rb_fdset_t *set)
{
  SOCKET s = rb_w32_get_osfhandle(file);
  for (unsigned i = 0; i < set->fdset->fd_count; i++)
    if (set->fdset->fd_array[i] == s) return;
  set_resize(set, set->fdset->fd_count + 1);
  set->fdset->fd_array[set->fdset->fd_count++] = s;
}
void rb_w32_fd_copy(rb_fdset_t *to, const fd_set *from, int files)
{
  set_resize(to, from->fd_count);
  memcpy(to->fdset, from, offsetof(fd_set, fd_array) + from->fd_count * sizeof(SOCKET));
}
void rb_w32_fd_dup(rb_fdset_t *to, const rb_fdset_t *from) { rb_w32_fd_copy(to, from->fdset, 0); }
#else
/* Sets of files, which grow. They are arrays of bits. The macros of the C library refuse files after FD_SETSIZE, if it is told to check */
#define SET_BITS (8 * (int)sizeof(uint64_t))
static size_t set_size(int files)
{
  size_t size = files > 0 ? ((size_t)files + SET_BITS - 1) / SET_BITS * sizeof(uint64_t) : 0;
  return size < sizeof(fd_set) ? sizeof(fd_set) : size;
}
static uint64_t *set_word(const rb_fdset_t *set, int file) { return (uint64_t *)set->fdset + file / SET_BITS; }
static void set_resize(rb_fdset_t *set, int files)
{
  size_t before = set_size(set->maxfd), size = set_size(files);
  if (size > before) {
    set->fdset = xrealloc(set->fdset, size);
    memset((char *)set->fdset + before, 0, size - before);
  }
  if (files > set->maxfd) set->maxfd = files;
}
static void set_replace(rb_fdset_t *set, const fd_set *from, int files)
{
  size_t size = set_size(files);
  set->fdset = xrealloc(set->fdset, size);
  memcpy(set->fdset, from, size);
  set->maxfd = files;
}
void rb_fd_init(rb_fdset_t *set) { set->fdset = xcalloc(1, sizeof(fd_set)); set->maxfd = 0; }
void rb_fd_term(rb_fdset_t *set) { xfree(set->fdset); set->fdset = NULL; set->maxfd = 0; }
void rb_fd_zero(rb_fdset_t *set) { if (set->fdset) memset(set->fdset, 0, set_size(set->maxfd)); }
void rb_fd_set(int file, rb_fdset_t *set)
{
  set_resize(set, file + 1);
  *set_word(set, file) |= (uint64_t)1 << file % SET_BITS;
}
void rb_fd_clr(int file, rb_fdset_t *set) { if (file < set->maxfd) *set_word(set, file) &= ~((uint64_t)1 << file % SET_BITS); }
int rb_fd_isset(int file, const rb_fdset_t *set) { return file < set->maxfd && *set_word(set, file) >> file % SET_BITS & 1; }
void rb_fd_copy(rb_fdset_t *to, const fd_set *from, int files) { set_replace(to, from, files); }
void rb_fd_dup(rb_fdset_t *to, const rb_fdset_t *from) { set_replace(to, from->fdset, from->maxfd); }
int rb_fd_select(int files, rb_fdset_t *r, rb_fdset_t *w, rb_fdset_t *e, struct timeval *timeout)
{
  if (r) set_resize(r, files);
  if (w) set_resize(w, files);
  if (e) set_resize(e, files);
  return select(files, r ? r->fdset : NULL, w ? w->fdset : NULL, e ? e->fdset : NULL, timeout);
}
#endif

void boule_sleep(double seconds);
int boule_select(int files, void *r, void *w, void *e, double seconds);
/* Negative times are very long ones, as in CRuby */
static double seconds_of(const struct timeval *t) { return !t || t->tv_sec < 0 || t->tv_usec < 0 ? -1 : t->tv_sec + t->tv_usec / 1e6; }
void rb_thread_wait_for(struct timeval t) { boule_sleep(seconds_of(&t)); }
void rb_thread_sleep(int seconds) { rb_thread_wait_for(rb_time_timeval(RB_INT2NUM(seconds))); }
void rb_thread_sleep_forever(void) { boule_sleep(-1); }
int rb_thread_fd_select(int files, rb_fdset_t *r, rb_fdset_t *w, rb_fdset_t *e, struct timeval *timeout)
{
  if (!r && !w && !e) {
    boule_sleep(seconds_of(timeout));
    return 0;
  }
#ifndef _WIN32
  if (r) set_resize(r, files);
  if (w) set_resize(w, files);
  if (e) set_resize(e, files);
#endif
  int result = files < 0 ? -1 : boule_select(files, r ? r->fdset : NULL, w ? w->fdset : NULL, e ? e->fdset : NULL, seconds_of(timeout));
  if (result < 0) rb_errno_set(files < 0 ? EINVAL : EBADF);
  return result;
}
void rb_thread_fd_close(int file) {}

void boule_check_file(VALUE io, int reads, int writes);
VALUE boule_io_path(VALUE io, int kept);
VALUE boule_io_writer(VALUE io);
VALUE rb_io_get_write_io(VALUE io)
{
  Check_Type(io, T_FILE);
  boule_check_file(io, 0, 0);
  return boule_io_writer(io);
}
#ifdef BOULE_IL /* an rb_io_t is the IO itself: see include/ruby/io.h */
#define OBJECT_OF(file) ((VALUE)(file))
struct boule_open_file *boule_open_file(VALUE io)
{
  Check_Type(io, T_FILE);
  boule_check_file(io, 0, 0);
  return (struct boule_open_file *)io;
}
#else
#define OBJECT_OF(file) ((file)->self)
struct boule_file { struct RFile object; struct rb_io io; };
struct boule_file *boule_io_memory(VALUE io, long size, int *state, int (*close)(struct boule_file *, int));
void boule_io_settle(VALUE io);

/* A FILE has a file number of its own, as fclose closes that. The IO closes both, or only this one if it goes on with another file. This runs in any thread,
   also in one that Ruby knows nothing about.
   goes_on: -1 if the file is one of rb_io_make_open_file that Ruby has never used */
static int close_file(struct boule_file *f, int goes_on)
{
  if (goes_on < 0) {
    if (f->io.fd > 2) close(f->io.fd);
    goes_on = 0;
  }
  FILE *file = f->io.stdio_file;
  f->io.stdio_file = NULL;
  if (!goes_on) f->io.fd = -1;
  if (!file) return 0;
  return (file == stdin || file == stdout || file == stderr ? fflush(file) : fclose(file)) ? rb_errno() : 0;
}

/* It is there for as long as the IO, and has what is so now. Without a file number if that is closed */
struct RFile *boule_file(VALUE io)
{
  int state[4]; /* the number of the file, the mode, the process and the line */
  Check_Type(io, T_FILE);
  struct boule_file *f = boule_io_memory(io, sizeof *f, state, close_file);
  if (state[0] == -3) return &f->object; /* rb_io_make_open_file has made it, and the extension has not given it a file yet */
  f->object.basic.flags = T_FILE;
  *(VALUE *)&f->object.basic.klass = rb_obj_class(io);
  f->object.fptr = state[0] == -2 ? NULL : &f->io; /* before initialize */
  f->io.self = io;
  f->io.fd = state[0];
  f->io.mode = state[1];
  f->io.pid = state[2];
  f->io.lineno = state[3];
  f->io.pathv = boule_io_path(io, 1);
  f->io.timeout = state[0] < 0 ? Qnil : rb_io_timeout(io);
  return &f->object;
}
struct rb_io *boule_open_file(VALUE io)
{
  Check_Type(io, T_FILE);
  boule_check_file(io, 0, 0);
  return boule_file(io)->fptr;
}

void boule_io_made(VALUE io, int *number, int *mode);
struct rb_io *rb_io_make_open_file(VALUE io)
{
  struct RFile *f = boule_file(io);
  if (f->fptr) rb_raise(rb_eIOError, "the IO is open already: rb_io_make_open_file works only for a new one");
  struct rb_io *file = &((struct boule_file *)f)->io;
  file->fd = -1;
  file->mode = 0;
  boule_io_made(io, &file->fd, (int *)&file->mode);
  return f->fptr = file;
}

FILE *rb_io_stdio_file(struct rb_io *file)
{
  boule_io_settle(file->self); /* what Ruby has not written yet comes first, and what it has read ahead is still to be read */
  if (file->stdio_file) return file->stdio_file;
  if (file->fd >= 0 && file->fd <= 2) return file->stdio_file = file->fd == 0 ? stdin : file->fd == 1 ? stdout : stderr;
  int reads = file->mode & FMODE_READABLE, writes = file->mode & FMODE_WRITABLE, number = fcntl(file->fd, F_DUPFD_CLOEXEC, 3);
#ifdef _WIN32 /* Ruby changes the ends of lines itself, and C has to do that for its own */
  if (number >= 0) _setmode(number, file->mode & FMODE_BINMODE ? _O_BINARY : _O_TEXT);
#endif
  FILE *f = number < 0 ? NULL : fdopen(number, !writes ? "r" : reads ? "r+" : file->mode & FMODE_APPEND ? "a" : "w");
  if (!f) {
    int error = rb_errno();
    if (number >= 0) close(number);
    rb_syserr_fail(error, NULL);
  }
  return file->stdio_file = f;
}
#endif

void boule_io_state(VALUE io, int *state);
int rb_io_mode(VALUE io)
{
  int state[4];
  Check_Type(io, T_FILE);
  boule_check_file(io, 0, 0);
  boule_io_state(io, state);
  return state[1];
}
VALUE rb_io_path(VALUE io)
{
  Check_Type(io, T_FILE);
  return boule_io_path(io, 0);
}
void (rb_io_check_closed)(struct rb_io *file) { boule_check_file(OBJECT_OF(file), 0, 0); }
void (rb_io_check_readable)(struct rb_io *file) { boule_check_file(OBJECT_OF(file), 1, 0); }
void (rb_io_check_char_readable)(struct rb_io *file) { boule_check_file(OBJECT_OF(file), 1, 0); }
void (rb_io_check_byte_readable)(struct rb_io *file) { boule_check_file(OBJECT_OF(file), 1, 0); }
void (rb_io_check_writable)(struct rb_io *file) { boule_check_file(OBJECT_OF(file), 0, 1); }
void (rb_io_set_nonblock)(struct rb_io *file) { rb_funcall(OBJECT_OF(file), rb_intern("__nonblock="), 1, Qtrue); }

/* Waits if that is what the number of the error says */
VALUE rb_io_maybe_wait(int error, VALUE io, VALUE events, VALUE timeout)
{
  boule_check_file(io, 0, 0);
  if (error == EINTR) {
    rb_thread_check_ints();
    return events;
  }
  if (error != EAGAIN && error != EWOULDBLOCK) return Qnil;
  if (NIL_P(timeout)) timeout = rb_io_timeout(io);
  return rb_io_wait(io, events, timeout);
}
static int maybe_wait(int error, VALUE io, int event, VALUE timeout, const char *what)
{
  VALUE result = rb_io_maybe_wait(error, io, RB_INT2NUM(event), timeout);
  if (result == Qfalse) rb_raise(rb_eIOTimeoutError, "Timed out waiting for IO to become %s!", what);
  return NIL_P(result) ? 0 : RB_NUM2INT(result);
}
int rb_io_maybe_wait_readable(int error, VALUE io, VALUE timeout) { return maybe_wait(error, io, RUBY_IO_READABLE, timeout, "readable"); }
int rb_io_maybe_wait_writable(int error, VALUE io, VALUE timeout) { return maybe_wait(error, io, RUBY_IO_WRITABLE, timeout, "writable"); }

/* ---- Ractors. Each keeps the values of extensions among its own, under names that Ruby code does not use. Each extension has a copy of this file,
   so only the address of a key, which is never freed, is different in all of them */

static VALUE ractor_class(void)
{
  static VALUE c;
  return c ? c : (c = rb_path2class("Ractor"));
}
struct rb_ractor_local_key_struct { VALUE name; rb_data_type_t type; };
static rb_ractor_local_key_t local_key(const struct rb_ractor_local_storage_type *type)
{
  struct rb_ractor_local_key_struct *key = ZALLOC(struct rb_ractor_local_key_struct);
  char name[40];
  snprintf(name, sizeof name, " extension %llx", (unsigned long long)(uintptr_t)key);
  key->name = ID2SYM(rb_intern(name));
  key->type.wrap_struct_name = "ractor_local";
  if (type) { key->type.function.dmark = type->mark; key->type.function.dfree = type->free; }
  return key;
}
static VALUE local_get(rb_ractor_local_key_t key) { return rb_funcall(ractor_class(), rb_intern("[]"), 1, key->name); }
static void local_set(rb_ractor_local_key_t key, VALUE v) { rb_funcall(ractor_class(), rb_intern("[]="), 2, key->name, v); }

/* An object owns the pointer, so it is freed some time after the Ractor has ended */
rb_ractor_local_key_t rb_ractor_local_storage_ptr_newkey(const struct rb_ractor_local_storage_type *type) { return local_key(type); }
void *rb_ractor_local_storage_ptr(rb_ractor_local_key_t key)
{
  VALUE owner = local_get(key);
  return NIL_P(owner) ? NULL : RTYPEDDATA_GET_DATA(owner);
}
void rb_ractor_local_storage_ptr_set(rb_ractor_local_key_t key, void *value)
{
  VALUE owner = local_get(key);
  if (NIL_P(owner)) local_set(key, TypedData_Wrap_Struct(rb_cObject, &key->type, value));
  else RTYPEDDATA_DATA(owner) = value;
}

/* In an Array, which tells whether there is one */
rb_ractor_local_key_t rb_ractor_local_storage_value_newkey(void) { return local_key(NULL); }
bool rb_ractor_local_storage_value_lookup(rb_ractor_local_key_t key, VALUE *value)
{
  VALUE kept = local_get(key);
  if (NIL_P(kept)) return false;
  *value = rb_ary_entry(kept, 0);
  return true;
}
VALUE rb_ractor_local_storage_value(rb_ractor_local_key_t key)
{
  VALUE value = Qnil;
  rb_ractor_local_storage_value_lookup(key, &value);
  return value;
}
void rb_ractor_local_storage_value_set(rb_ractor_local_key_t key, VALUE value) { local_set(key, rb_ary_new_from_args(1, value)); }

HIDDEN bool rb_ractor_shareable_p_continue(VALUE v) { return RTEST(rb_funcall(ractor_class(), rb_intern("shareable?"), 1, v)); }

/* Asking whether it is shareable sets RUBY_FL_SHAREABLE for RB_OBJ_SHAREABLE_P. */
VALUE rb_ractor_make_shareable(VALUE v)
{
  rb_funcall(ractor_class(), rb_intern("make_shareable"), 1, v);
  rb_ractor_shareable_p_continue(v);
  return v;
}
VALUE rb_ractor_make_shareable_copy(VALUE v)
{
  VALUE options = rb_hash_new(), a[2] = {v, options};
  rb_hash_aset(options, ID2SYM(rb_intern("copy")), Qtrue);
  return rb_funcallv_kw(ractor_class(), rb_intern("make_shareable"), 2, a, RB_PASS_KEYWORDS);
}

/* All Ractors have the same ones */
VALUE rb_ractor_stdin(void) { return rb_gv_get("$stdin"); }
VALUE rb_ractor_stdout(void) { return rb_gv_get("$stdout"); }
VALUE rb_ractor_stderr(void) { return rb_gv_get("$stderr"); }
void rb_ractor_stdin_set(VALUE io) { rb_gv_set("$stdin", io); }
void rb_ractor_stdout_set(VALUE io) { rb_gv_set("$stdout", io); }
void rb_ractor_stderr_set(VALUE io) { rb_gv_set("$stderr", io); }

/* ---- other functions that are methods of Ruby */

#define CALL(receiver, name, ...) rb_funcall(receiver, rb_intern(name), __VA_ARGS__)

void rb_define_attr(VALUE module, const char *name, int read, int write)
{
  VALUE s = ID2SYM(rb_intern(name));
  if (read) CALL(module, "attr_reader", 1, s);
  if (write) CALL(module, "attr_writer", 1, s);
}

void rb_attr(VALUE module, ID name, int read, int write, int scoped)
{
  if (read) CALL(module, "attr_reader", 1, ID2SYM(name));
  if (write) CALL(module, "attr_writer", 1, ID2SYM(name));
}

VALUE rb_class_superclass(VALUE class) { return CALL(class, "superclass", 0); }

VALUE rb_eval_string(const char *code) { return CALL(CALL(rb_const_get(rb_cObject, rb_intern("TOPLEVEL_BINDING")), "dup", 0), "eval", 2, rb_str_new_cstr(code), rb_str_new_cstr("eval")); }
static VALUE evaluate(VALUE code) { return rb_eval_string((const char *)code); }
VALUE rb_eval_string_protect(const char *code, int *state) { return rb_protect(evaluate, (VALUE)code, state); }
VALUE rb_proc_call_kw(VALUE p, VALUE a, int keywords) { return rb_funcallv_kw(p, rb_intern("call"), (int)RARRAY_LEN(a), RARRAY_CONST_PTR(a), keywords); }

VALUE rb_ary_each(VALUE a)
{
  for (long i = 0; i < RARRAY_LEN(a); i++) rb_yield(rb_ary_entry(a, i));
  return a;
}

VALUE boule_known_symbol(VALUE s);
VALUE rb_check_symbol(volatile VALUE *name)
{
  if (RB_SYMBOL_P(*name)) return *name;
  if (!RB_TYPE_P(*name, T_STRING)) {
    VALUE s = rb_check_string_type(*name);
    if (NIL_P(s)) rb_raise(rb_eTypeError, "%+"PRIsVALUE" is not a symbol nor a string", *name);
    *name = s;
  }
  return boule_known_symbol(*name);
}
ID rb_check_id(volatile VALUE *name)
{
  VALUE v = rb_check_symbol(name);
  return NIL_P(v) ? 0 : rb_sym2id(v);
}
ID rb_check_id_cstr(const char *p, long n, rb_encoding *e)
{
  VALUE v = rb_check_symbol_cstr(p, n, e);
  return NIL_P(v) ? 0 : rb_sym2id(v);
}
VALUE rb_check_symbol_cstr(const char *p, long n, rb_encoding *e) { return boule_known_symbol(rb_enc_str_new(p, n, e)); }

static long long seconds(VALUE v, int interval)
{
  long long n = NUM2TIMET(v);
  if (interval && n < 0) rb_raise(rb_eArgError, "time interval must not be negative");
  return n;
}
static struct timespec timespec_of(VALUE time, int interval)
{
  if (RB_INTEGER_TYPE_P(time)) return (struct timespec){seconds(time, interval), 0};
  if (RB_FLOAT_TYPE_P(time)) {
    double x = RFLOAT_VALUE(time);
    if (interval && x < 0) rb_raise(rb_eArgError, "time interval must not be negative");
    if (!(x > -9.2e18 && x < 9.2e18)) rb_raise(rb_eRangeError, "%f out of Time range", x);
    struct timespec t = {(time_t)x, 0};
    double rest = x - t.tv_sec;
    t.tv_nsec = rest * 1e9 + (rest < 0 ? -0.5 : 0.5);
    if (t.tv_nsec < 0) t.tv_nsec += 1000000000, t.tv_sec--;
    if (t.tv_nsec >= 1000000000) t.tv_nsec -= 1000000000, t.tv_sec++;
    return t;
  }
  VALUE one = INT2FIX(1), parts = rb_check_funcall(time, rb_intern("divmod"), 1, &one);
  if (parts == Qundef || NIL_P(parts = rb_check_array_type(parts))) rb_raise(rb_eTypeError, "can't convert %"PRIsVALUE" into %s", rb_obj_class(time), interval ? "time interval" : "time");
  long long whole = seconds(rb_ary_entry(parts, 0), interval);
  return (struct timespec){whole, NUM2LONG(CALL(rb_ary_entry(parts, 1), "*", 1, INT2FIX(1000000000)))};
}
struct timespec rb_time_timespec(VALUE time)
{
  if (RTEST(rb_obj_is_kind_of(time, rb_cTime))) return (struct timespec){NUM2TIMET(CALL(time, "to_i", 0)), NUM2LONG(CALL(time, "nsec", 0))};
  return timespec_of(time, 0);
}
struct timespec rb_time_timespec_interval(VALUE time) { return timespec_of(time, 1); }
struct timeval rb_time_timeval(VALUE time)
{
  struct timespec t = rb_time_timespec(time);
  return (struct timeval){t.tv_sec, t.tv_nsec / 1000};
}
struct timeval rb_time_interval(VALUE time)
{
  struct timespec t = timespec_of(time, 1);
  return (struct timeval){t.tv_sec, t.tv_nsec / 1000};
}

VALUE boule_time(long long seconds, long long nanoseconds);
/* offset: INT_MAX for local time, INT_MAX - 1 for UTC */
VALUE rb_time_timespec_new(const struct timespec *t, int offset)
{
  VALUE time = boule_time(t->tv_sec, t->tv_nsec);
  if (offset == INT_MAX) return time;
  if (offset == INT_MAX - 1) return CALL(time, "utc", 0);
  if (offset <= -86400 || offset >= 86400) rb_raise(rb_eArgError, "utc_offset out of range");
  return CALL(time, "localtime", 1, INT2NUM(offset));
}

VALUE rb_time_nano_new(time_t seconds, long rest)
{
  long whole = rest / 1000000000;
  rest %= 1000000000;
  if (rest < 0) rest += 1000000000, whole--;
  return rb_time_timespec_new(&(struct timespec){seconds + whole, rest}, INT_MAX);
}
VALUE rb_time_new(time_t seconds, long rest)
{
  long whole = rest / 1000000;
  return rb_time_nano_new(seconds + whole, rest % 1000000 * 1000);
}
VALUE rb_time_num_new(VALUE time, VALUE offset)
{
  VALUE a[2] = {time, rb_hash_new()};
  if (NIL_P(offset)) return CALL(rb_cTime, "at", 1, time);
  rb_hash_aset(a[1], ID2SYM(rb_intern("in")), offset);
  return rb_funcallv_kw(rb_cTime, rb_intern("at"), 2, a, RB_PASS_KEYWORDS);
}
VALUE rb_time_utc_offset(VALUE time) { return CALL(time, "utc_offset", 0); }

VALUE rb_str_to_str(VALUE v) { return rb_convert_type(v, T_STRING, "String", "to_str"); }
VALUE rb_str_length(VALUE s) { return CALL(s, "length", 0); }
int rb_str_cmp(VALUE a, VALUE b) { return FIX2INT(CALL(a, "<=>", 1, b)); }
ID rb_intern_str(VALUE s) { return rb_sym2id(rb_str_intern(s)); }
VALUE rb_obj_encoding(VALUE v)
{
  int i = rb_enc_get_index(v);
  if (i < 0) rb_raise(rb_eTypeError, "unknown encoding");
  return rb_enc_from_encoding(encoding(i));
}
void rb_must_asciicompat(VALUE s)
{
  int i = rb_enc_get_index(s);
  if (i < 0) rb_raise(rb_eTypeError, "not encoding capable object");
  if (!rb_enc_asciicompat(encoding(i))) rb_raise(rb_eEncCompatError, "ASCII incompatible encoding: %s", rb_enc_name(encoding(i)));
}

VALUE rb_ary_to_ary(VALUE v)
{
  VALUE a = rb_check_array_type(v);
  return NIL_P(a) ? rb_ary_new_from_args(1, v) : a;
}
VALUE rb_ary_aref(int argc, const VALUE *argv, VALUE a)
{
  rb_check_arity(argc, 1, 2);
  return rb_funcallv(a, rb_intern("[]"), argc, argv);
}
VALUE rb_hash_fetch(VALUE h, VALUE k) { return CALL(h, "fetch", 1, k); }
st_index_t rb_hash_start(st_index_t n) { return rb_memhash("", 0) + n; } /* another one in each process */
VALUE rb_set_new_capa(size_t n) { return CALL(rb_cSet, "new", 0); }
VALUE rb_set_new(void) { return rb_set_new_capa(0); }
bool rb_set_add(VALUE set, VALUE v) { return !NIL_P(CALL(set, "add?", 1, v)); }

VALUE rb_equal(VALUE a, VALUE b) { return a == b || RTEST(CALL(a, "==", 1, b)) ? Qtrue : Qfalse; }
int rb_eql(VALUE a, VALUE b) { return a == b || RTEST(CALL(a, "eql?", 1, b)); }
VALUE rb_obj_id(VALUE v) { return CALL(v, "__id__", 0); }
VALUE rb_obj_init_copy(VALUE v, VALUE from)
{
  if (v == from) return v;
  rb_check_frozen(v);
  if (TYPE(v) != TYPE(from) || rb_obj_class(v) != rb_obj_class(from)) rb_raise(rb_eTypeError, "initialize_copy should take same class object");
  return v;
}

static long to_short(VALUE v, long least, long most, const char *type)
{
  unsigned long n = rb_num2ulong(v);
  int negative = RB_FLOAT_TYPE_P(v) ? RFLOAT_VALUE(v) <= -1 : RB_TYPE_P(v, T_BIGNUM) ? !rb_big_sign(v) : (long)n < 0;
  if (negative && (long)n < least) rb_raise(rb_eRangeError, "integer %ld too small to convert to '%s'", (long)n, type);
  if (!negative && n > (unsigned long)most) rb_raise(rb_eRangeError, "integer %lu too big to convert to '%s'", n, type);
  return (long)n;
}
unsigned short rb_num2ushort(VALUE v) { return to_short(v, SHRT_MIN, USHRT_MAX, "unsigned short"); }
/* Like strtod of C, but without inf and nan, and with a point in every language */
#undef strtod
double ruby_strtod(const char *text, char **end)
{
  const char *s = text, *point = localeconv()->decimal_point;
  while (ISSPACE(*s)) s++;
  const char *number = s + (*s == '-' || *s == '+');
  int ok = ISDIGIT(number[number[0] == '.']);
  if (number[0] == '0' && (number[1] | 32) == 'x') {
    const char *first = number + 2, *p = first;
    while (ISXDIGIT(*p)) p++;
    if (*p == '.') while (ISXDIGIT(*++p));
    ok = p > first;
    int digits = p - first > (*first == '.');
    if ((*p | 32) == 'p') { /* without a number after it, nothing counts */
      p += 1 + (p[1] == '-' || p[1] == '+');
      if (!ISDIGIT(*p)) ok = 0;
      while (ISDIGIT(*p)) p++;
    }
    if (ok && !digits) { /* "0x." is 0 */
      if (end) *end = (char *)p;
      return *s == '-' ? -0.0 : 0;
    }
  }
  if (!ok) {
    if (end) *end = (char *)text;
    return 0;
  }
  rb_errno_set(0);
  if (!strcmp(point, ".")) return strtod(s, end);

  long before = strcspn(s, "."), n = strspn(s, "+-.0123456789abcdefABCDEFxXpP"), wide = strlen(point);
  char *copy = ALLOC_N(char, n + wide + 1), *stop;
  if (before < n) snprintf(copy, n + wide + 1, "%.*s%s%.*s", (int)before, s, point, (int)(n - before - 1), s + before + 1);
  else snprintf(copy, n + 1, "%s", s);
  double d = strtod(copy, &stop);
  long used = stop - copy;
  if (end) *end = (char *)s + (before < n && used > before ? used - wide + 1 : used);
  xfree(copy);
  return d;
}
VALUE rb_fix2str(VALUE v, int base) { return rb_big2str(v, base); }
VALUE rb_dbl2big(double d) { return CALL(DBL2NUM(d), "to_i", 0); }
#undef rb_complex_new
VALUE rb_complex_new(VALUE a, VALUE b) { return CALL(rb_cComplex, "rect", 2, a, b); }
VALUE rb_range_new(VALUE first, VALUE last, int without_last) { return CALL(rb_cRange, "new", 3, first, last, without_last ? Qtrue : Qfalse); }

void rb_extend_object(VALUE v, VALUE module) { rb_include_module(rb_singleton_class(v), module); }
void rb_alias(VALUE c, ID name, ID old)
{
  if (NIL_P(c)) rb_raise(rb_eTypeError, "no class to make alias");
  rb_define_alias(c, rb_id2name(name), rb_id2name(old));
}
VALUE rb_define_class_id(ID name, VALUE super) { return rb_class_new(super ? super : rb_cObject); } /* C names it later, with rb_const_set */
VALUE rb_define_module_id(ID name) { return rb_module_new(); }
VALUE rb_define_class_id_under(VALUE scope, ID name, VALUE super) { return rb_define_class_under(scope, rb_id2name(name), super); }
VALUE rb_mod_remove_const(VALUE c, VALUE name) { return CALL(c, "remove_const", 1, name); }
VALUE rb_const_remove(VALUE c, ID name) { return rb_mod_remove_const(c, ID2SYM(name)); }

#undef rb_name_error
void rb_name_error(ID name, const char *format, ...) { MESSAGE(s, format) rb_exc_raise(CALL(rb_eNameError, "new", 2, s, ID2SYM(name))); }
static ID class_variable(VALUE c, const char *name)
{
  if (name[0] != '@' || name[1] != '@' || !name[2] || (name[2] >= '0' && name[2] <= '9'))
    rb_name_error(rb_intern(name), "wrong class variable name %s", name);
  return rb_intern(name);
}
VALUE rb_cv_get(VALUE c, const char *name) { return rb_cvar_get(c, class_variable(c, name)); }
void rb_cv_set(VALUE c, const char *name, VALUE v) { rb_cvar_set(c, class_variable(c, name), v); }
void rb_define_class_variable(VALUE c, const char *name, VALUE v) { rb_cv_set(c, name, v); }

st_index_t rb_ivar_count(VALUE v) { return RB_SPECIAL_CONST_P(v) ? 0 : RARRAY_LEN(rb_obj_instance_variables(v)); }
void rb_ivar_foreach(VALUE v, int (*f)(ID name, VALUE value, st_data_t data), st_data_t data)
{
  if (RB_SPECIAL_CONST_P(v)) return;
  VALUE names;
  if (RB_TYPE_P(v, T_CLASS) || RB_TYPE_P(v, T_MODULE)) {
    names = CALL(v, "class_variables", 1, Qfalse);
    for (long i = 0; i < RARRAY_LEN(names); i++) {
      ID name = SYM2ID(rb_ary_entry(names, i));
      if (f(name, rb_cvar_get(v, name), data) == ST_STOP) return;
    }
  }
  names = rb_obj_instance_variables(v);
  for (long i = 0; i < RARRAY_LEN(names); i++) {
    ID name = SYM2ID(rb_ary_entry(names, i));
    if (RTEST(rb_ivar_defined(v, name)) && f(name, rb_ivar_get(v, name), data) == ST_STOP) return;
  }
}
VALUE rb_struct_s_members(VALUE c) { return rb_obj_freeze(CALL(c, "members", 0)); }
VALUE rb_struct_alloc_noinit(VALUE c) { return rb_obj_alloc(c); }

VALUE rb_io_get_io(VALUE v) { return rb_convert_type(v, T_FILE, "IO", "to_io"); }
VALUE rb_io_check_io(VALUE v) { return rb_check_convert_type(v, T_FILE, "IO", "to_io"); }
VALUE rb_io_close(VALUE io) { CALL(io, "close", 0); return Qnil; }
void rb_update_max_fd(int file) {} /* CRuby closes files up to that number in a new process. .NET knows its own */
void rb_glob(const char *pattern, void (*f)(const char *path, VALUE data, void *encoding), VALUE data)
{
  VALUE all = CALL(rb_cDir, "glob", 1, rb_str_new_cstr(pattern));
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE path = rb_ary_entry(all, i);
    f(StringValueCStr(path), data, (void *)rb_ascii8bit_encoding());
  }
}

#undef rb_gc
void rb_gc(void) { CALL(rb_mGC, "start", 0); }
VALUE rb_gc_start(void) { rb_gc(); return Qnil; }
VALUE rb_gc_enable(void) { return CALL(rb_mGC, "enable", 0); }
VALUE rb_gc_disable(void) { return CALL(rb_mGC, "disable", 0); }

VALUE rb_mutex_new(void) { return CALL(rb_path2class("Thread::Mutex"), "new", 0); }
static VALUE mutex(VALUE v)
{
  static const rb_data_type_t type = {"mutex"};
  if (!RTEST(rb_obj_is_kind_of(v, rb_path2class("Thread::Mutex")))) rb_check_typeddata(v, &type);
  return v;
}
VALUE rb_mutex_locked_p(VALUE m) { return CALL(mutex(m), "locked?", 0); }
VALUE rb_mutex_trylock(VALUE m) { return CALL(mutex(m), "try_lock", 0); }
VALUE rb_mutex_lock(VALUE m) { return CALL(mutex(m), "lock", 0); }
VALUE rb_mutex_unlock(VALUE m) { return CALL(mutex(m), "unlock", 0); }
VALUE rb_mutex_synchronize(VALUE m, VALUE (*f)(VALUE), VALUE v)
{
  rb_mutex_lock(m);
  return rb_ensure(f, v, rb_mutex_unlock, m);
}
void rb_thread_schedule(void) { CALL(rb_cThread, "pass", 0); }
int rb_thread_alone(void) { return RARRAY_LEN(CALL(rb_cThread, "list", 0)) == 1; }

struct at_end { void (*f)(VALUE); VALUE data; };
static void mark_at_end(void *p) { rb_gc_mark(((struct at_end *)p)->data); }
static const rb_data_type_t at_end_type = {"at_end", {mark_at_end, RUBY_DEFAULT_FREE}};
static VALUE run_at_end(RB_BLOCK_CALL_FUNC_ARGLIST(none, v))
{
  struct at_end *end = RTYPEDDATA_GET_DATA(v);
  end->f(end->data);
  return Qnil;
}
void rb_set_end_proc(void (*f)(VALUE), VALUE data)
{
  struct at_end *end;
  VALUE v = TypedData_Make_Struct(0, struct at_end, &at_end_type, end);
  end->f = f;
  RB_OBJ_WRITE(v, &end->data, data);
  rb_block_call(rb_mKernel, rb_intern("at_exit"), 0, NULL, run_at_end, v);
}

#undef rb_assert_failure
void rb_assert_failure(const char *file, int line, const char *name, const char *text)
{
  rb_bug("Assertion Failed: %s:%d:%s%s%s", file, line, name ? name : "", name ? ":" : "", text);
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

VALUE rb_ary_freeze(VALUE a) { return rb_obj_freeze(a); }
#undef rb_attr_get
VALUE rb_attr_get(VALUE o, ID name) { return rb_ivar_get(o, name); }
VALUE rb_ary_new(void) { return rb_ary_new_capa(0); }
VALUE rb_str_new_static(const char *p, long n) { return rb_str_new(p, n); }
VALUE rb_str_new_cstr(const char *p) { return rb_str_new(p, strlen(p)); }
VALUE rb_exc_new_cstr(VALUE class, const char *p) { return rb_exc_new(class, p, strlen(p)); }
ID rb_intern(const char *p) { return rb_intern2(p, strlen(p)); }
void rb_ext_ractor_safe(bool safe) {}
void rb_define_global_const(const char *name, VALUE v) { rb_define_const(rb_cObject, name, v); }

void boule_str_terminate(VALUE);
char *rb_string_value_cstr(volatile VALUE *v)
{
  char *p = rb_string_value_ptr(v);
  long n = RSTRING_LEN(*v), wide = rb_enc_mbminlen(rb_enc_get(*v));
  if (wide > 1) {
    static const char zero[4];
    for (long i = 0; i + wide <= n; i += wide)
      if (!memcmp(p + i, zero, wide)) rb_raise(rb_eArgError, "string contains null char");
    boule_str_terminate(*v);
    return RSTRING_PTR(*v);
  }
  if (memchr(p, 0, n))
    rb_raise(rb_eArgError, "string contains null byte");
  if (p[n]) p[n] = 0; /* C has written there and not said so with rb_str_set_len */
  return p;
}

long rb_fix2int(VALUE v) { return rb_num2int(v); }

enum { PUBLIC, PRIVATE, PROTECTED };
void boule_define(VALUE module, const char *name, void *f, int arity, int visibility);
static VALUE not_here(int argc, const VALUE *argv, VALUE self) { rb_notimplement(); }
static void define(VALUE module, const char *name, void *f, int arity, int visibility)
{
  int missing = f == (void *)rb_f_notimplement;
  if (missing) f = (void *)not_here, arity = -1;
  boule_define(module, name, f, arity, visibility | (fits(f, arity) ? 0 : 4) | (missing ? 8 : 0)); /* 4: call it with boule_call_any */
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

/* ---- small ones that gems need */

unsigned long rb_fix2uint(VALUE v) { return rb_num2uint(v); }
int boule_id_kind(ID id);
int rb_is_const_id(ID id) { return boule_id_kind(id) == 1; }
int rb_is_class_id(ID id) { return boule_id_kind(id) == 2; }
int rb_is_instance_id(ID id) { return boule_id_kind(id) == 3; }
int rb_is_global_id(ID id) { return boule_id_kind(id) == 4; }
int rb_is_attrset_id(ID id) { return boule_id_kind(id) == 5; }
int rb_is_local_id(ID id) { return boule_id_kind(id) == 6; }
VALUE rb_funcall_passing_block(VALUE receiver, ID method, int argc, const VALUE *argv)
{
  return rb_block_given_p() ? rb_funcall_with_block(receiver, method, argc, argv, rb_block_proc()) : rb_funcallv_public(receiver, method, argc, argv);
}
VALUE rb_mod_module_eval(int argc, const VALUE *argv, VALUE module)
{
  return rb_funcall_passing_block(module, rb_intern("module_eval"), argc, argv);
}
int rb_proc_arity(VALUE p) { return RB_NUM2INT(CALL(p, "arity", 0)); }
VALUE rb_proc_lambda_p(VALUE p) { return CALL(p, "lambda?", 0); }

/* The number of words that a whole number has without its sign, and how many bits are left in the first one */
size_t rb_absint_numwords(VALUE v, size_t bits, size_t *left)
{
  if (!bits) return -1;
  size_t n = NUM2SIZET(CALL(CALL(rb_to_int(v), "abs", 0), "bit_length", 0));
  if (left) *left = (bits - n % bits) % bits;
  return n / bits + (n % bits != 0);
}

/* The bytes as they are, whatever encoding and line ends the IO has */
void boule_write_bytes(VALUE io, const void *p, long n);
ssize_t rb_io_bufwrite(VALUE io, const void *p, size_t n)
{
  Check_Type(io, T_FILE);
  boule_write_bytes(io, p, n);
  return n;
}

/* false: every thread has one of the system for itself already */
bool rb_thread_lock_native_thread(void) { return false; }

int rb_arithmetic_sequence_extract(VALUE o, rb_arithmetic_sequence_components_t *c)
{
  static VALUE sequence;
  if (!sequence) sequence = rb_path2class("Enumerator::ArithmeticSequence");
  if (rb_obj_is_kind_of(o, sequence)) {
    c->begin = CALL(o, "begin", 0);
    c->end = CALL(o, "end", 0);
    c->step = CALL(o, "step", 0);
    c->exclude_end = RTEST(CALL(o, "exclude_end?", 0));
    return 1;
  }
  if (!rb_range_values(o, &c->begin, &c->end, &c->exclude_end)) return 0;
  c->step = INT2FIX(1);
  return 1;
}

/* Tells f if the same method calls this again for the same object, or the same two, while it runs */
struct recursion { VALUE (*f)(VALUE, VALUE, int); VALUE object, argument, running, key; };
static VALUE run_recursion(VALUE p)
{
  struct recursion *r = (struct recursion *)p;
  return r->f(r->object, r->argument, 0);
}
static VALUE end_recursion(VALUE p)
{
  struct recursion *r = (struct recursion *)p;
  return rb_hash_delete(r->running, r->key);
}
static VALUE recursion_in(VALUE *key, VALUE object, VALUE paired)
{
  ID name = rb_intern("running in C"), method = rb_frame_this_func(); /* Ruby does not see a variable without an @ */
  VALUE fiber = rb_fiber_current(), running = rb_ivar_defined(fiber, name) ? rb_ivar_get(fiber, name) : Qnil;
  if (NIL_P(running)) rb_ivar_set(fiber, name, running = rb_hash_new());
  *key = rb_ary_new_from_args(3, method ? ID2SYM(method) : Qnil, object, paired);
  return running;
}
static VALUE exec_recursive(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE paired, VALUE argument)
{
  VALUE key, running = recursion_in(&key, rb_obj_id(object), paired);
  if (RTEST(rb_hash_aref(running, key))) return f(object, argument, 1);
  rb_hash_aset(running, key, Qtrue);
  struct recursion r = {f, object, argument, running, key};
  return rb_ensure(run_recursion, (VALUE)&r, end_recursion, (VALUE)&r);
}
VALUE rb_exec_recursive(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE argument) { return exec_recursive(f, object, Qnil, argument); }
VALUE rb_exec_recursive_paired(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE paired, VALUE argument)
{
  return exec_recursive(f, object, rb_obj_id(paired), argument);
}

/* The same, but f is told in the first of all these calls: the others end at once */
struct first_call { VALUE (*f)(VALUE, VALUE, int); VALUE object, paired, argument; struct recursion r; };
static VALUE run_first(RB_BLOCK_CALL_FUNC_ARGLIST(tag, p))
{
  struct first_call *c = (struct first_call *)p;
  return exec_recursive(c->f, c->object, c->paired, c->argument);
}
static VALUE catch_first(VALUE p) { return rb_catch_obj(((struct first_call *)p)->r.object, run_first, p); }
static VALUE exec_recursive_outer(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE paired, VALUE argument)
{
  VALUE key, first, running = recursion_in(&key, rb_obj_id(object), paired);
  recursion_in(&first, Qnil, Qnil);
  VALUE tag = rb_hash_aref(running, first);
  if (!NIL_P(tag)) {
    if (RTEST(rb_hash_aref(running, key))) rb_throw_obj(tag, tag);
    return exec_recursive(f, object, paired, argument);
  }
  rb_hash_aset(running, first, tag = rb_obj_alloc(rb_cObject));
  struct first_call c = {f, object, paired, argument, {0, tag, 0, running, first}};
  VALUE result = rb_ensure(catch_first, (VALUE)&c, end_recursion, (VALUE)&c.r);
  return result == tag ? f(object, argument, 1) : result;
}
VALUE rb_exec_recursive_outer(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE argument) { return exec_recursive_outer(f, object, Qnil, argument); }
VALUE rb_exec_recursive_paired_outer(VALUE (*f)(VALUE, VALUE, int), VALUE object, VALUE paired, VALUE argument)
{
  return exec_recursive_outer(f, object, rb_obj_id(paired), argument);
}

/* Unlike rb_const_get, this does not look in Object for others than Object */
static VALUE owner_of_const(VALUE k, ID name)
{
  VALUE all = rb_mod_ancestors(k);
  for (long i = 0; i < RARRAY_LEN(all); i++) {
    VALUE m = rb_ary_entry(all, i);
    if (m == rb_cObject && k != rb_cObject) break;
    if (rb_const_defined_at(m, name)) return m;
  }
  return Qfalse;
}
int rb_const_defined_from(VALUE k, ID name) { return owner_of_const(k, name) != Qfalse; }
VALUE rb_const_get_from(VALUE k, ID name)
{
  VALUE owner = owner_of_const(k, name);
  return owner ? rb_const_get_at(owner, name) : CALL(k, "const_missing", 1, ID2SYM(name));
}

static VALUE object_space(void) { return rb_path2class("ObjectSpace"); }
VALUE rb_define_finalizer(VALUE v, VALUE block) { return CALL(object_space(), "define_finalizer", 2, v, block); }
VALUE rb_undefine_finalizer(VALUE v) { return CALL(object_space(), "undefine_finalizer", 1, v); }

#ifdef _WIN32
/* Boule itself gives no files to programs that it starts, except for those that it is told */
void rb_fd_fix_cloexec(int file) {}
int rb_cloexec_open(const char *path, int flags, mode_t mode) { return rb_w32_uopen(path, flags | O_NOINHERIT, mode); }
int rb_cloexec_dup(int file) { return dup(file); }
int rb_cloexec_dup2(int file, int to) { return file == to ? to : dup2(file, to) < 0 ? -1 : to; }
int rb_cloexec_fcntl_dupfd(int file, int from) { return fcntl(file, F_DUPFD_CLOEXEC, from); }
int rb_cloexec_pipe(int files[2]) { return rb_w32_pipe(files); }
#else
/* Files that programs started later do not get, except for those with the numbers 0 to 2 */
static int fix_cloexec(int file)
{
  int flags = file < 0 ? -1 : fcntl(file, F_GETFD);
  if (flags >= 0) fcntl(file, F_SETFD, file <= 2 ? flags & ~FD_CLOEXEC : flags | FD_CLOEXEC);
  return file;
}
void rb_fd_fix_cloexec(int file) { fix_cloexec(file); }
int rb_cloexec_open(const char *path, int flags, mode_t mode) { return fix_cloexec(open(path, flags | O_CLOEXEC, mode)); }
int rb_cloexec_fcntl_dupfd(int file, int from) { return fix_cloexec(fcntl(file, F_DUPFD_CLOEXEC, from)); }
int rb_cloexec_dup(int file) { return rb_cloexec_fcntl_dupfd(file, 3); }
int rb_cloexec_dup2(int file, int to)
{
#ifdef __linux__
  if (file != to && to > 2) return dup3(file, to, O_CLOEXEC);
#endif
  return fix_cloexec(file == to ? to : dup2(file, to));
}
int rb_cloexec_pipe(int files[2])
{
#ifdef __linux__
  return pipe2(files, O_CLOEXEC | O_NONBLOCK);
#else
  if (pipe(files) < 0) return -1;
  for (int i = 0; i < 2; i++) fcntl(fix_cloexec(files[i]), F_SETFL, fcntl(files[i], F_GETFL) | O_NONBLOCK);
  return 0;
#endif
}
#endif
int rb_pipe(int *files) { return rb_cloexec_pipe(files); }
int rb_reserved_fd_p(int file) { return 0; } /* .NET does not say which ones it uses */

#undef rb_define_method_id
void rb_define_method_id(VALUE k, ID name, VALUE (*f)(ANYARGS), int arity) { define(k, rb_id2name(name), (void *)f, arity, PUBLIC); }
VALUE rb_define_module_id_under(VALUE k, ID name) { return rb_define_module_under(k, rb_id2name(name)); }
void rb_exc_fatal(VALUE e) { rb_exc_raise(e); }

const char ruby_hexdigits[] = "0123456789abcdef0123456789ABCDEF";
#define NOT8 -1, -1, -1, -1, -1, -1, -1, -1
#define NOT32 NOT8, NOT8, NOT8, NOT8
#define LETTERS -1, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, -1, -1, -1, -1, -1
const signed char ruby_digit36_to_number_table[] = {
  NOT32, NOT8, NOT8, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, -1, -1, -1, -1, -1, -1, LETTERS, LETTERS, NOT32, NOT32, NOT32, NOT32
};

#include "methods.c"
#ifdef _WIN32
#include "windows.c"
#endif
#include "trace.c"
#include "profile.c"
#include "scheduler.c"
#include "regexp.c"
#include "memory_view.c"
#include "transcode.c"
