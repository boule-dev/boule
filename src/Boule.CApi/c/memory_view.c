/* Memory views: an extension shows the memory of its objects, others read it without knowing the extension. Part of boule.c */

#include <ruby/memory_view.h>

/* Those that are shown at the moment and how often, which must stay. In CRuby one for all extensions, here each has its own */
static st_table *shown_objects;
static int mark_shown(st_data_t object, st_data_t times, st_data_t more)
{
  rb_gc_mark((VALUE)object);
  return ST_CONTINUE;
}
static void mark_all_shown(void *table) { st_foreach((st_table *)table, mark_shown, 0); }
const rb_data_type_t rb_memory_view_exported_object_registry_data_type = { "memory_view/exported_object_registry", { mark_all_shown } };
VALUE rb_memory_view_exported_object_registry = Qundef;

static void count_shown(VALUE object, int by)
{
  if (!shown_objects) {
    shown_objects = st_init_numtable();
    rb_memory_view_exported_object_registry = TypedData_Wrap_Struct(0, &rb_memory_view_exported_object_registry_data_type, shown_objects);
    rb_gc_register_address(&rb_memory_view_exported_object_registry);
  }
  st_data_t key = (st_data_t)object, times = 0;
  int known = st_lookup(shown_objects, key, &times);
  if (by > 0 || times > 1) st_insert(shown_objects, key, times + by);
  else if (known) st_delete(shown_objects, &key, NULL);
}

/* The class knows the address of its entry and who can call the functions there: all extensions that are machine code, but of those that are IL only the one that has them */
#ifdef BOULE_IL
#define CALLERS ULL2NUM((unsigned long long)(size_t)&shown_objects)
#else
#define CALLERS INT2FIX(0)
#endif
static ID view_entry(void) { return rb_intern("__memory_view__"); }

bool rb_memory_view_register(VALUE class, const rb_memory_view_entry_t *entry)
{
  Check_Type(class, T_CLASS);
  if (!NIL_P(rb_attr_get(class, view_entry()))) {
    rb_warning("Duplicated registration of memory view to %" PRIsVALUE, class);
    return false;
  }
  rb_ivar_set(class, view_entry(), rb_ary_new_from_args(2, ULL2NUM((unsigned long long)(size_t)entry), CALLERS));
  return true;
}
static const rb_memory_view_entry_t *entry_of(VALUE object)
{
  VALUE class = CLASS_OF(object), known;
  while (NIL_P(known = rb_attr_get(class, view_entry()))) {
    class = rb_class_superclass(class);
    if (NIL_P(class) || class == rb_cObject || class == rb_cBasicObject) return NULL;
  }
  return RTEST(rb_equal(rb_ary_entry(known, 1), CALLERS)) ? (const rb_memory_view_entry_t *)(size_t)NUM2ULL(rb_ary_entry(known, 0)) : NULL;
}
bool rb_memory_view_available_p(VALUE object)
{
  const rb_memory_view_entry_t *entry = entry_of(object);
  return entry && entry->available_p_func(object);
}
bool rb_memory_view_get(VALUE object, rb_memory_view_t *view, int flags)
{
  const rb_memory_view_entry_t *entry = entry_of(object);
  if (!entry || !entry->available_p_func(object) || !entry->get_func(object, view, flags)) return false;
  view->_memory_view_entry = entry;
  count_shown(view->obj, 1);
  return true;
}
bool rb_memory_view_release(rb_memory_view_t *view)
{
  const rb_memory_view_entry_t *entry = view->_memory_view_entry;
  if (!entry || (entry->release_func && !entry->release_func(view->obj, view))) return false;
  count_shown(view->obj, -1);
  view->obj = Qnil;
  xfree((void *)view->item_desc.components);
  return true;
}
bool rb_memory_view_init_as_byte_array(rb_memory_view_t *view, VALUE object, void *data, const ssize_t length, const bool readonly)
{
  const struct rb_memory_view_entry *entry = view->_memory_view_entry;
  *view = (rb_memory_view_t){ .obj = object, .data = data, .byte_size = length, .readonly = readonly, .item_size = 1, .ndim = 1, ._memory_view_entry = entry };
  return true;
}

/* ---- the places of items */

void rb_memory_view_fill_contiguous_strides(const ssize_t dimensions, const ssize_t item_size, const ssize_t *const shape, const bool row_major, ssize_t *const strides)
{
  ssize_t size = item_size;
  for (ssize_t i = 0; i < dimensions; i++) {
    ssize_t at = row_major ? dimensions - 1 - i : i;
    strides[at] = size;
    size *= shape[at];
  }
}
static bool is_contiguous(const rb_memory_view_t *view, bool row_major)
{
  ssize_t size = view->item_size;
  for (ssize_t i = 0; i < view->ndim; i++) {
    ssize_t at = row_major ? view->ndim - 1 - i : i;
    if (view->strides[at] != size) return false;
    size *= view->shape[at];
  }
  return true;
}
bool rb_memory_view_is_row_major_contiguous(const rb_memory_view_t *view) { return is_contiguous(view, true); }
bool rb_memory_view_is_column_major_contiguous(const rb_memory_view_t *view) { return is_contiguous(view, false); }
void *rb_memory_view_get_item_pointer(rb_memory_view_t *view, const ssize_t *indices)
{
  char *at = view->data;
  if (view->ndim == 1) return at + indices[0] * (view->strides ? view->strides[0] : view->item_size);
  if (!view->strides) { /* rows one after the other */
    ssize_t number = 0;
    for (ssize_t i = 0; i < view->ndim; i++) number = number * view->shape[i] + indices[i];
    return at + number * view->item_size;
  }
  for (ssize_t i = 0; i < view->ndim; i++) {
    at += indices[i] * view->strides[i];
    if (view->sub_offsets && view->sub_offsets[i] >= 0) at = *(char **)at + view->sub_offsets[i];
  }
  return at;
}

/* ---- what is in an item */

/* One part of a format such as "s!<3" at *p, which goes on to the next. false if it is wrong */
static bool format_part(const char **p, rb_memory_view_item_component_t *part, size_t *alignment)
{
  const char *at = *p;
  char type = *at++;
  bool native = false;
  char order = 0;
  for (;; at++) {
    if (*at == '!' || *at == '_') {
      if (!strchr("sSiIlLqQjJ", type)) return false;
      native = true;
    }
    else if (*at == '<' || *at == '>') {
      if (order || !strchr("sSiIlLqQjJ", type)) return false;
      order = *at;
    }
    else break;
  }
  size_t repeat = 1;
  if (ISDIGIT(*at))
    for (repeat = 0; ISDIGIT(*at); at++) repeat = 10 * repeat + (*at - '0');
  size_t size;
#define SIZE_OF(type) (*alignment = RUBY_ALIGNOF(type), size = sizeof(type))
  switch (type) {
  case 'x': case 'c': case 'C': size = 1; *alignment = 0; break;
  case 's': case 'S': case 'n': case 'v': SIZE_OF(short); break;
  case 'i': case 'I': SIZE_OF(int); break;
  case 'l': case 'L':
    if (native) SIZE_OF(long);
    else SIZE_OF(int32_t);
    break;
  case 'N': case 'V': SIZE_OF(int32_t); break;
  case 'f': case 'e': case 'g': SIZE_OF(float); break;
  case 'q': case 'Q': SIZE_OF(long long); break;
  case 'd': case 'E': case 'G': SIZE_OF(double); break;
  case 'j': case 'J': SIZE_OF(intptr_t); break;
  default: return false;
  }
#undef SIZE_OF
  *part = (rb_memory_view_item_component_t){ .format = type, .native_size_p = native, .little_endian_p = order != '>' && !strchr("gGnN", type), .size = size, .repeat = repeat };
  *p = at;
  return true;
}
/* Returns the size of an item, -1 if the format is wrong. parts is NULL for only counting them */
static ssize_t format_parts(const char *format, rb_memory_view_item_component_t *parts, size_t *count, const char **wrong)
{
  bool aligned = *format == '|';
  size_t at = 0, largest = 0;
  *count = 0;
  for (const char *p = format + aligned; *p;) {
    if (ISSPACE(*p)) {
      p++;
      continue;
    }
    rb_memory_view_item_component_t part;
    size_t alignment;
    if (!format_part(&p, &part, &alignment)) {
      if (wrong) *wrong = p;
      return -1;
    }
    if (alignment > largest) largest = alignment;
    if (aligned && alignment > 1) at = (at + alignment - 1) / alignment * alignment;
    part.offset = at;
    at += part.size * part.repeat;
    if (part.format == 'x') continue;
    if (parts) parts[*count] = part;
    ++*count;
  }
  if (aligned && largest > 1) at = (at + largest - 1) / largest * largest;
  return (ssize_t)at;
}
ssize_t rb_memory_view_parse_item_format(const char *format, rb_memory_view_item_component_t **parts, size_t *count, const char **wrong)
{
  if (!format) return 1;
  size_t n;
  ssize_t size = format_parts(format, NULL, &n, wrong);
  if (size < 0 || !parts || !count) return size;
  *parts = ALLOC_N(rb_memory_view_item_component_t, n);
  return format_parts(format, *parts, count, NULL);
}
ssize_t rb_memory_view_item_size_from_format(const char *format, const char **wrong) { return rb_memory_view_parse_item_format(format, NULL, NULL, wrong); }
void rb_memory_view_prepare_item_desc(rb_memory_view_t *view)
{
  if (view->item_desc.components) return;
  const char *wrong;
  if (rb_memory_view_parse_item_format(view->format, (rb_memory_view_item_component_t **)&view->item_desc.components, &view->item_desc.length, &wrong) < 0)
    rb_raise(rb_eRuntimeError, "Unable to parse item format at %d in \"%s\"", (int)(wrong - view->format), view->format);
}

static VALUE item_number(const char *item, const rb_memory_view_item_component_t *part, size_t i)
{
  union { signed char c; short s; int i; long long q; unsigned char u8; unsigned short us; unsigned int ui; unsigned long long uq; float f; double d; char bytes[8]; } n;
  const int one = 1;
  bool turned = part->little_endian_p != *(const char *)&one;
  item += part->offset + i * part->size;
  for (size_t j = 0; j < part->size; j++) n.bytes[turned ? part->size - 1 - j : j] = item[j];
  switch (part->format) {
  case 'c': return INT2FIX(n.c); /* in CRuby 0 to 255 where char has no sign, as on Linux for arm64 */
  case 'f': case 'e': case 'g': return DBL2NUM(n.f);
  case 'd': case 'E': case 'G': return DBL2NUM(n.d);
  }
  bool is_signed = strchr("silqj", part->format) != NULL;
  switch (part->size) {
  case 1: return INT2FIX(n.u8);
  case 2: return is_signed ? INT2FIX(n.s) : INT2FIX(n.us);
  case 4: return is_signed ? INT2NUM(n.i) : UINT2NUM(n.ui);
  default: return is_signed ? LL2NUM(n.q) : ULL2NUM(n.uq);
  }
}
VALUE rb_memory_view_extract_item_members(const void *item, const rb_memory_view_item_component_t *parts, const size_t count)
{
  if (!item || !parts || !count) return Qnil;
  if (count == 1 && parts->repeat == 1) return item_number(item, parts, 0);
  VALUE all = rb_ary_new();
  for (size_t i = 0; i < count; i++)
    for (size_t j = 0; j < parts[i].repeat; j++) rb_ary_push(all, item_number(item, &parts[i], j));
  return all;
}
VALUE rb_memory_view_get_item(rb_memory_view_t *view, const ssize_t *indices)
{
  void *item = rb_memory_view_get_item_pointer(view, indices);
  if (!view->format) return INT2FIX(*(unsigned char *)item);
  rb_memory_view_prepare_item_desc(view);
  return rb_memory_view_extract_item_members(item, view->item_desc.components, view->item_desc.length);
}
