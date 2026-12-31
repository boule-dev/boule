/* The hash tables of ruby/st.h, which extensions use for tables of their own. Part of boule.c. The entries are in an array, in the order in which
   they came, and `bins` finds them by hash: 0 is empty, 1 was deleted, and more is the number of an entry plus 2. */
#include <ruby/st.h>
#include <stdlib.h>

struct st_table_entry { st_index_t hash; st_data_t key, record; };

enum { EMPTY, DELETED, FIRST };
#define GONE (~(st_index_t)0) /* the hash of a deleted entry */
#define NONE (~(st_index_t)0)
#define SIZE(power) ((st_index_t)1 << (power))

static void *st_memory(size_t n)
{
  void *p = calloc(n, 1);
  if (!p) rb_memerror();
  return p;
}

static st_index_t hash_of(const st_table *t, st_data_t key)
{
  st_index_t h = t->type->hash(key);
  return h == GONE ? 0 : h;
}

static st_index_t first_bin(const st_table *t, st_index_t hash) { return hash * 0x9E3779B97F4A7C15u >> (64 - t->bin_power); }

static void st_allocate(st_table *t, st_index_t entries)
{
  t->entry_power = 2;
  while (SIZE(t->entry_power) < entries) t->entry_power++;
  t->bin_power = t->entry_power + 1;
  t->entries = st_memory(SIZE(t->entry_power) * sizeof *t->entries);
  t->bins = st_memory(SIZE(t->bin_power) * sizeof *t->bins);
  t->entries_start = t->entries_bound = 0;
}

static void st_append(st_table *t, st_index_t hash, st_data_t key, st_data_t record)
{
  st_index_t mask = SIZE(t->bin_power) - 1, b = first_bin(t, hash);
  while (t->bins[b] >= FIRST) b = (b + 1) & mask;
  t->bins[b] = t->entries_bound + FIRST;
  t->entries[t->entries_bound++] = (st_table_entry){hash, key, record};
}

static void st_grow(st_table *t)
{
  st_table_entry *old = t->entries;
  st_index_t from = t->entries_start, to = t->entries_bound;
  free(t->bins);
  st_allocate(t, t->num_entries * 2 + 1);
  for (st_index_t i = from; i < to; i++)
    if (old[i].hash != GONE) st_append(t, old[i].hash, old[i].key, old[i].record);
  free(old);
  t->rebuilds_num++;
}

/* The number of an entry. The comparison can run Ruby code that changes the table. */
static st_index_t st_find(st_table *t, st_index_t hash, st_data_t key, st_index_t *bin)
{
again:;
  st_index_t mask = SIZE(t->bin_power) - 1;
  unsigned rebuilt = t->rebuilds_num;
  for (st_index_t b = first_bin(t, hash); t->bins[b] != EMPTY; b = (b + 1) & mask) {
    st_index_t i = t->bins[b];
    if (i < FIRST || t->entries[i -= FIRST].hash != hash) continue;
    int same = t->entries[i].key == key || t->type->compare(key, t->entries[i].key) == 0;
    if (rebuilt != t->rebuilds_num) goto again;
    if (!same) continue;
    if (bin) *bin = b;
    return i;
  }
  return NONE;
}

static void st_remove(st_table *t, st_index_t i, st_index_t bin)
{
  t->bins[bin] = DELETED;
  t->entries[i].hash = GONE;
  t->num_entries--;
  while (t->entries_start < t->entries_bound && t->entries[t->entries_start].hash == GONE) t->entries_start++;
}

int rb_st_numcmp(st_data_t a, st_data_t b) { return a != b; }
st_index_t rb_st_numhash(st_data_t n) { return n ^ n >> 32; }

/* Only ASCII letters, whatever the locale is */
int rb_st_locale_insensitive_strncasecmp(const char *a, const char *b, size_t n)
{
  for (; n; n--, a++, b++) {
    unsigned char x = *a, y = *b;
    if (x >= 'A' && x <= 'Z') x |= 32;
    if (y >= 'A' && y <= 'Z') y |= 32;
    if (x != y) return x < y ? -1 : 1;
    if (!x) break;
  }
  return 0;
}
int rb_st_locale_insensitive_strcasecmp(const char *a, const char *b) { return rb_st_locale_insensitive_strncasecmp(a, b, SIZE_MAX); }

st_index_t rb_st_hash(const void *p, size_t n, st_index_t h)
{
  h ^= 0xCBF29CE484222325u;
  for (const unsigned char *s = p; n; n--) h = (h ^ *s++) * 0x100000001B3u;
  return h ^ h >> 32;
}
#undef st_hash_uint
#undef st_hash_uint32
#undef st_hash_end
st_index_t rb_st_hash_uint(st_index_t h, st_index_t i) { return rb_st_hash(&i, sizeof i, h); }
st_index_t rb_st_hash_uint32(st_index_t h, uint32_t i) { return rb_st_hash(&i, sizeof i, h); }
st_index_t rb_st_hash_end(st_index_t h) { return h ^ h >> 29; }

static int string_compare(st_data_t a, st_data_t b) { return strcmp((const char *)a, (const char *)b); }
static st_index_t string_hash(st_data_t s) { return rb_st_hash((const char *)s, strlen((const char *)s), 0); }
static int case_compare(st_data_t a, st_data_t b) { return rb_st_locale_insensitive_strcasecmp((const char *)a, (const char *)b); }
static st_index_t case_hash(st_data_t s)
{
  st_index_t h = 0;
  for (const char *p = (const char *)s; *p; p++) h = h * 31 + (*p >= 'A' && *p <= 'Z' ? *p | 32 : *p);
  return h;
}
static const struct st_hash_type numbers = {rb_st_numcmp, rb_st_numhash}, strings = {string_compare, string_hash}, insensitive = {case_compare, case_hash};

st_table *rb_st_init_table_with_size(const struct st_hash_type *type, st_index_t n)
{
  st_table *t = st_memory(sizeof *t);
  t->type = type;
  st_allocate(t, n);
  return t;
}
st_table *rb_st_init_table(const struct st_hash_type *type) { return rb_st_init_table_with_size(type, 0); }
st_table *rb_st_init_numtable(void) { return rb_st_init_table(&numbers); }
st_table *rb_st_init_numtable_with_size(st_index_t n) { return rb_st_init_table_with_size(&numbers, n); }
st_table *rb_st_init_strtable(void) { return rb_st_init_table(&strings); }
st_table *rb_st_init_strtable_with_size(st_index_t n) { return rb_st_init_table_with_size(&strings, n); }
st_table *rb_st_init_strcasetable(void) { return rb_st_init_table(&insensitive); }
st_table *rb_st_init_strcasetable_with_size(st_index_t n) { return rb_st_init_table_with_size(&insensitive, n); }

void rb_st_free_table(st_table *t) { free(t->bins); free(t->entries); free(t); }
void rb_st_clear(st_table *t)
{
  free(t->bins);
  free(t->entries);
  st_allocate(t, 0);
  t->num_entries = 0;
  t->rebuilds_num++;
}
st_table *rb_st_copy(st_table *t)
{
  st_table *n = rb_st_init_table_with_size(t->type, t->num_entries);
  for (st_index_t i = t->entries_start; i < t->entries_bound; i++)
    if (t->entries[i].hash != GONE) st_append(n, t->entries[i].hash, t->entries[i].key, t->entries[i].record);
  n->num_entries = t->num_entries;
  return n;
}
size_t rb_st_table_size(const st_table *t) { return t->num_entries; }
size_t rb_st_memsize(const st_table *t) { return sizeof *t + SIZE(t->entry_power) * sizeof *t->entries + SIZE(t->bin_power) * sizeof *t->bins; }

int rb_st_lookup(st_table *t, st_data_t key, st_data_t *record)
{
  st_index_t i = st_find(t, hash_of(t, key), key, 0);
  if (i == NONE) return 0;
  if (record) *record = t->entries[i].record;
  return 1;
}
int rb_st_get_key(st_table *t, st_data_t key, st_data_t *found)
{
  st_index_t i = st_find(t, hash_of(t, key), key, 0);
  if (i == NONE) return 0;
  if (found) *found = t->entries[i].key;
  return 1;
}

static void st_add(st_table *t, st_index_t hash, st_data_t key, st_data_t record)
{
  if (t->entries_bound == SIZE(t->entry_power)) st_grow(t);
  st_append(t, hash, key, record);
  t->num_entries++;
}
void rb_st_add_direct(st_table *t, st_data_t key, st_data_t record) { st_add(t, hash_of(t, key), key, record); }
int rb_st_insert2(st_table *t, st_data_t key, st_data_t record, st_data_t (*copy)(st_data_t))
{
  st_index_t hash = hash_of(t, key), i = st_find(t, hash, key, 0);
  if (i != NONE) {
    t->entries[i].record = record;
    return 1;
  }
  if (copy) key = copy(key);
  st_add(t, hash, key, record);
  return 0;
}
int rb_st_insert(st_table *t, st_data_t key, st_data_t record) { return rb_st_insert2(t, key, record, 0); }

int rb_st_delete(st_table *t, st_data_t *key, st_data_t *record)
{
  st_index_t bin, i = st_find(t, hash_of(t, *key), *key, &bin);
  if (record) *record = i == NONE ? 0 : t->entries[i].record;
  if (i == NONE) return 0;
  *key = t->entries[i].key;
  st_remove(t, i, bin);
  return 1;
}
int rb_st_delete_safe(st_table *t, st_data_t *key, st_data_t *record, st_data_t never) { return rb_st_delete(t, key, record); }
void rb_st_cleanup_safe(st_table *t, st_data_t never) {}
int rb_st_shift(st_table *t, st_data_t *key, st_data_t *record)
{
  if (record) *record = 0;
  if (!t->num_entries) return 0;
  *key = t->entries[t->entries_start].key;
  return rb_st_delete(t, key, record);
}

int rb_st_update(st_table *t, st_data_t key, st_update_callback_func *f, st_data_t arg)
{
  st_index_t hash = hash_of(t, key), bin, i = st_find(t, hash, key, &bin);
  int existing = i != NONE;
  st_data_t k = existing ? t->entries[i].key : key, v = existing ? t->entries[i].record : 0;
  int result = f(&k, &v, arg, existing);
  if (existing && (i = st_find(t, hash, key, &bin)) == NONE) return existing;
  if (result == ST_DELETE) {
    if (existing) st_remove(t, i, bin);
  }
  else if (result == ST_CONTINUE) {
    if (existing) t->entries[i].key = k, t->entries[i].record = v;
    else st_add(t, hash, k, v);
  }
  return existing;
}

/* f may change the table. If that moves the entries, the current one is looked up again. */
#define EACH(t, i, e) \
  for (st_index_t i = (t)->entries_start; i < (t)->entries_bound; i++) { \
    st_table_entry e = (t)->entries[i]; \
    if (e.hash == GONE) continue; \
    unsigned rebuilt = (t)->rebuilds_num;
#define AGAIN(t, i, e, otherwise) \
    if (rebuilt != (t)->rebuilds_num) { \
      st_index_t now = st_find(t, e.hash, e.key, 0); \
      if (now != NONE) i = now; \
      else otherwise; \
    }
#define TELL { f(0, 0, arg, 1); return 1; }
static void st_remove_same(st_table *t, st_table_entry e)
{
  st_index_t bin, i = st_find(t, e.hash, e.key, &bin);
  if (i != NONE) st_remove(t, i, bin);
}

int rb_st_foreach(st_table *t, st_foreach_callback_func *f, st_data_t arg)
{
  EACH(t, i, e)
    int result = f(e.key, e.record, arg);
    if (result == ST_STOP || result == ST_CHECK) return 0;
    AGAIN(t, i, e, {})
    if (result == ST_DELETE) st_remove_same(t, e);
  }
  return 0;
}
int rb_st_foreach_check(st_table *t, st_foreach_check_callback_func *f, st_data_t arg, st_data_t never)
{
  EACH(t, i, e)
    int result = f(e.key, e.record, arg, 0);
    if (result == ST_STOP) return 0;
    AGAIN(t, i, e, TELL)
    if (result == ST_DELETE) st_remove_same(t, e);
  }
  return 0;
}
int rb_st_foreach_with_replace(st_table *t, st_foreach_check_callback_func *f, st_update_callback_func *replace, st_data_t arg)
{
  EACH(t, i, e)
    int result = f(e.key, e.record, arg, 0);
    if (result == ST_STOP) return 0;
    AGAIN(t, i, e, TELL)
    if (result == ST_DELETE) st_remove_same(t, e);
    else if (result == ST_REPLACE) replace(&t->entries[i].key, &t->entries[i].record, arg, 1);
  }
  return 0;
}

#define COPY(name, field) \
  st_index_t name(st_table *t, st_data_t *to, st_index_t n) \
  { \
    st_index_t c = 0; \
    for (st_index_t i = t->entries_start; i < t->entries_bound && c < n; i++) \
      if (t->entries[i].hash != GONE) to[c++] = t->entries[i].field; \
    return c; \
  }
COPY(rb_st_keys, key)
COPY(rb_st_values, record)
st_index_t rb_st_keys_check(st_table *t, st_data_t *to, st_index_t n, st_data_t never) { return rb_st_keys(t, to, n); }
st_index_t rb_st_values_check(st_table *t, st_data_t *to, st_index_t n, st_data_t never) { return rb_st_values(t, to, n); }

/* with VALUEs; the function may add nothing */
struct safe_foreach { int (*f)(st_data_t, st_data_t, st_data_t); st_data_t arg; };
static int safe_one(st_data_t k, st_data_t v, st_data_t p, int error)
{
  struct safe_foreach *s = (struct safe_foreach *)p;
  return s->f(k, v, s->arg);
}
#undef st_foreach_safe
void rb_st_foreach_safe(st_table *t, int (*f)(st_data_t, st_data_t, st_data_t), st_data_t arg)
{
  struct safe_foreach s = {f, arg};
  if (rb_st_foreach_check(t, safe_one, (st_data_t)&s, 0)) rb_raise(rb_eRuntimeError, "hash modified during iteration");
}
