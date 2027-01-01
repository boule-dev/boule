#include <ruby.h>
#include <ruby/digest.h>

typedef struct { unsigned long long sum, n; } sum_t;

static int fails;

static int sum_init(void *context)
{
  sum_t *s = context;
  s->sum = 5381;
  s->n = 0;
  return !fails;
}

static void sum_update(void *context, unsigned char *p, size_t n)
{
  sum_t *s = context;
  s->n += n;
  while (n--) s->sum = s->sum * 33 ^ *p++;
}

static int sum_finish(void *context, unsigned char *to)
{
  sum_t *s = context;
  for (int i = 0; i < 8; i++) to[i] = s->sum >> (8 * i);
  to[8] = (unsigned char)s->n;
  return 1;
}

static const rb_digest_metadata_t sum = {RUBY_DIGEST_API_VERSION, 9, 32, sizeof(sum_t), sum_init, sum_update, sum_finish};

/* Functions with other types, as many C libraries have them */
static int other_init(sum_t *s) { return sum_init(s); }
static int Other_Update(void *s, const void *p, unsigned int n) { sum_update(s, (unsigned char *)p, n); return 1; }
static int Other_Final(unsigned char *to, sum_t *s) { return sum_finish(s, to); }
static DEFINE_UPDATE_FUNC_FOR_UINT(Other)
static DEFINE_FINISH_FUNC_FROM_FINAL(Other)
static int other_update(sum_t *s, const char *p, size_t n) { sum_update(s, (unsigned char *)p, n); return 1; }

static const rb_digest_metadata_t other = {3, 9, 64, sizeof(sum_t), (rb_digest_hash_init_func_t)other_init, rb_digest_Other_update, rb_digest_Other_finish};
static const rb_digest_metadata_t cast = {3, 9, 64, sizeof(sum_t), (rb_digest_hash_init_func_t)other_init, (rb_digest_hash_update_func_t)other_update, sum_finish};
static const rb_digest_metadata_t old = {2, 9, 64, sizeof(sum_t), sum_init, sum_update, sum_finish};

static VALUE set_fails(VALUE self, VALUE v)
{
  fails = RTEST(v);
  return v;
}

void Init_digest_test(void)
{
  VALUE module = rb_digest_namespace(), base = rb_path2class("Digest::Base");
  rb_iv_set(rb_define_class_under(module, "Sum", base), "metadata", rb_digest_make_metadata(&sum));
  rb_ivar_set(rb_define_class_under(module, "Other", base), rb_id_metadata(), rb_digest_make_metadata(&other));
  rb_ivar_set(rb_define_class_under(module, "Cast", base), rb_id_metadata(), rb_digest_make_metadata(&cast));
  rb_ivar_set(rb_define_class_under(module, "Old", base), rb_id_metadata(), rb_digest_make_metadata(&old));
  rb_iv_set(rb_define_class_under(module, "Wrong", base), "metadata", rb_str_new_cstr("no metadata"));
  rb_define_module_function(rb_define_module("DigestTest"), "fails", set_fails, 1);
}
