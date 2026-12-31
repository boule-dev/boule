/* The functions of Onigmo: an extension can apply a Regexp to memory of its own and look at its groups. Part of boule.c
   The pattern that C sees has no program for Onigmo in it but says which Regexp to ask. Only Ruby's own syntax can be used */

#include <ruby/re.h>

int boule_regexp_groups(VALUE r);
int boule_regexp_prepare(VALUE r, VALUE s);
VALUE boule_regexp_match(VALUE r, long long text, long long length, long long global, long long start, int here, int encoding, long long groups);
VALUE boule_regexp_warning(VALUE r, int i, long long verbose);
VALUE boule_memory(VALUE o, long long size, VALUE keeps);

UNLESS_THERE const OnigSyntaxType OnigSyntaxRuby = {
  ONIG_SYN_OP_DOT_ANYCHAR | ONIG_SYN_OP_BRACKET_CC | ONIG_SYN_OP_POSIX_BRACKET | ONIG_SYN_OP_DECIMAL_BACKREF | ONIG_SYN_OP_BRACE_INTERVAL | ONIG_SYN_OP_LPAREN_SUBEXP
    | ONIG_SYN_OP_VBAR_ALT | ONIG_SYN_OP_ASTERISK_ZERO_INF | ONIG_SYN_OP_PLUS_ONE_INF | ONIG_SYN_OP_QMARK_ZERO_ONE | ONIG_SYN_OP_ESC_AZ_BUF_ANCHOR
    | ONIG_SYN_OP_ESC_CAPITAL_G_BEGIN_ANCHOR | ONIG_SYN_OP_ESC_W_WORD | ONIG_SYN_OP_ESC_B_WORD_BOUND | ONIG_SYN_OP_ESC_S_WHITE_SPACE | ONIG_SYN_OP_ESC_D_DIGIT
    | ONIG_SYN_OP_LINE_ANCHOR | ONIG_SYN_OP_QMARK_NON_GREEDY | ONIG_SYN_OP_ESC_OCTAL3 | ONIG_SYN_OP_ESC_X_HEX2 | ONIG_SYN_OP_ESC_X_BRACE_HEX8
    | ONIG_SYN_OP_ESC_CONTROL_CHARS | ONIG_SYN_OP_ESC_C_CONTROL,
  ONIG_SYN_OP2_QMARK_GROUP_EFFECT | ONIG_SYN_OP2_OPTION_RUBY | ONIG_SYN_OP2_QMARK_LT_NAMED_GROUP | ONIG_SYN_OP2_ESC_K_NAMED_BACKREF | ONIG_SYN_OP2_ESC_G_SUBEXP_CALL
    | ONIG_SYN_OP2_ESC_P_BRACE_CHAR_PROPERTY | ONIG_SYN_OP2_ESC_P_BRACE_CIRCUMFLEX_NOT | ONIG_SYN_OP2_PLUS_POSSESSIVE_REPEAT | ONIG_SYN_OP2_CCLASS_SET_OP
    | ONIG_SYN_OP2_ESC_CAPITAL_C_BAR_CONTROL | ONIG_SYN_OP2_ESC_CAPITAL_M_BAR_META | ONIG_SYN_OP2_ESC_V_VTAB | ONIG_SYN_OP2_ESC_H_XDIGIT
    | ONIG_SYN_OP2_ESC_CAPITAL_X_EXTENDED_GRAPHEME_CLUSTER | ONIG_SYN_OP2_QMARK_LPAREN_CONDITION | ONIG_SYN_OP2_ESC_CAPITAL_R_LINEBREAK
    | ONIG_SYN_OP2_ESC_CAPITAL_K_KEEP | ONIG_SYN_OP2_QMARK_TILDE_ABSENT,
  ONIG_SYN_CONTEXT_INDEP_ANCHORS | ONIG_SYN_CONTEXT_INDEP_REPEAT_OPS | ONIG_SYN_CONTEXT_INVALID_REPEAT_OPS | ONIG_SYN_ALLOW_INVALID_INTERVAL
    | ONIG_SYN_BACKSLASH_ESCAPE_IN_CC | ONIG_SYN_ALLOW_DOUBLE_RANGE_OP_IN_CC | ONIG_SYN_ALLOW_INTERVAL_LOW_ABBREV | ONIG_SYN_DIFFERENT_LEN_ALT_LOOK_BEHIND
    | ONIG_SYN_CAPTURE_ONLY_NAMED_GROUP | ONIG_SYN_ALLOW_MULTIPLEX_DEFINITION_NAME | ONIG_SYN_FIXED_INTERVAL_IS_GREEDY_ONLY | ONIG_SYN_WARN_CC_OP_NOT_ESCAPED
    | ONIG_SYN_WARN_CC_DUP | ONIG_SYN_WARN_REDUNDANT_NESTED_REPEAT,
  ONIG_OPTION_ASCII_RANGE | ONIG_OPTION_POSIX_BRACKET_ALL_RANGE | ONIG_OPTION_WORD_BOUND_ALL_RANGE,
  { '\\', ONIG_INEFFECTIVE_META_CHAR, ONIG_INEFFECTIVE_META_CHAR, ONIG_INEFFECTIVE_META_CHAR, ONIG_INEFFECTIVE_META_CHAR, ONIG_INEFFECTIVE_META_CHAR },
};
UNLESS_THERE const OnigSyntaxType *OnigDefaultSyntax = &OnigSyntaxRuby;

/* ---- where groups were found */

static int region_resize(OnigRegion *g, int n)
{
  int room = n < ONIG_NREGION ? ONIG_NREGION : n;
  if (g->allocated < room) {
    g->beg = xrealloc(g->allocated ? g->beg : NULL, room * sizeof *g->beg);
    g->end = xrealloc(g->allocated ? g->end : NULL, room * sizeof *g->end);
    g->allocated = room;
  }
  g->num_regs = n;
  return 0;
}
static void region_clear(OnigRegion *g)
{
  for (int i = 0; i < g->num_regs; i++) g->beg[i] = g->end[i] = ONIG_REGION_NOTPOS;
}
static void region_copy(OnigRegion *to, const OnigRegion *from)
{
  if (to == from) return;
  region_resize(to, from->num_regs);
  for (int i = 0; i < from->num_regs; i++) {
    to->beg[i] = from->beg[i];
    to->end[i] = from->end[i];
  }
}
static void region_free(OnigRegion *g, int itself)
{
  if (!g) return;
  if (g->allocated > 0) {
    xfree(g->beg);
    xfree(g->end);
  }
  if (itself) xfree(g);
  else memset(g, 0, sizeof *g);
}
UNLESS_THERE int onig_region_resize(OnigRegion *g, int n) { return region_resize(g, n); }
UNLESS_THERE void onig_region_init(OnigRegion *g) { memset(g, 0, sizeof *g); }
UNLESS_THERE void onig_region_clear(OnigRegion *g) { region_clear(g); }
UNLESS_THERE OnigRegion *onig_region_new(void) { return xcalloc(1, sizeof(OnigRegion)); }
UNLESS_THERE void onig_region_copy(OnigRegion *to, const OnigRegion *from) { region_copy(to, from); }
UNLESS_THERE void onig_region_free(OnigRegion *g, int itself) { region_free(g, itself); }
UNLESS_THERE int onig_region_set(OnigRegion *g, int i, int from, int to)
{
  if (i < 0) return ONIGERR_INVALID_ARGUMENT;
  if (i >= g->allocated) region_resize(g, i + 1);
  g->beg[i] = from;
  g->end[i] = to;
  return 0;
}
size_t onig_region_memsize(const OnigRegion *g); /* no header has it, but strscan calls it */
UNLESS_THERE size_t onig_region_memsize(const OnigRegion *g) { return g ? sizeof *g + g->allocated * (sizeof *g->beg + sizeof *g->end) : 0; }
int rb_reg_region_copy(struct re_registers *to, const struct re_registers *from)
{
  region_copy(to, from);
  return 0;
}

/* ---- patterns */

/* The names of the groups, in one piece of memory: after the entries come the numbers of the groups, then the bytes of the names. All places count from its beginning */
struct group_names { size_t size; int count; struct { size_t name, numbers; int length, many; } of[]; };
static size_t names_size(VALUE names, VALUE groups)
{
  size_t size = sizeof(struct group_names);
  for (long i = 0; i < RARRAY_LEN(names); i++) {
    VALUE name = rb_ary_entry(names, i);
    size += sizeof ((struct group_names *)0)->of[0] + RARRAY_LEN(rb_hash_aref(groups, name)) * sizeof(int) + RSTRING_LEN(name);
  }
  return size;
}
static void names_fill(struct group_names *all, size_t size, VALUE names, VALUE groups)
{
  int count = (int)RARRAY_LEN(names);
  size_t numbers = sizeof *all + count * sizeof all->of[0], text = size;
  for (int i = 0; i < count; i++) {
    VALUE name = rb_ary_entry(names, i), group = rb_hash_aref(groups, name);
    all->of[i].length = (int)RSTRING_LEN(name);
    all->of[i].many = (int)RARRAY_LEN(group);
    all->of[i].numbers = numbers;
    all->of[i].name = text -= all->of[i].length;
    memcpy((char *)all + text, RSTRING_PTR(name), all->of[i].length);
    for (int j = 0; j < all->of[i].many; j++, numbers += sizeof(int)) *(int *)((char *)all + numbers) = NUM2INT(rb_ary_entry(group, j));
  }
  all->size = size;
  all->count = count;
}

/* Fields of a pattern that have another meaning here. `used` is 1 if the pattern is part of a Regexp and lives as long as that */
#define SELF(p) (*(VALUE *)&(p)->dmin)
#define NAMES(p) ((struct group_names *)(p)->name_table)
#define KEPT(p) (*(VALUE **)&(p)->exact)
RBIMPL_STATIC_ASSERT(room_for_a_value, sizeof(OnigDistance) >= sizeof(VALUE));

static void pattern_fill(OnigRegexType *p, VALUE regexp, rb_encoding *e)
{
  p->num_mem = boule_regexp_groups(regexp);
  p->options = (NUM2INT(CALL(regexp, "options", 0)) & (ONIG_OPTION_IGNORECASE | ONIG_OPTION_EXTEND | ONIG_OPTION_MULTILINE)) | OnigSyntaxRuby.options;
  p->syntax = &OnigSyntaxRuby;
  p->case_fold_flag = ONIGENC_CASE_FOLD_MIN;
  p->enc = e;
  SELF(p) = regexp;
}
/* It keeps the Regexp until pattern_free */
static void pattern_new(OnigRegexType *p, VALUE regexp, rb_encoding *e)
{
  VALUE names = CALL(regexp, "names", 0), groups = CALL(regexp, "named_captures", 0);
  memset(p, 0, sizeof *p);
  pattern_fill(p, regexp, e);
  if (RARRAY_LEN(names)) {
    size_t size = names_size(names, groups);
    names_fill(p->name_table = xmalloc(size), size, names, groups);
  }
  VALUE *kept = xmalloc(sizeof *kept);
  *kept = regexp;
  rb_gc_register_address(kept);
  KEPT(p) = kept;
}
static void pattern_free(OnigRegexType *p)
{
  if (!p || p->used) return;
  if (KEPT(p)) {
    rb_gc_unregister_address(KEPT(p));
    xfree(KEPT(p));
  }
  xfree(p->name_table);
  KEPT(p) = NULL;
  p->name_table = NULL;
}

struct boule_regexp { struct RRegexp object; OnigRegexType pattern; struct group_names names; };
struct RRegexp *boule_regexp(VALUE regexp)
{
  struct boule_regexp *r = (struct boule_regexp *)boule_memory(regexp, 0, Qnil);
  if (r) return &r->object;
  if (boule_regexp_groups(regexp) < 0) { /* before initialize */
    static struct RRegexp none;
    none.basic.flags = T_REGEXP;
    *(VALUE *)&none.src = 0;
    return &none;
  }
  VALUE names = CALL(regexp, "names", 0), groups = CALL(regexp, "named_captures", 0), source = CALL(regexp, "source", 0);
  size_t size = offsetof(struct boule_regexp, names) + names_size(names, groups);
  /* Filled somewhere else first, since what this calls lets other threads run, and these must not see it unfinished */
  struct boule_regexp *made = xcalloc(1, size);
  names_fill(&made->names, size - offsetof(struct boule_regexp, names), names, groups);
  pattern_fill(&made->pattern, regexp, rb_enc_get(regexp));
  made->pattern.used = 1;
  made->object.basic.flags = RBASIC(regexp)->flags;
  *(VALUE *)&made->object.basic.klass = rb_obj_class(regexp);
  *(VALUE *)&made->object.src = source;
  r = (struct boule_regexp *)boule_memory(regexp, size, source);
  if (!r->object.ptr) { /* from here on no other thread runs. The memory keeps the source of the thread that comes first */
    memcpy(r, made, size);
    if (r->names.count) r->pattern.name_table = &r->names;
    r->object.ptr = &r->pattern;
  }
  xfree(made);
  return &r->object;
}

/* ---- errors */

static const struct { int code; const char *text; } onig_errors[] = {
  { ONIG_MISMATCH, "mismatch" },
  { ONIG_NO_SUPPORT_CONFIG, "no support in this configuration" },
  { ONIGERR_MEMORY, "failed to allocate memory" },
  { ONIGERR_TYPE_BUG, "undefined type (bug)" },
  { ONIGERR_PARSER_BUG, "internal parser error (bug)" },
  { ONIGERR_STACK_BUG, "stack error (bug)" },
  { ONIGERR_UNDEFINED_BYTECODE, "undefined bytecode (bug)" },
  { ONIGERR_UNEXPECTED_BYTECODE, "unexpected bytecode (bug)" },
  { ONIGERR_MATCH_STACK_LIMIT_OVER, "match-stack limit over" },
  { ONIGERR_PARSE_DEPTH_LIMIT_OVER, "parse depth limit over" },
  { ONIGERR_DEFAULT_ENCODING_IS_NOT_SET, "default multibyte-encoding is not set" },
  { ONIGERR_SPECIFIED_ENCODING_CANT_CONVERT_TO_WIDE_CHAR, "can't convert to wide-char on specified multibyte-encoding" },
  { ONIGERR_INVALID_ARGUMENT, "invalid argument" },
  { ONIGERR_END_PATTERN_AT_LEFT_BRACE, "end pattern at left brace" },
  { ONIGERR_END_PATTERN_AT_LEFT_BRACKET, "end pattern at left bracket" },
  { ONIGERR_EMPTY_CHAR_CLASS, "empty char-class" },
  { ONIGERR_PREMATURE_END_OF_CHAR_CLASS, "premature end of char-class" },
  { ONIGERR_END_PATTERN_AT_ESCAPE, "end pattern at escape" },
  { ONIGERR_END_PATTERN_AT_META, "end pattern at meta" },
  { ONIGERR_END_PATTERN_AT_CONTROL, "end pattern at control" },
  { ONIGERR_META_CODE_SYNTAX, "invalid meta-code syntax" },
  { ONIGERR_CONTROL_CODE_SYNTAX, "invalid control-code syntax" },
  { ONIGERR_CHAR_CLASS_VALUE_AT_END_OF_RANGE, "char-class value at end of range" },
  { ONIGERR_CHAR_CLASS_VALUE_AT_START_OF_RANGE, "char-class value at start of range" },
  { ONIGERR_UNMATCHED_RANGE_SPECIFIER_IN_CHAR_CLASS, "unmatched range specifier in char-class" },
  { ONIGERR_TARGET_OF_REPEAT_OPERATOR_NOT_SPECIFIED, "target of repeat operator is not specified" },
  { ONIGERR_TARGET_OF_REPEAT_OPERATOR_INVALID, "target of repeat operator is invalid" },
  { ONIGERR_NESTED_REPEAT_OPERATOR, "nested repeat operator" },
  { ONIGERR_UNMATCHED_CLOSE_PARENTHESIS, "unmatched close parenthesis" },
  { ONIGERR_END_PATTERN_WITH_UNMATCHED_PARENTHESIS, "end pattern with unmatched parenthesis" },
  { ONIGERR_END_PATTERN_IN_GROUP, "end pattern in group" },
  { ONIGERR_UNDEFINED_GROUP_OPTION, "undefined group option" },
  { ONIGERR_INVALID_POSIX_BRACKET_TYPE, "invalid POSIX bracket type" },
  { ONIGERR_INVALID_LOOK_BEHIND_PATTERN, "invalid pattern in look-behind" },
  { ONIGERR_INVALID_REPEAT_RANGE_PATTERN, "invalid repeat range {lower,upper}" },
  { ONIGERR_INVALID_CONDITION_PATTERN, "invalid conditional pattern" },
  { ONIGERR_TOO_BIG_NUMBER, "too big number" },
  { ONIGERR_TOO_BIG_NUMBER_FOR_REPEAT_RANGE, "too big number for repeat range" },
  { ONIGERR_UPPER_SMALLER_THAN_LOWER_IN_REPEAT_RANGE, "upper is smaller than lower in repeat range" },
  { ONIGERR_EMPTY_RANGE_IN_CHAR_CLASS, "empty range in char class" },
  { ONIGERR_MISMATCH_CODE_LENGTH_IN_CLASS_RANGE, "mismatch multibyte code length in char-class range" },
  { ONIGERR_TOO_MANY_MULTI_BYTE_RANGES, "too many multibyte code ranges are specified" },
  { ONIGERR_TOO_SHORT_MULTI_BYTE_STRING, "too short multibyte code string" },
  { ONIGERR_TOO_BIG_BACKREF_NUMBER, "too big backref number" },
  { ONIGERR_INVALID_BACKREF, "invalid backref number/name" },
  { ONIGERR_NUMBERED_BACKREF_OR_CALL_NOT_ALLOWED, "numbered backref/call is not allowed. (use name)" },
  { ONIGERR_TOO_SHORT_DIGITS, "too short digits" },
  { ONIGERR_TOO_LONG_WIDE_CHAR_VALUE, "too long wide-char value" },
  { ONIGERR_EMPTY_GROUP_NAME, "group name is empty" },
  { ONIGERR_INVALID_GROUP_NAME, "invalid group name <%n>" },
  { ONIGERR_INVALID_CHAR_IN_GROUP_NAME, "invalid char in group name <%n>" },
  { ONIGERR_UNDEFINED_NAME_REFERENCE, "undefined name <%n> reference" },
  { ONIGERR_UNDEFINED_GROUP_REFERENCE, "undefined group <%n> reference" },
  { ONIGERR_MULTIPLEX_DEFINED_NAME, "multiplex defined name <%n>" },
  { ONIGERR_MULTIPLEX_DEFINITION_NAME_CALL, "multiplex definition name <%n> call" },
  { ONIGERR_NEVER_ENDING_RECURSION, "never ending recursion" },
  { ONIGERR_GROUP_NUMBER_OVER_FOR_CAPTURE_HISTORY, "group number is too big for capture history" },
  { ONIGERR_INVALID_CHAR_PROPERTY_NAME, "invalid character property name {%n}" },
  { ONIGERR_TOO_BIG_COMPILED_PROGRAM, "too big compiled program" },
  { ONIGERR_TOO_MANY_RANGE_REPEAT, "too many range repeat" },
  { ONIGERR_TOO_MANY_NULL_CHECK, "too many null check" },
  { ONIGERR_TOO_MANY_CAPTURE_GROUPS, "too many capture groups are specified" },
  { ONIGERR_INVALID_CODE_POINT_VALUE, "invalid code point value" },
  { ONIGERR_TOO_BIG_WIDE_CHAR_VALUE, "too big wide-char value" },
  { ONIGERR_NOT_SUPPORTED_ENCODING_COMBINATION, "not supported encoding combination" },
  { ONIGERR_INVALID_COMBINATION_OF_OPTIONS, "invalid combination of options" },
};
/* The number of the error whose message begins like that. Then %n is a part of the pattern, which gets into info */
static int error_of(const char *message, const OnigUChar *pattern, const OnigUChar *end, rb_encoding *e, OnigErrorInfo *info)
{
  /* What Ruby itself says about escapes before Onigmo reads them */
  if (!strncmp(message, "too short escape", 16)) return ONIGERR_END_PATTERN_AT_ESCAPE;
  if (!strncmp(message, "invalid hex escape", 18)) return ONIGERR_TOO_LONG_WIDE_CHAR_VALUE;
  if (!strncmp(message, "invalid Unicode", 15)) return ONIGERR_INVALID_CODE_POINT_VALUE;
  for (size_t i = 0; i < sizeof onig_errors / sizeof *onig_errors; i++) {
    const char *text = onig_errors[i].text, *name = strstr(text, "%n");
    size_t before = name ? (size_t)(name - text) : strlen(text);
    if (strncmp(message, text, before)) continue;
    if (!name) return onig_errors[i].code;
    const char *rest = strstr(message + before, name + 2);
    if (!rest) continue;
    size_t length = rest - message - before;
    for (const OnigUChar *p = pattern; info && p + length <= end; p++) {
      if (memcmp(p, message + before, length)) continue;
      info->enc = e;
      info->par = (OnigUChar *)p;
      info->par_end = (OnigUChar *)p + length;
      break;
    }
    return onig_errors[i].code;
  }
  return ONIGERR_INVALID_ARGUMENT;
}
UNLESS_THERE int onig_error_code_to_str(OnigUChar *to, OnigPosition code, ...)
{
  const char *text = "undefined error code";
  for (size_t i = 0; i < sizeof onig_errors / sizeof *onig_errors; i++)
    if (onig_errors[i].code == code) {
      text = onig_errors[i].text;
      break;
    }
  const char *name = strstr(text, "%n");
  if (!name) {
    memcpy(to, text, strlen(text) + 1);
    return (int)strlen(text);
  }
  va_list more;
  va_start(more, code);
  const OnigErrorInfo *info = va_arg(more, const OnigErrorInfo *);
  va_end(more);
  enum { LONGEST = 47 };
  int length = 0, cut = 0;
  char part[LONGEST + 1];
  if (ONIGENC_MBC_MINLEN(info->enc) > 1)
    for (const OnigUChar *p = info->par; p < info->par_end; p += rb_enc_mbclen((const char *)p, (const char *)info->par_end, (rb_encoding *)info->enc)) {
      OnigCodePoint c = ONIGENC_MBC_TO_CODE(info->enc, p, info->par_end);
      int more_length = c < 0x80 ? 1 : c > 0xffff && length + 10 <= LONGEST ? 10 : 6;
      if (length + more_length > LONGEST) {
        cut = 1;
        break;
      }
      if (more_length == 1) part[length] = (char)c;
      else snprintf(part + length, more_length + 1, more_length == 10 ? "\\x%08x" : "\\x%04x", c);
      length += more_length;
    }
  else {
    cut = info->par_end - info->par > LONGEST;
    length = cut ? LONGEST : (int)(info->par_end - info->par);
    memcpy(part, info->par, length);
  }
  return sprintf((char *)to, "%.*s%.*s%s%s", (int)(name - text), text, length, part, cut ? "..." : "", name + 2);
}

/* ---- making a pattern */

UNLESS_THERE void onig_null_warn(const char *text) {}
static int no_warnings;
/* In CRuby, too, the only function that changes something is onig_null_warn: the warnings are Ruby's own */
UNLESS_THERE void onig_set_warn_func(OnigWarnFunc f) { no_warnings = f == onig_null_warn; }
UNLESS_THERE void onig_set_verb_warn_func(OnigWarnFunc f) {}

struct new_regexp { const OnigUChar *text, *end; rb_encoding *encoding; int options; };
static VALUE new_regexp(VALUE all)
{
  struct new_regexp *a = (struct new_regexp *)all;
  return rb_enc_reg_new((const char *)a->text, a->end - a->text, a->encoding, a->options);
}
static int init_options(OnigOptionType *options, const OnigSyntaxType *syntax)
{
  if ((*options & ONIG_OPTION_DONT_CAPTURE_GROUP) && (*options & ONIG_OPTION_CAPTURE_GROUP)) return ONIGERR_INVALID_COMBINATION_OF_OPTIONS;
  int negated = *options & ONIG_OPTION_NEGATE_SINGLELINE;
  *options |= syntax->options;
  if (negated) *options &= ~ONIG_OPTION_SINGLELINE;
  return 0;
}
UNLESS_THERE int onig_reg_init(OnigRegexType *p, OnigOptionType options, OnigCaseFoldType fold, OnigEncoding e, const OnigSyntaxType *syntax)
{
  if (!p) return ONIGERR_INVALID_ARGUMENT;
  memset(p, 0, sizeof *p);
  if (!e) return ONIGERR_DEFAULT_ENCODING_IS_NOT_SET;
  int error = init_options(&options, syntax);
  if (error) return error;
  p->options = options;
  p->case_fold_flag = fold;
  p->enc = e;
  p->syntax = syntax;
  return 0;
}
static int new_pattern(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, OnigOptionType options, OnigEncoding e, const OnigSyntaxType *syntax, OnigErrorInfo *info)
{
  if (info) info->par = NULL;
  memset(p, 0, sizeof *p);
  if (!e) return ONIGERR_DEFAULT_ENCODING_IS_NOT_SET;
  int error = init_options(&options, syntax), state;
  if (error) return error;
  /* Boule's own regexps know nothing else */
  if (memcmp(syntax, &OnigSyntaxRuby, sizeof *syntax) || (options & ~(ONIG_OPTION_IGNORECASE | ONIG_OPTION_EXTEND | ONIG_OPTION_MULTILINE | OnigSyntaxRuby.options)))
    return ONIG_NO_SUPPORT_CONFIG;
  struct new_regexp a = { text, end, (rb_encoding *)e, options & (ONIG_OPTION_IGNORECASE | ONIG_OPTION_EXTEND | ONIG_OPTION_MULTILINE) };
  VALUE before = rb_errinfo(), regexp = rb_protect(new_regexp, (VALUE)&a, &state);
  if (state) {
    VALUE wrong = rb_errinfo();
    if (!rb_obj_is_kind_of(wrong, rb_eRegexpError)) rb_jump_tag(state);
    rb_set_errinfo(before);
    VALUE message = rb_obj_as_string(wrong);
    error = error_of(StringValueCStr(message), text, end, a.encoding, info);
    RB_GC_GUARD(message);
    return error;
  }
  pattern_new(p, regexp, a.encoding);
  VALUE warning;
  for (int i = 0, verbose; !no_warnings && !NIL_P(warning = boule_regexp_warning(regexp, i, (long long)(size_t)&verbose)); i++)
    if (!verbose || RTEST(ruby_verbose)) rb_warn("%s", StringValueCStr(warning));
  return 0;
}
UNLESS_THERE int onig_new_without_alloc(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, OnigOptionType options, OnigEncoding e, const OnigSyntaxType *syntax, OnigErrorInfo *info)
{
  return new_pattern(p, text, end, options, e, syntax, info);
}
UNLESS_THERE int onig_new(OnigRegexType **p, const OnigUChar *text, const OnigUChar *end, OnigOptionType options, OnigEncoding e, const OnigSyntaxType *syntax, OnigErrorInfo *info)
{
  OnigRegexType *made = xmalloc(sizeof *made);
  int error = new_pattern(made, text, end, options, e, syntax, info);
  if (error) xfree(made);
  *p = error ? NULL : made;
  return error;
}
UNLESS_THERE int onig_reg_copy(OnigRegexType **to, OnigRegexType *from)
{
  if (from) pattern_new(*to = xmalloc(sizeof **to), SELF(from), (rb_encoding *)from->enc);
  return 0;
}
UNLESS_THERE void onig_free_body(OnigRegexType *p) { pattern_free(p); }
static void whole_pattern_free(OnigRegexType *p)
{
  int is_part = p && p->used;
  pattern_free(p);
  if (!is_part) xfree(p);
}
UNLESS_THERE void onig_free(OnigRegexType *p) { whole_pattern_free(p); }

/* ---- what a pattern has */

UNLESS_THERE OnigOptionType onig_get_options(const OnigRegexType *p) { return p->options; }
UNLESS_THERE OnigCaseFoldType onig_get_case_fold_flag(const OnigRegexType *p) { return p->case_fold_flag; }
UNLESS_THERE OnigEncoding onig_get_encoding(const OnigRegexType *p) { return p->enc; }
UNLESS_THERE const OnigSyntaxType *onig_get_syntax(const OnigRegexType *p) { return p->syntax; }
UNLESS_THERE int onig_number_of_captures(const OnigRegexType *p) { return p->num_mem; }
UNLESS_THERE int onig_number_of_capture_histories(const OnigRegexType *p) { return 0; }
UNLESS_THERE int onig_number_of_names(const OnigRegexType *p) { return NAMES(p) ? NAMES(p)->count : 0; }
UNLESS_THERE int onig_check_linear_time(OnigRegexType *p) { return RTEST(CALL(rb_cRegexp, "linear_time?", 1, SELF(p))); }
static int noname_groups_count(const OnigRegexType *p)
{
  return !(p->options & ONIG_OPTION_DONT_CAPTURE_GROUP) && !(NAMES(p) && (p->syntax->behavior & ONIG_SYN_CAPTURE_ONLY_NAMED_GROUP) && !(p->options & ONIG_OPTION_CAPTURE_GROUP));
}
UNLESS_THERE int onig_noname_group_capture_is_active(const OnigRegexType *p) { return noname_groups_count(p); }
static int groups_named(const OnigRegexType *p, const OnigUChar *name, const OnigUChar *end, int **numbers)
{
  struct group_names *all = NAMES(p);
  for (int i = 0; all && i < all->count; i++)
    if (all->of[i].length == end - name && !memcmp((char *)all + all->of[i].name, name, end - name)) {
      *numbers = (int *)((char *)all + all->of[i].numbers);
      return all->of[i].many;
    }
  return ONIGERR_UNDEFINED_NAME_REFERENCE;
}
UNLESS_THERE int onig_name_to_group_numbers(OnigRegexType *p, const OnigUChar *name, const OnigUChar *end, int **numbers) { return groups_named(p, name, end, numbers); }
/* Of several groups with that name the last one that takes part in the match */
static int group_named(const OnigRegexType *p, const OnigUChar *name, const OnigUChar *end, const OnigRegion *g)
{
  int *numbers, n = groups_named(p, name, end, &numbers);
  if (n < 0) return n;
  for (int i = n - 1; g && n > 1 && i >= 0; i--)
    if (g->beg[numbers[i]] != ONIG_REGION_NOTPOS) return numbers[i];
  return numbers[n - 1];
}
UNLESS_THERE int onig_name_to_backref_number(OnigRegexType *p, const OnigUChar *name, const OnigUChar *end, const OnigRegion *g) { return group_named(p, name, end, g); }
UNLESS_THERE int onig_foreach_name(OnigRegexType *p, int (*f)(const OnigUChar *, const OnigUChar *, int, int *, OnigRegexType *, void *), void *more)
{
  struct group_names *all = NAMES(p);
  for (int i = 0; all && i < all->count; i++) {
    const OnigUChar *name = (OnigUChar *)all + all->of[i].name;
    int result = f(name, name + all->of[i].length, all->of[i].many, (int *)((char *)all + all->of[i].numbers), p, more);
    if (result) return result;
  }
  return 0;
}

/* ---- matching */

/* here: only at start. Returns where the match begins */
static OnigPosition match_in(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, const OnigUChar *global, const OnigUChar *start, int here, OnigRegion *g)
{
  long long some[2 * 32], *places = p->num_mem < 32 ? some : ALLOC_N(long long, 2 * (p->num_mem + 1));
  if (g) {
    region_resize(g, p->num_mem + 1);
    region_clear(g);
  }
  OnigPosition at = (OnigPosition)boule_regexp_match(SELF(p), (long long)(size_t)text, end - text, global - text, start - text, here, rb_enc_to_index((rb_encoding *)p->enc), (long long)(size_t)places);
  for (int i = 0; g && at >= 0 && i <= p->num_mem; i++) {
    g->beg[i] = places[2 * i];
    g->end[i] = places[2 * i + 1];
  }
  if (at >= 0 && here) at = places[1] - (start - text);
  if (places != some) xfree(places);
  return at;
}
static OnigPosition search_in(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, const OnigUChar *global, const OnigUChar *start, const OnigUChar *range, OnigRegion *g, OnigOptionType options)
{
  if (options & ~(ONIG_OPTION_CAPTURE_GROUP | ONIG_OPTION_DONT_CAPTURE_GROUP)) return ONIG_NO_SUPPORT_CONFIG; /* such as ONIG_OPTION_NOTBOL */
  if (start > end || start < text) {
    if (g) {
      region_resize(g, p->num_mem + 1);
      region_clear(g);
    }
    return ONIG_MISMATCH;
  }
  if (range > start && global == start) {
    OnigRegion own = {0};
    /* CRuby finds some matches that begin at range, depending on how it reads the pattern. Here these must be empty */
    OnigPosition at = match_in(p, text, end, global, start, 0, g ? g : &own);
    int beyond = at > range - text || (at == range - text && (g ? g : &own)->end[0] != at);
    region_free(&own, 0);
    if (!beyond) return at;
    if (g) region_clear(g);
    return ONIG_MISMATCH;
  }
  int forward = range > start;
  for (const OnigUChar *s = start; forward ? s <= range : s && s >= range;) {
    OnigPosition length = match_in(p, text, end, global, s, 1, g);
    if (length != ONIG_MISMATCH) return length < 0 ? length : s - text;
    if (forward ? s >= end : s <= text) break;
    s = forward ? s + rb_enc_mbclen((const char *)s, (const char *)end, (rb_encoding *)p->enc) : enc_start(text, s - 1, end, p->enc);
  }
  return ONIG_MISMATCH;
}
UNLESS_THERE OnigPosition onig_match(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, const OnigUChar *at, OnigRegion *g, OnigOptionType options)
{
  if (options & ~(ONIG_OPTION_CAPTURE_GROUP | ONIG_OPTION_DONT_CAPTURE_GROUP)) return ONIG_NO_SUPPORT_CONFIG;
  return match_in(p, text, end, at, at, 1, g);
}
UNLESS_THERE OnigPosition onig_search(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, const OnigUChar *start, const OnigUChar *range, OnigRegion *g, OnigOptionType options)
{
  return search_in(p, text, end, start, start, range, g, options);
}
UNLESS_THERE OnigPosition onig_search_gpos(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, const OnigUChar *global, const OnigUChar *start, const OnigUChar *range, OnigRegion *g, OnigOptionType options)
{
  return search_in(p, text, end, global, start, range, g, options);
}
UNLESS_THERE OnigPosition onig_scan(OnigRegexType *p, const OnigUChar *text, const OnigUChar *end, OnigRegion *g, OnigOptionType options, int (*f)(OnigPosition, OnigPosition, OnigRegion *, void *), void *more)
{
  OnigPosition n = 0;
  for (const OnigUChar *start = text; start <= end;) {
    OnigPosition at = search_in(p, text, end, start, start, end, g, options);
    if (at == ONIG_MISMATCH) break;
    if (at < 0) return at;
    int result = f(n++, at, g, more);
    if (result) return result;
    if (g->end[0] != start - text) start = text + g->end[0];
    else if (start >= end) break;
    else start += rb_enc_mbclen((const char *)start, (const char *)end, (rb_encoding *)p->enc);
  }
  return n;
}

OnigRegexType *rb_reg_prepare_re(VALUE regexp, VALUE s)
{
  StringValue(s);
  rb_encoding *e = encoding(boule_regexp_prepare(regexp, s));
  struct RRegexp *r = boule_regexp(regexp);
  if (r->ptr->enc == e) return r->ptr;
  if (!r->usecnt) {
    r->ptr->enc = e;
    return r->ptr;
  }
  OnigRegexType *other = xmalloc(sizeof *other); /* somebody uses the other one. The caller has to free this */
  pattern_new(other, regexp, e);
  return other;
}
static VALUE regexp_release(VALUE r)
{
  ((struct RRegexp *)r)->usecnt--;
  return Qnil;
}
struct match_with { OnigPosition (*f)(OnigRegexType *, VALUE, struct re_registers *, void *); OnigRegexType *p; VALUE s; struct re_registers *g; void *more; OnigPosition result; };
static VALUE match_with(VALUE all)
{
  struct match_with *a = (struct match_with *)all;
  a->result = a->f(a->p, a->s, a->g, a->more);
  return Qnil;
}
OnigPosition rb_reg_onig_match(VALUE regexp, VALUE s, OnigPosition (*f)(OnigRegexType *, VALUE, struct re_registers *, void *), void *more, struct re_registers *g)
{
  OnigRegexType *p = rb_reg_prepare_re(regexp, s);
  struct RRegexp *r = boule_regexp(regexp);
  struct match_with a = { f, p, s, g, more, 0 };
  if (p == r->ptr) {
    r->usecnt++;
    rb_ensure(match_with, (VALUE)&a, regexp_release, (VALUE)r);
  }
  else {
    match_with((VALUE)&a);
    whole_pattern_free(p);
  }
  if (a.result >= 0) return a.result;
  region_free(g, 0);
  if (a.result == ONIGERR_TIMEOUT) rb_raise(rb_const_get(rb_cRegexp, rb_intern("TimeoutError")), "regexp match timeout");
  if (a.result != ONIG_MISMATCH) {
    char text[ONIG_MAX_ERROR_MESSAGE_LEN];
    onig_error_code_to_str((OnigUChar *)text, a.result);
    rb_raise(rb_eRegexpError, "%s: %"PRIsVALUE, text, rb_inspect(regexp));
  }
  return a.result;
}
long rb_reg_adjust_startpos(VALUE regexp, VALUE s, long at, int reverse)
{
  rb_encoding *e = encoding(boule_regexp_prepare(regexp, s));
  long length = RSTRING_LEN(s), range = reverse ? -at : length - at;
  if (at <= 0 || rb_enc_mbmaxlen(e) == 1 || at >= length) return at;
  const OnigUChar *text = (OnigUChar *)RSTRING_PTR(s);
  return (long)((range > 0 ? onigenc_get_right_adjust_char_head(e, text, text + at, text + length) : enc_start(text, text + at, text + length, e)) - text);
}

/* What String#sub makes of a replacement such as '\1' */
VALUE rb_reg_regsub(VALUE s, VALUE from, struct re_registers *g, VALUE regexp)
{
  rb_encoding *e = rb_enc_get(s), *from_encoding = rb_enc_get(from);
  const char *p = RSTRING_PTR(s), *end = p + RSTRING_LEN(s), *done = p, *source = RSTRING_PTR(from);
  VALUE made = 0;
  int length;
  while (p < end) {
    int c = rb_enc_ascget(p, end, &length, e);
    const char *escape = p;
    p += c == -1 ? rb_enc_mbclen(p, end, e) : length;
    if (c != '\\' || p == end) continue;
    if (!made) made = rb_str_buf_new(escape - done);
    rb_enc_str_buf_cat(made, done, escape - done, e);
    c = rb_enc_ascget(p, end, &length, e);
    if (c == -1) {
      p += rb_enc_mbclen(p, end, e);
      rb_enc_str_buf_cat(made, escape, p - escape, e);
      done = p;
      continue;
    }
    p += length;
    done = p;
    int group = -1;
    if (c >= '1' && c <= '9') {
      if (NIL_P(regexp) || !noname_groups_count(boule_regexp(regexp)->ptr)) continue;
      group = c - '0';
    }
    else if (c == 'k') {
      if (p >= end || rb_enc_ascget(p, end, &length, e) != '<') {
        rb_enc_str_buf_cat(made, escape, p - escape, e);
        continue;
      }
      const char *name = p + length, *name_end = name;
      while (name_end < end && (c = rb_enc_ascget(name_end, end, &length, e)) != '>') name_end += c == -1 ? rb_enc_mbclen(name_end, end, e) : length;
      if (name_end >= end) rb_raise(rb_eRuntimeError, "invalid group name reference format");
      VALUE n = rb_enc_str_new(name, name_end - name, e);
      rb_encoding *both = NIL_P(regexp) ? e : rb_enc_compatible(regexp, n);
      if (!both || NIL_P(regexp) || (group = group_named(boule_regexp(regexp)->ptr, (const OnigUChar *)name, (const OnigUChar *)name_end, g)) < 1)
        rb_raise(rb_eIndexError, "undefined group name reference: %"PRIsVALUE, n);
      done = p = name_end + length;
    }
    else if (c == '0' || c == '&') group = 0;
    else if (c == '`') rb_enc_str_buf_cat(made, source, g->beg[0], from_encoding);
    else if (c == '\'') rb_enc_str_buf_cat(made, source + g->end[0], RSTRING_LEN(from) - g->end[0], from_encoding);
    else if (c == '+') {
      for (group = g->num_regs - 1; group > 0 && g->beg[group] == -1;) group--;
      if (!group) continue;
    }
    else if (c == '\\') rb_enc_str_buf_cat(made, p - length, length, e);
    else rb_enc_str_buf_cat(made, escape, p - escape, e);
    if (group >= 0 && group < g->num_regs && g->beg[group] != -1) rb_enc_str_buf_cat(made, source + g->beg[group], g->end[group] - g->beg[group], from_encoding);
  }
  if (!made) return s;
  if (done < end) rb_enc_str_buf_cat(made, done, end - done, e);
  return made;
}

/* ---- settings */

UNLESS_THERE int onig_init(void) { return 0; }
UNLESS_THERE int onig_initialize(OnigEncoding encodings[], int n) { return 0; }
UNLESS_THERE int onig_end(void) { return 0; }
/* There are no such limits: Regexp.timeout ends what takes too long */
UNLESS_THERE unsigned int onig_get_match_stack_limit_size(void) { return 0; }
UNLESS_THERE int onig_set_match_stack_limit_size(unsigned int size) { return size ? ONIG_NO_SUPPORT_CONFIG : 0; }
enum { PARSE_DEPTH_LIMIT = 4096 };
UNLESS_THERE unsigned int onig_get_parse_depth_limit(void) { return PARSE_DEPTH_LIMIT; }
UNLESS_THERE int onig_set_parse_depth_limit(unsigned int depth) { return depth && depth != PARSE_DEPTH_LIMIT ? ONIG_NO_SUPPORT_CONFIG : 0; }
UNLESS_THERE OnigCaseFoldType onig_get_default_case_fold_flag(void) { return OnigDefaultCaseFoldFlag; }
UNLESS_THERE int onig_set_default_case_fold_flag(OnigCaseFoldType flag) { return flag == OnigDefaultCaseFoldFlag ? 0 : ONIG_NO_SUPPORT_CONFIG; }

UNLESS_THERE int onig_set_default_syntax(const OnigSyntaxType *syntax)
{
  OnigDefaultSyntax = syntax ? syntax : &OnigSyntaxRuby;
  return 0;
}
UNLESS_THERE void onig_copy_syntax(OnigSyntaxType *to, const OnigSyntaxType *from) { *to = *from; }
UNLESS_THERE unsigned int onig_get_syntax_op(const OnigSyntaxType *syntax) { return syntax->op; }
UNLESS_THERE unsigned int onig_get_syntax_op2(const OnigSyntaxType *syntax) { return syntax->op2; }
UNLESS_THERE unsigned int onig_get_syntax_behavior(const OnigSyntaxType *syntax) { return syntax->behavior; }
UNLESS_THERE OnigOptionType onig_get_syntax_options(const OnigSyntaxType *syntax) { return syntax->options; }
UNLESS_THERE void onig_set_syntax_op(OnigSyntaxType *syntax, unsigned int op) { syntax->op = op; }
UNLESS_THERE void onig_set_syntax_op2(OnigSyntaxType *syntax, unsigned int op) { syntax->op2 = op; }
UNLESS_THERE void onig_set_syntax_behavior(OnigSyntaxType *syntax, unsigned int behavior) { syntax->behavior = behavior; }
UNLESS_THERE void onig_set_syntax_options(OnigSyntaxType *syntax, OnigOptionType options) { syntax->options = options; }
UNLESS_THERE int onig_set_meta_char(OnigSyntaxType *syntax, unsigned int what, OnigCodePoint code)
{
  OnigMetaCharTableType *all = &syntax->meta_char_table;
  switch (what) {
  case ONIG_META_CHAR_ESCAPE: all->esc = code; return 0;
  case ONIG_META_CHAR_ANYCHAR: all->anychar = code; return 0;
  case ONIG_META_CHAR_ANYTIME: all->anytime = code; return 0;
  case ONIG_META_CHAR_ZERO_OR_ONE_TIME: all->zero_or_one_time = code; return 0;
  case ONIG_META_CHAR_ONE_OR_MORE_TIME: all->one_or_more_time = code; return 0;
  case ONIG_META_CHAR_ANYCHAR_ANYTIME: all->anychar_anytime = code; return 0;
  }
  return ONIGERR_INVALID_ARGUMENT;
}

/* ---- characters */

UNLESS_THERE void onig_copy_encoding(OnigEncodingType *to, OnigEncoding from) { *to = *from; }
UNLESS_THERE int onigenc_init(void) { return 0; }
static OnigEncoding onig_default_encoding;
UNLESS_THERE OnigEncoding onigenc_get_default_encoding(void) { return onig_default_encoding ? onig_default_encoding : encoding(0); }
UNLESS_THERE int onigenc_set_default_encoding(OnigEncoding e)
{
  onig_default_encoding = e;
  return 0;
}
static int character_length(const OnigUChar *p, const OnigUChar *end, OnigEncoding e)
{
  int n = enc_length(p, end, e);
  if (!MBCLEN_CHARFOUND_P(n)) return MBCLEN_NEEDMORE_P(n) ? (int)(end - p) : p < end;
  return MBCLEN_CHARFOUND_LEN(n) < end - p ? MBCLEN_CHARFOUND_LEN(n) : (int)(end - p);
}
UNLESS_THERE int onigenc_mbclen(const OnigUChar *p, const OnigUChar *end, OnigEncoding e) { return character_length(p, end, e); }
UNLESS_THERE int onigenc_strlen(OnigEncoding e, const OnigUChar *p, const OnigUChar *end)
{
  int n = 0;
  for (; p < end; n++) p += character_length(p, end, e);
  return n;
}
/* Up to a character of zeros */
static const OnigUChar *text_end(OnigEncoding e, const OnigUChar *p, int *characters)
{
  static const char zeros[8];
  for (*characters = 0; memcmp(p, zeros, ONIGENC_MBC_MINLEN(e)); ++*characters) {
    int found = 0;
    for (int n = ONIGENC_MBC_MINLEN(e); !found && n <= ONIGENC_MBC_MAXLEN(e); n++) { /* reads no byte that may not be there */
      int length = enc_length(p, p + n, e);
      if (MBCLEN_CHARFOUND_P(length)) found = MBCLEN_CHARFOUND_LEN(length);
      else if (!MBCLEN_NEEDMORE_P(length)) break;
    }
    p += found ? found : 1;
  }
  return p;
}
UNLESS_THERE int onigenc_strlen_null(OnigEncoding e, const OnigUChar *s)
{
  int n;
  text_end(e, s, &n);
  return n;
}
UNLESS_THERE int onigenc_str_bytelen_null(OnigEncoding e, const OnigUChar *s)
{
  int n;
  return (int)(text_end(e, s, &n) - s);
}
UNLESS_THERE OnigUChar *onigenc_get_prev_char_head(OnigEncoding e, const OnigUChar *start, const OnigUChar *s, const OnigUChar *end)
{
  return s <= start ? NULL : enc_start(start, s - 1, end, e);
}
UNLESS_THERE OnigUChar *onigenc_get_right_adjust_char_head_with_prev(OnigEncoding e, const OnigUChar *start, const OnigUChar *s, const OnigUChar *end, const OnigUChar **before)
{
  OnigUChar *p = enc_start(start, s, end, e);
  if (before) *before = p < s ? p : NULL;
  return p < s ? p + character_length(p, end, e) : p;
}
UNLESS_THERE OnigUChar *onigenc_step_back(OnigEncoding e, const OnigUChar *start, const OnigUChar *s, const OnigUChar *end, int n)
{
  for (; s && n > 0; n--) s = s <= start ? NULL : enc_start(start, s - 1, end, e);
  return (OnigUChar *)s;
}
UNLESS_THERE int onigenc_ascii_only_case_map(OnigCaseFoldType *flags, const OnigUChar **from, const OnigUChar *end, OnigUChar *to, OnigUChar *to_end, const struct OnigEncodingTypeST *e)
{
  OnigUChar *start = to;
  while (*from < end && to < to_end) {
    int length = enc_length(*from, end, e);
    if (length < 0) return length;
    OnigCodePoint c = enc_code(*from, end, e);
    *from += length;
    if (c >= 'a' && c <= 'z' && (*flags & ONIGENC_CASE_UPCASE)) {
      *flags |= ONIGENC_CASE_MODIFIED;
      c -= 'a' - 'A';
    }
    else if (c >= 'A' && c <= 'Z' && (*flags & (ONIGENC_CASE_DOWNCASE | ONIGENC_CASE_FOLD))) {
      *flags |= ONIGENC_CASE_MODIFIED;
      c += 'a' - 'A';
    }
    to += enc_put(c, to, e);
    if (*flags & ONIGENC_CASE_TITLECASE) *flags ^= ONIGENC_CASE_UPCASE | ONIGENC_CASE_DOWNCASE | ONIGENC_CASE_TITLECASE;
  }
  return (int)(to - start);
}
