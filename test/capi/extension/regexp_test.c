/* The functions of Onigmo and those that Ruby has for them, called by regexp_test.rb */
#include <ruby.h>
#include <ruby/encoding.h>
#include <ruby/re.h>
#include <string.h>

#define U(p) ((const OnigUChar *)(p))
static VALUE region(const OnigRegion *g)
{
  VALUE all = rb_ary_new();
  for (int i = 0; i < g->num_regs; i++) rb_ary_push(all, rb_ary_new_from_args(2, LONG2NUM(g->beg[i]), LONG2NUM(g->end[i])));
  return all;
}
static int add_name(const OnigUChar *name, const OnigUChar *end, int n, int *groups, OnigRegex p, void *all)
{
  VALUE a = rb_ary_new_from_args(1, rb_enc_str_new((const char *)name, end - name, p->enc));
  for (int i = 0; i < n; i++) rb_ary_push(a, INT2NUM(groups[i]));
  rb_ary_push(*(VALUE *)all, a);
  return n == 3; /* ends it */
}
static VALUE described(regex_t *p)
{
  VALUE names = rb_ary_new();
  int result = onig_foreach_name(p, add_name, &names);
  return rb_ary_new_from_args(9, UINT2NUM(onig_get_options(p)), INT2NUM(onig_number_of_captures(p)), INT2NUM(onig_number_of_names(p)), names, INT2NUM(result),
    rb_str_new_cstr(rb_enc_name(onig_get_encoding(p))), INT2NUM(onig_noname_group_capture_is_active(p)), INT2NUM(onig_check_linear_time(p)),
    rb_ary_new_from_args(3, INT2NUM(onig_number_of_capture_histories(p)), onig_get_syntax(p) == OnigDefaultSyntax ? Qtrue : Qfalse, UINT2NUM(onig_get_case_fold_flag(p))));
}
static VALUE of_regexp(VALUE self, VALUE r)
{
  return rb_ary_new_from_args(4, described(RREGEXP_PTR(r)), RREGEXP_SRC(r), LONG2NUM(RREGEXP_SRC_LEN(r)), rb_str_new(RREGEXP_SRC_PTR(r), RREGEXP_SRC_END(r) - RREGEXP_SRC_PTR(r)));
}
static VALUE has_pattern(VALUE self, VALUE r) { return RREGEXP_PTR(r) ? Qtrue : Qfalse; }

struct places { long at, start, range; int how; };
static OnigPosition with(regex_t *p, VALUE s, struct re_registers *g, void *more)
{
  struct places *a = more;
  const OnigUChar *text = U(RSTRING_PTR(s)), *end = text + RSTRING_LEN(s);
  switch (a->how) {
  case 0: return onig_match(p, text, end, text + a->start, g, ONIG_OPTION_NONE);
  case 1: return onig_search(p, text, end, text + a->start, text + a->range, g, ONIG_OPTION_NONE);
  case 2: return onig_search_gpos(p, text, end, text + a->at, text + a->start, text + a->range, g, ONIG_OPTION_NONE);
  case 3: return onig_match(p, text + a->start, end, text + a->start, g, ONIG_OPTION_NONE); /* as strscan does */
  case 4: return onig_search(p, text + a->start, end, text + a->start, end, g, ONIG_OPTION_NONE);
  case 5: return ONIGERR_INVALID_ARGUMENT;
  }
  rb_raise(rb_eArgError, "no such way");
}
static VALUE match(VALUE self, VALUE r, VALUE s, VALUE how, VALUE start, VALUE range, VALUE at)
{
  struct re_registers g = {0};
  struct places a = {NUM2LONG(at), NUM2LONG(start), NUM2LONG(range), NUM2INT(how)};
  OnigPosition result = rb_reg_onig_match(r, s, with, &a, &g);
  VALUE all = rb_ary_new_from_args(2, LONG2NUM(result), region(&g));
  onig_region_free(&g, 0);
  return all;
}

/* A pattern of C, in memory of C */
static VALUE warnings;
static void warn(const char *text) { rb_ary_push(warnings, rb_str_new_cstr(text)); }
static int scanned(OnigPosition n, OnigPosition at, OnigRegion *g, void *all)
{
  rb_ary_push(*(VALUE *)all, rb_ary_new_from_args(3, LONG2NUM(n), LONG2NUM(at), region(g)));
  return n == 4 ? 77 : 0;
}
static VALUE compile(VALUE self, VALUE source, VALUE options, VALUE s)
{
  regex_t *p, *copy;
  OnigErrorInfo info;
  char *pattern = RSTRING_PTR(source), text[ONIG_MAX_ERROR_MESSAGE_LEN];
  long n = RSTRING_LEN(s);
  warnings = rb_ary_new();
  onig_set_warn_func(warn);
  onig_set_verb_warn_func(warn);
  int error = onig_new(&p, U(pattern), U(pattern + RSTRING_LEN(source)), NUM2UINT(options), rb_enc_get(source), OnigDefaultSyntax, &info);
  if (error) {
    int length = onig_error_code_to_str((OnigUChar *)text, error, &info);
    return rb_ary_new_from_args(4, INT2NUM(error), p ? Qtrue : Qfalse, INT2NUM(length), rb_str_new_cstr(text));
  }
  onig_reg_copy(&copy, p);
  onig_free(p);
  char *own = malloc(n + 1);
  memcpy(own, RSTRING_PTR(s), n);
  OnigRegion *g = onig_region_new();
  VALUE all = rb_ary_new();
  rb_gc_start();
  OnigPosition found = onig_scan(copy, U(own), U(own + n), g, ONIG_OPTION_NONE, scanned, &all);
  VALUE result = rb_ary_new_from_args(4, described(copy), LONG2NUM(found), all, rb_ary_new_from_args(1, INT2NUM(RARRAY_LENINT(warnings))));
  onig_region_free(g, 1);
  onig_free(copy);
  free(own);
  return result;
}
static VALUE compile_in_place(VALUE self, VALUE source, VALUE s)
{
  regex_t p;
  OnigErrorInfo info;
  int error = onig_new_without_alloc(&p, U(RSTRING_PTR(source)), U(RSTRING_END(source)), 0, rb_enc_get(source), OnigDefaultSyntax, &info);
  OnigPosition at = error ? -99 : onig_search(&p, U(RSTRING_PTR(s)), U(RSTRING_END(s)), U(RSTRING_PTR(s)), U(RSTRING_END(s)), NULL, ONIG_OPTION_NONE);
  if (!error) onig_free_body(&p);
  return LONG2NUM(at);
}
static VALUE named(VALUE self, VALUE r, VALUE name, VALUE s)
{
  int *groups, n = onig_name_to_group_numbers(RREGEXP_PTR(r), U(RSTRING_PTR(name)), U(RSTRING_END(name)), &groups);
  VALUE all = rb_ary_new_from_args(1, INT2NUM(n));
  for (int i = 0; i < n; i++) rb_ary_push(all, INT2NUM(groups[i]));
  rb_ary_push(all, INT2NUM(onig_name_to_backref_number(RREGEXP_PTR(r), U(RSTRING_PTR(name)), U(RSTRING_END(name)), NULL)));
  struct re_registers g = {0};
  struct places a = {0, 0, RSTRING_LEN(s), 1};
  rb_reg_onig_match(r, s, with, &a, &g);
  if (g.num_regs) rb_ary_push(all, INT2NUM(onig_name_to_backref_number(RREGEXP_PTR(r), U(RSTRING_PTR(name)), U(RSTRING_END(name)), &g)));
  onig_region_free(&g, 0);
  return all;
}
static VALUE regsub(VALUE self, VALUE replacement, VALUE s, VALUE r, VALUE with_regexp)
{
  struct re_registers g = {0}, h = {0};
  struct places a = {0, 0, RSTRING_LEN(s), 1};
  if (rb_reg_onig_match(r, s, with, &a, &g) < 0) return Qnil;
  int copied = rb_reg_region_copy(&h, &g);
  onig_region_free(&g, 0);
  VALUE result = rb_reg_regsub(replacement, s, &h, RTEST(with_regexp) ? r : Qnil);
  onig_region_free(&h, 0);
  return rb_ary_new_from_args(3, INT2NUM(copied), result, result == replacement ? Qtrue : Qfalse);
}
/* C writes a byte and says so in one of three ways */
static VALUE changed(VALUE self, VALUE s, VALUE at, VALUE byte, VALUE how)
{
  if (how == INT2FIX(0)) rb_str_modify(s);
  RSTRING_PTR(s)[NUM2LONG(at)] = (char)NUM2INT(byte);
  if (how == INT2FIX(1)) rb_str_modify(s);
  if (how == INT2FIX(2)) ENC_CODERANGE_CLEAR(s);
  if (how == INT2FIX(3)) ENC_CODERANGE_SET(s, ENC_CODERANGE_BROKEN);
  return s;
}
static VALUE adjust(VALUE self, VALUE r, VALUE s, VALUE at, VALUE back) { return LONG2NUM(rb_reg_adjust_startpos(r, s, NUM2LONG(at), RTEST(back))); }
static VALUE prepared(VALUE self, VALUE r, VALUE s)
{
  regex_t *p = rb_reg_prepare_re(r, s);
  VALUE name = rb_str_new_cstr(rb_enc_name(p->enc));
  return rb_ary_new_from_args(2, name, p == RREGEXP_PTR(r) ? Qtrue : Qfalse);
}

static VALUE regions(VALUE self)
{
  OnigRegion g, h;
  VALUE all = rb_ary_new();
#define ADD(x) rb_ary_push(all, INT2NUM(x))
  onig_region_init(&g);
  onig_region_init(&h);
  ADD(g.allocated);
  ADD(onig_region_resize(&g, 2));
  ADD(g.allocated);
  ADD(g.num_regs);
  onig_region_clear(&g);
  ADD(onig_region_set(&g, 1, 3, 4));
  ADD(onig_region_set(&g, -1, 3, 4));
  rb_ary_push(all, region(&g));
  ADD(onig_region_set(&g, 6, 7, 8));
  ADD(g.num_regs);
  ADD(g.allocated);
  ADD((int)g.end[6]);
  onig_region_copy(&h, &g);
  ADD(h.num_regs);
  ADD((int)h.beg[6]);
  onig_region_free(&g, 0);
  ADD(g.allocated);
  onig_region_free(&h, 0);
  return all;
}
static VALUE errors(VALUE self)
{
  VALUE all = rb_ary_new();
  char text[ONIG_MAX_ERROR_MESSAGE_LEN];
  static const char name[] = "a name that is longer than the message can show";
  OnigErrorInfo info = {rb_utf8_encoding(), (OnigUChar *)name, (OnigUChar *)name + 5};
  for (int i = -1; i > -1100; i--) {
    int n = onig_error_code_to_str((OnigUChar *)text, i, &info);
    if (strcmp(text, "undefined error code")) rb_ary_push(all, rb_ary_new_from_args(3, INT2NUM(i), INT2NUM(n), rb_str_new_cstr(text)));
  }
  info.par_end = (OnigUChar *)name + sizeof name - 1;
  onig_error_code_to_str((OnigUChar *)text, ONIGERR_UNDEFINED_NAME_REFERENCE, &info);
  rb_ary_push(all, rb_str_new_cstr(text));
  static const char wide[] = "\0a\x30\x42\xd8\x3d\xde\x00";
  info.enc = rb_enc_find("UTF-16BE");
  info.par = (OnigUChar *)wide;
  info.par_end = info.par + 8;
  onig_error_code_to_str((OnigUChar *)text, ONIGERR_UNDEFINED_NAME_REFERENCE, &info);
  rb_ary_push(all, rb_str_new_cstr(text));
  return all;
}
static VALUE syntax(VALUE self)
{
  OnigSyntaxType s;
  VALUE all = rb_ary_new();
#define ADDU(x) rb_ary_push(all, UINT2NUM(x))
  onig_copy_syntax(&s, OnigDefaultSyntax);
  ADDU(onig_get_syntax_op(&s));
  ADDU(onig_get_syntax_op2(&s));
  ADDU(onig_get_syntax_behavior(&s));
  ADDU(onig_get_syntax_options(&s));
  ADDU(s.meta_char_table.esc);
  ADDU(s.meta_char_table.anychar);
  onig_set_syntax_op(&s, 1);
  onig_set_syntax_op2(&s, 2);
  onig_set_syntax_behavior(&s, 3);
  onig_set_syntax_options(&s, 4);
  ADDU(s.op + 10 * s.op2 + 100 * s.behavior + 1000 * s.options);
  ADD(onig_set_meta_char(&s, ONIG_META_CHAR_ESCAPE, '!'));
  ADD(onig_set_meta_char(&s, 99, '!'));
  ADDU(s.meta_char_table.esc);
  ADD(onig_set_default_syntax(NULL));
  ADD(OnigDefaultSyntax == ONIG_SYNTAX_RUBY);
  ADD(onig_init());
  ADDU(onig_get_match_stack_limit_size());
  ADDU(onig_get_parse_depth_limit());
  ADDU(onig_get_default_case_fold_flag());
  regex_t p;
  ADD(onig_reg_init(&p, ONIG_OPTION_EXTEND, 5, rb_utf8_encoding(), ONIG_SYNTAX_RUBY));
  ADDU(p.options);
  ADDU(p.case_fold_flag);
  ADD(onig_reg_init(&p, ONIG_OPTION_CAPTURE_GROUP | ONIG_OPTION_DONT_CAPTURE_GROUP, 5, rb_utf8_encoding(), ONIG_SYNTAX_RUBY));
  ADD(onig_reg_init(NULL, 0, 5, rb_utf8_encoding(), ONIG_SYNTAX_RUBY));
  return all;
}
static VALUE characters(VALUE self, VALUE s)
{
  rb_encoding *e = rb_enc_get(s);
  VALUE zeros = rb_str_plus(s, rb_enc_str_new("\0\0\0\0\0\0\0\0", 8, e)), all = rb_ary_new();
  const OnigUChar *p = U(RSTRING_PTR(zeros)), *end = p + RSTRING_LEN(s), *before;
  ADD(onigenc_strlen(e, p, end));
  ADD(onigenc_strlen_null(e, p));
  ADD(onigenc_str_bytelen_null(e, p));
  for (const OnigUChar *q = p; q <= end; q++) {
    ADD(q < end ? onigenc_mbclen(q, end, e) : -1);
    const OnigUChar *r = onigenc_get_prev_char_head(e, p, q, end);
    ADD(r ? (int)(r - p) : -1);
    before = p;
    ADD((int)(onigenc_get_right_adjust_char_head_with_prev(e, p, q, end, &before) - p));
    ADD(before ? (int)(before - p) : -1);
    r = onigenc_step_back(e, p, q, end, 2);
    ADD(r ? (int)(r - p) : -1);
  }
  return all;
}
static VALUE case_map(VALUE self, VALUE s, VALUE flags)
{
  OnigCaseFoldType f = NUM2UINT(flags);
  const OnigUChar *p = U(RSTRING_PTR(s));
  OnigUChar to[100];
  int n = onigenc_ascii_only_case_map(&f, &p, U(RSTRING_END(s)), to, to + 100, rb_enc_get(s));
  return rb_ary_new_from_args(3, UINT2NUM(f), LONG2NUM(p - U(RSTRING_PTR(s))), rb_enc_str_new((char *)to, n, rb_enc_get(s)));
}

void Init_regexp_test(void)
{
  rb_global_variable(&warnings);
  warnings = rb_ary_new();
  VALUE m = rb_define_module("RegexpTest");
#define F(name, n) rb_define_module_function(m, #name, name, n);
  F(of_regexp, 1) F(has_pattern, 1) F(match, 6) F(compile, 3) F(compile_in_place, 2) F(named, 3) F(regsub, 4) F(adjust, 4) F(prepared, 2) F(regions, 0) F(errors, 0) F(syntax, 0)
  F(changed, 4) F(characters, 1) F(case_map, 2)
}
