/* Made by tools/generate-native-api.py. Only for extensions that are machine code: the functions that are in C#. */
#include "native.h"
#define API __attribute__((weak, visibility("hidden")))

struct boule_function boule_functions[] = {
  {"boule_alias_variable"},
  {"boule_allocate"},
  {"boule_ary_len"},
  {"boule_ary_ptr"},
  {"boule_bug"},
  {"boule_call"},
  {"boule_category_warn"},
  {"boule_check_file"},
  {"boule_constant"},
  {"boule_default_encoding"},
  {"boule_define"},
  {"boule_define_variable"},
  {"boule_enc_character"},
  {"boule_enc_code"},
  {"boule_enc_compatible"},
  {"boule_enc_ctype"},
  {"boule_enc_dummy"},
  {"boule_enc_fold"},
  {"boule_enc_length"},
  {"boule_enc_lengths"},
  {"boule_enc_name"},
  {"boule_enc_put"},
  {"boule_enc_start"},
  {"boule_enc_strlen"},
  {"boule_encoding"},
  {"boule_fatal"},
  {"boule_follow"},
  {"boule_get_allocator"},
  {"boule_global"},
  {"boule_id_kind"},
  {"boule_io_memory"},
  {"boule_io_path"},
  {"boule_io_settle"},
  {"boule_io_state"},
  {"boule_io_writer"},
  {"boule_known_symbol"},
  {"boule_leave"},
  {"boule_open_mode"},
  {"boule_own_stack"},
  {"boule_rescue"},
  {"boule_return"},
  {"boule_same_type"},
  {"boule_search"},
  {"boule_select"},
  {"boule_sleep"},
  {"boule_str_add"},
  {"boule_str_convert"},
  {"boule_str_len"},
  {"boule_str_ptr"},
  {"boule_str_terminate"},
  {"boule_struct_define"},
  {"boule_struct_members"},
  {"boule_time"},
  {"boule_trace_arguments"},
  {"boule_trace_event"},
  {"boule_trace_value"},
  {"boule_wait_begin"},
  {"boule_wait_end"},
  {"boule_wait_for_file"},
  {"boule_warn"},
  {"boule_write_bytes"},
  {"rb_Array"},
  {"rb_Float"},
  {"rb_Hash"},
  {"rb_Integer"},
  {"rb_Rational"},
  {"rb_String"},
  {"rb_absint_singlebit_p"},
  {"rb_absint_size"},
  {"rb_alloc_tmp_buffer"},
  {"rb_alloc_tmp_buffer_with_count"},
  {"rb_any_to_s"},
  {"rb_apply"},
  {"rb_ary_cat"},
  {"rb_ary_clear"},
  {"rb_ary_concat"},
  {"rb_ary_delete_at"},
  {"rb_ary_dup"},
  {"rb_ary_entry"},
  {"rb_ary_includes"},
  {"rb_ary_join"},
  {"rb_ary_new_capa"},
  {"rb_ary_new_from_values"},
  {"rb_ary_pop"},
  {"rb_ary_push"},
  {"rb_ary_replace"},
  {"rb_ary_resize"},
  {"rb_ary_reverse"},
  {"rb_ary_shift"},
  {"rb_ary_store"},
  {"rb_ary_subseq"},
  {"rb_ary_unshift"},
  {"rb_assoc_new"},
  {"rb_backref_get"},
  {"rb_backref_set"},
  {"rb_big2ll"},
  {"rb_big2str"},
  {"rb_big2ull"},
  {"rb_big_cmp"},
  {"rb_big_norm"},
  {"rb_big_sign"},
  {"rb_block_call"},
  {"rb_block_call_kw"},
  {"rb_block_given_p"},
  {"rb_block_lambda"},
  {"rb_block_proc"},
  {"rb_call_super"},
  {"rb_call_super_kw"},
  {"rb_catch"},
  {"rb_catch_obj"},
  {"rb_check_array_type"},
  {"rb_check_convert_type"},
  {"rb_check_funcall"},
  {"rb_check_hash_type"},
  {"rb_check_string_type"},
  {"rb_check_type"},
  {"rb_check_typeddata"},
  {"rb_class2name"},
  {"rb_class_inherited_p"},
  {"rb_class_name"},
  {"rb_class_new"},
  {"rb_class_new_instance"},
  {"rb_class_new_instance_kw"},
  {"rb_class_of"},
  {"rb_class_path"},
  {"rb_const_defined"},
  {"rb_const_defined_at"},
  {"rb_const_get"},
  {"rb_const_get_at"},
  {"rb_const_set"},
  {"rb_convert_type"},
  {"rb_copy_generic_ivar"},
  {"rb_cstr2inum"},
  {"rb_cstr_to_dbl"},
  {"rb_cstr_to_inum"},
  {"rb_cvar_defined"},
  {"rb_cvar_get"},
  {"rb_cvar_set"},
  {"rb_data_object_wrap"},
  {"rb_data_object_zalloc"},
  {"rb_data_typed_object_wrap"},
  {"rb_data_typed_object_zalloc"},
  {"rb_define_alias"},
  {"rb_define_alloc_func"},
  {"rb_define_class"},
  {"rb_define_class_under"},
  {"rb_define_const"},
  {"rb_define_module"},
  {"rb_define_module_under"},
  {"rb_during_gc"},
  {"rb_enc_associate_index"},
  {"rb_enc_find_index"},
  {"rb_enc_get_index"},
  {"rb_enc_set_index"},
  {"rb_enc_str_asciionly_p"},
  {"rb_enc_str_coderange"},
  {"rb_ensure"},
  {"rb_enumeratorize"},
  {"rb_enumeratorize_with_size"},
  {"rb_errinfo"},
  {"rb_error_arity"},
  {"rb_error_frozen_object"},
  {"rb_exc_new_str"},
  {"rb_exc_raise"},
  {"rb_f_sprintf"},
  {"rb_fiber_current"},
  {"rb_filesystem_encindex"},
  {"rb_float_new"},
  {"rb_float_new_in_heap"},
  {"rb_float_value"},
  {"rb_frame_this_func"},
  {"rb_free_tmp_buffer"},
  {"rb_funcall_with_block"},
  {"rb_funcallv"},
  {"rb_funcallv_kw"},
  {"rb_funcallv_public"},
  {"rb_gc_adjust_memory_usage"},
  {"rb_gc_location"},
  {"rb_gc_mark"},
  {"rb_gc_mark_maybe"},
  {"rb_gc_mark_movable"},
  {"rb_gc_register_address"},
  {"rb_gc_register_mark_object"},
  {"rb_gc_unregister_address"},
  {"rb_gc_writebarrier"},
  {"rb_gc_writebarrier_unprotect"},
  {"rb_get_alloc_func"},
  {"rb_get_path"},
  {"rb_global_variable"},
  {"rb_gv_get"},
  {"rb_gv_set"},
  {"rb_hash"},
  {"rb_hash_aref"},
  {"rb_hash_aset"},
  {"rb_hash_bulk_insert"},
  {"rb_hash_clear"},
  {"rb_hash_delete"},
  {"rb_hash_dup"},
  {"rb_hash_foreach"},
  {"rb_hash_freeze"},
  {"rb_hash_lookup"},
  {"rb_hash_lookup2"},
  {"rb_hash_new"},
  {"rb_hash_new_capa"},
  {"rb_hash_set_ifnone"},
  {"rb_hash_size"},
  {"rb_hash_size_num"},
  {"rb_id2name"},
  {"rb_id2str"},
  {"rb_id2sym"},
  {"rb_include_module"},
  {"rb_inspect"},
  {"rb_int2big"},
  {"rb_int2inum"},
  {"rb_int_positive_pow"},
  {"rb_integer_pack"},
  {"rb_integer_unpack"},
  {"rb_intern2"},
  {"rb_io_closed_p"},
  {"rb_io_descriptor"},
  {"rb_io_flush"},
  {"rb_io_print"},
  {"rb_io_puts"},
  {"rb_io_timeout"},
  {"rb_io_wait"},
  {"rb_io_write"},
  {"rb_iter_break"},
  {"rb_iter_break_value"},
  {"rb_iv_get"},
  {"rb_iv_set"},
  {"rb_ivar_defined"},
  {"rb_ivar_get"},
  {"rb_ivar_set"},
  {"rb_jump_tag"},
  {"rb_keyword_given_p"},
  {"rb_lastline_get"},
  {"rb_lastline_set"},
  {"rb_ll2inum"},
  {"rb_locale_encindex"},
  {"rb_marshal_dump"},
  {"rb_marshal_load"},
  {"rb_match_busy"},
  {"rb_memhash"},
  {"rb_method_boundp"},
  {"rb_mod_ancestors"},
  {"rb_mod_name"},
  {"rb_module_new"},
  {"rb_num2dbl"},
  {"rb_num2int"},
  {"rb_num2ll"},
  {"rb_num2long"},
  {"rb_num2uint"},
  {"rb_num2ull"},
  {"rb_num2ulong"},
  {"rb_obj_alloc"},
  {"rb_obj_as_string"},
  {"rb_obj_call_init"},
  {"rb_obj_call_init_kw"},
  {"rb_obj_class"},
  {"rb_obj_classname"},
  {"rb_obj_clone"},
  {"rb_obj_dup"},
  {"rb_obj_freeze"},
  {"rb_obj_freeze_inline"},
  {"rb_obj_frozen_p"},
  {"rb_obj_hide"},
  {"rb_obj_instance_variables"},
  {"rb_obj_is_instance_of"},
  {"rb_obj_is_kind_of"},
  {"rb_obj_is_proc"},
  {"rb_obj_method"},
  {"rb_obj_method_arity"},
  {"rb_obj_respond_to"},
  {"rb_out_of_int"},
  {"rb_path2class"},
  {"rb_path_to_class"},
  {"rb_prepend_module"},
  {"rb_proc_call"},
  {"rb_proc_call_with_block"},
  {"rb_proc_new"},
  {"rb_protect"},
  {"rb_range_values"},
  {"rb_rational_den"},
  {"rb_rational_new"},
  {"rb_rational_num"},
  {"rb_reg_new_str"},
  {"rb_reg_nth_match"},
  {"rb_require"},
  {"rb_respond_to"},
  {"rb_set_errinfo"},
  {"rb_singleton_class"},
  {"rb_str2inum"},
  {"rb_str_append"},
  {"rb_str_buf_append"},
  {"rb_str_buf_new"},
  {"rb_str_capacity"},
  {"rb_str_cat"},
  {"rb_str_concat"},
  {"rb_str_drop_bytes"},
  {"rb_str_dup"},
  {"rb_str_encode"},
  {"rb_str_encode_ospath"},
  {"rb_str_equal"},
  {"rb_str_format"},
  {"rb_str_freeze"},
  {"rb_str_inspect"},
  {"rb_str_intern"},
  {"rb_str_locktmp"},
  {"rb_str_modify"},
  {"rb_str_modify_expand"},
  {"rb_str_new"},
  {"rb_str_new_frozen"},
  {"rb_str_new_shared"},
  {"rb_str_new_with_class"},
  {"rb_str_plus"},
  {"rb_str_replace"},
  {"rb_str_resize"},
  {"rb_str_resurrect"},
  {"rb_str_set_len"},
  {"rb_str_split"},
  {"rb_str_subseq"},
  {"rb_str_substr"},
  {"rb_str_tmp_new"},
  {"rb_str_to_dbl"},
  {"rb_str_to_interned_str"},
  {"rb_str_to_inum"},
  {"rb_str_unlocktmp"},
  {"rb_string_value"},
  {"rb_string_value_ptr"},
  {"rb_struct_alloc"},
  {"rb_struct_aref"},
  {"rb_struct_aset"},
  {"rb_struct_getmember"},
  {"rb_struct_members"},
  {"rb_struct_size"},
  {"rb_sym2id"},
  {"rb_sym2str"},
  {"rb_sym_to_s"},
  {"rb_syserr_new_str"},
  {"rb_thread_check_ints"},
  {"rb_thread_current"},
  {"rb_thread_local_aref"},
  {"rb_thread_local_aset"},
  {"rb_throw"},
  {"rb_throw_obj"},
  {"rb_to_encoding_index"},
  {"rb_to_id"},
  {"rb_to_int"},
  {"rb_to_symbol"},
  {"rb_typeddata_inherited_p"},
  {"rb_typeddata_is_kind_of"},
  {"rb_uint2big"},
  {"rb_uint2inum"},
  {"rb_ull2inum"},
  {"rb_undef"},
  {"rb_undef_alloc_func"},
  {"rb_undef_method"},
  {"rb_unexpected_type"},
  {"rb_yield"},
  {"rb_yield_splat"},
  {"rb_yield_values2"},
  {"rb_yield_values_kw"},
  {"ruby_malloc_size_overflow"},
  {"ruby_native_thread_p"},
  {"ruby_stack_check"},
  {"ruby_strdup"},
  {"ruby_thread_has_gvl_p"},
  {"ruby_vm_at_exit"},
  {"ruby_xcalloc"},
  {"ruby_xfree"},
  {"ruby_xmalloc"},
  {"ruby_xmalloc2"},
  {"ruby_xrealloc"},
  {"ruby_xrealloc2"},
  {0}
};

void boule_alias_variable(long a, long b) { ((void (*)(long, long))boule_functions[0].address)(a, b); CHECK }
long boule_allocate(long a) { long r = ((long (*)(long))boule_functions[1].address)(a); CHECK return r; }
long boule_ary_len(long a) { long r = ((long (*)(long))boule_functions[2].address)(a); CHECK return r; }
long boule_ary_ptr(long a) { long r = ((long (*)(long))boule_functions[3].address)(a); CHECK return r; }
void boule_bug(long a) { ((void (*)(long))boule_functions[4].address)(a); CHECK }
long boule_call(long a, long b, int c, long d, long e, int f, int g) { long r = ((long (*)(long, long, int, long, long, int, int))boule_functions[5].address)(a, b, c, d, e, f, g); CHECK return r; }
void boule_category_warn(long a, int b, int c) { ((void (*)(long, int, int))boule_functions[6].address)(a, b, c); CHECK }
void boule_check_file(long a, int b, int c) { ((void (*)(long, int, int))boule_functions[7].address)(a, b, c); CHECK }
long boule_constant(long a) { long r = ((long (*)(long))boule_functions[8].address)(a); CHECK return r; }
int boule_default_encoding(int a) { int r = ((int (*)(int))boule_functions[9].address)(a); CHECK return r; }
void boule_define(long a, long b, long c, int d, int e) { ((void (*)(long, long, long, int, int))boule_functions[10].address)(a, b, c, d, e); CHECK }
void boule_define_variable(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[11].address)(a, b, c); CHECK }
long boule_enc_character(int a, int b) { long r = ((long (*)(int, int))boule_functions[12].address)(a, b); CHECK return r; }
int boule_enc_code(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[13].address)(a, b, c); CHECK return r; }
int boule_enc_compatible(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[14].address)(a, b, c); CHECK return r; }
int boule_enc_ctype(int a, int b, int c) { int r = ((int (*)(int, int, int))boule_functions[15].address)(a, b, c); CHECK return r; }
int boule_enc_dummy(int a) { int r = ((int (*)(int))boule_functions[16].address)(a); CHECK return r; }
int boule_enc_fold(long a, long b, long c, int d) { int r = ((int (*)(long, long, long, int))boule_functions[17].address)(a, b, c, d); CHECK return r; }
int boule_enc_length(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[18].address)(a, b, c); CHECK return r; }
int boule_enc_lengths(int a) { int r = ((int (*)(int))boule_functions[19].address)(a); CHECK return r; }
long boule_enc_name(int a) { long r = ((long (*)(int))boule_functions[20].address)(a); CHECK return r; }
int boule_enc_put(int a, long b, int c) { int r = ((int (*)(int, long, int))boule_functions[21].address)(a, b, c); CHECK return r; }
long boule_enc_start(long a, long b, long c, int d) { long r = ((long (*)(long, long, long, int))boule_functions[22].address)(a, b, c, d); CHECK return r; }
long boule_enc_strlen(long a, long b, int c) { long r = ((long (*)(long, long, int))boule_functions[23].address)(a, b, c); CHECK return r; }
long boule_encoding(int a) { long r = ((long (*)(int))boule_functions[24].address)(a); CHECK return r; }
void boule_fatal(long a) { ((void (*)(long))boule_functions[25].address)(a); CHECK }
void boule_follow(long a, long b) { ((void (*)(long, long))boule_functions[26].address)(a, b); CHECK }
long boule_get_allocator(long a) { long r = ((long (*)(long))boule_functions[27].address)(a); CHECK return r; }
long boule_global(int a) { long r = ((long (*)(int))boule_functions[28].address)(a); CHECK return r; }
int boule_id_kind(long a) { int r = ((int (*)(long))boule_functions[29].address)(a); CHECK return r; }
long boule_io_memory(long a, long b, long c, long d) { long r = ((long (*)(long, long, long, long))boule_functions[30].address)(a, b, c, d); CHECK return r; }
long boule_io_path(long a, int b) { long r = ((long (*)(long, int))boule_functions[31].address)(a, b); CHECK return r; }
void boule_io_settle(long a) { ((void (*)(long))boule_functions[32].address)(a); CHECK }
void boule_io_state(long a, long b) { ((void (*)(long, long))boule_functions[33].address)(a, b); CHECK }
long boule_io_writer(long a) { long r = ((long (*)(long))boule_functions[34].address)(a); CHECK return r; }
long boule_known_symbol(long a) { long r = ((long (*)(long))boule_functions[35].address)(a); CHECK return r; }
void boule_leave(void) { ((void (*)(void))boule_functions[36].address)(); CHECK }
long boule_open_mode(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[37].address)(a, b, c); CHECK return r; }
void boule_own_stack(long a) { ((void (*)(long))boule_functions[38].address)(a); CHECK }
long boule_rescue(long a, long b, long c, long d, int e, long f) { long r = ((long (*)(long, long, long, long, int, long))boule_functions[39].address)(a, b, c, d, e, f); CHECK return r; }
void boule_return(void) { ((void (*)(void))boule_functions[40].address)(); CHECK }
int boule_same_type(long a, long b) { int r = ((int (*)(long, long))boule_functions[41].address)(a, b); CHECK return r; }
long boule_search(long a, long b, long c, int d) { long r = ((long (*)(long, long, long, int))boule_functions[42].address)(a, b, c, d); CHECK return r; }
int boule_select(int a, long b, long c, long d, double e) { int r = ((int (*)(int, long, long, long, double))boule_functions[43].address)(a, b, c, d, e); CHECK return r; }
void boule_sleep(double a) { ((void (*)(double))boule_functions[44].address)(a); CHECK }
void boule_str_add(long a, long b, long c, long d) { ((void (*)(long, long, long, long))boule_functions[45].address)(a, b, c, d); CHECK }
long boule_str_convert(long a, int b, int c) { long r = ((long (*)(long, int, int))boule_functions[46].address)(a, b, c); CHECK return r; }
long boule_str_len(long a) { long r = ((long (*)(long))boule_functions[47].address)(a); CHECK return r; }
long boule_str_ptr(long a) { long r = ((long (*)(long))boule_functions[48].address)(a); CHECK return r; }
void boule_str_terminate(long a) { ((void (*)(long))boule_functions[49].address)(a); CHECK }
long boule_struct_define(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[50].address)(a, b, c, d); CHECK return r; }
int boule_struct_members(long a) { int r = ((int (*)(long))boule_functions[51].address)(a); CHECK return r; }
long boule_time(long a, long b) { long r = ((long (*)(long, long))boule_functions[52].address)(a, b); CHECK return r; }
void boule_trace_arguments(long a) { ((void (*)(long))boule_functions[53].address)(a); CHECK }
int boule_trace_event(void) { int r = ((int (*)(void))boule_functions[54].address)(); CHECK return r; }
long boule_trace_value(int a) { long r = ((long (*)(int))boule_functions[55].address)(a); CHECK return r; }
int boule_wait_begin(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[56].address)(a, b, c); CHECK return r; }
void boule_wait_end(int a) { ((void (*)(int))boule_functions[57].address)(a); CHECK }
long boule_wait_for_file(int a, int b, double c) { long r = ((long (*)(int, int, double))boule_functions[58].address)(a, b, c); CHECK return r; }
void boule_warn(long a, int b) { ((void (*)(long, int))boule_functions[59].address)(a, b); CHECK }
void boule_write_bytes(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[60].address)(a, b, c); CHECK }
API long rb_Array(long a) { long r = ((long (*)(long))boule_functions[61].address)(a); CHECK return r; }
API long rb_Float(long a) { long r = ((long (*)(long))boule_functions[62].address)(a); CHECK return r; }
API long rb_Hash(long a) { long r = ((long (*)(long))boule_functions[63].address)(a); CHECK return r; }
API long rb_Integer(long a) { long r = ((long (*)(long))boule_functions[64].address)(a); CHECK return r; }
API long rb_Rational(long a, long b) { long r = ((long (*)(long, long))boule_functions[65].address)(a, b); CHECK return r; }
API long rb_String(long a) { long r = ((long (*)(long))boule_functions[66].address)(a); CHECK return r; }
API int rb_absint_singlebit_p(long a) { int r = ((int (*)(long))boule_functions[67].address)(a); CHECK return r; }
API long rb_absint_size(long a, long b) { long r = ((long (*)(long, long))boule_functions[68].address)(a, b); CHECK return r; }
API long rb_alloc_tmp_buffer(long a, long b) { long r = ((long (*)(long, long))boule_functions[69].address)(a, b); CHECK return r; }
API long rb_alloc_tmp_buffer_with_count(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[70].address)(a, b, c); CHECK return r; }
API long rb_any_to_s(long a) { long r = ((long (*)(long))boule_functions[71].address)(a); CHECK return r; }
API long rb_apply(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[72].address)(a, b, c); CHECK return r; }
API long rb_ary_cat(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[73].address)(a, b, c); CHECK return r; }
API long rb_ary_clear(long a) { long r = ((long (*)(long))boule_functions[74].address)(a); CHECK return r; }
API long rb_ary_concat(long a, long b) { long r = ((long (*)(long, long))boule_functions[75].address)(a, b); CHECK return r; }
API long rb_ary_delete_at(long a, long b) { long r = ((long (*)(long, long))boule_functions[76].address)(a, b); CHECK return r; }
API long rb_ary_dup(long a) { long r = ((long (*)(long))boule_functions[77].address)(a); CHECK return r; }
API long rb_ary_entry(long a, long b) { long r = ((long (*)(long, long))boule_functions[78].address)(a, b); CHECK return r; }
API long rb_ary_includes(long a, long b) { long r = ((long (*)(long, long))boule_functions[79].address)(a, b); CHECK return r; }
API long rb_ary_join(long a, long b) { long r = ((long (*)(long, long))boule_functions[80].address)(a, b); CHECK return r; }
API long rb_ary_new_capa(long a) { long r = ((long (*)(long))boule_functions[81].address)(a); CHECK return r; }
API long rb_ary_new_from_values(long a, long b) { long r = ((long (*)(long, long))boule_functions[82].address)(a, b); CHECK return r; }
API long rb_ary_pop(long a) { long r = ((long (*)(long))boule_functions[83].address)(a); CHECK return r; }
API long rb_ary_push(long a, long b) { long r = ((long (*)(long, long))boule_functions[84].address)(a, b); CHECK return r; }
API long rb_ary_replace(long a, long b) { long r = ((long (*)(long, long))boule_functions[85].address)(a, b); CHECK return r; }
API long rb_ary_resize(long a, long b) { long r = ((long (*)(long, long))boule_functions[86].address)(a, b); CHECK return r; }
API long rb_ary_reverse(long a) { long r = ((long (*)(long))boule_functions[87].address)(a); CHECK return r; }
API long rb_ary_shift(long a) { long r = ((long (*)(long))boule_functions[88].address)(a); CHECK return r; }
API void rb_ary_store(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[89].address)(a, b, c); CHECK }
API long rb_ary_subseq(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[90].address)(a, b, c); CHECK return r; }
API long rb_ary_unshift(long a, long b) { long r = ((long (*)(long, long))boule_functions[91].address)(a, b); CHECK return r; }
API long rb_assoc_new(long a, long b) { long r = ((long (*)(long, long))boule_functions[92].address)(a, b); CHECK return r; }
API long rb_backref_get(void) { long r = ((long (*)(void))boule_functions[93].address)(); CHECK return r; }
API void rb_backref_set(long a) { ((void (*)(long))boule_functions[94].address)(a); CHECK }
API long rb_big2ll(long a) { long r = ((long (*)(long))boule_functions[95].address)(a); CHECK return r; }
API long rb_big2str(long a, int b) { long r = ((long (*)(long, int))boule_functions[96].address)(a, b); CHECK return r; }
API long rb_big2ull(long a) { long r = ((long (*)(long))boule_functions[97].address)(a); CHECK return r; }
API long rb_big_cmp(long a, long b) { long r = ((long (*)(long, long))boule_functions[98].address)(a, b); CHECK return r; }
API long rb_big_norm(long a) { long r = ((long (*)(long))boule_functions[99].address)(a); CHECK return r; }
API int rb_big_sign(long a) { int r = ((int (*)(long))boule_functions[100].address)(a); CHECK return r; }
API long rb_block_call(long a, long b, int c, long d, long e, long f) { long r = ((long (*)(long, long, int, long, long, long))boule_functions[101].address)(a, b, c, d, e, f); CHECK return r; }
API long rb_block_call_kw(long a, long b, int c, long d, long e, long f, int g) { long r = ((long (*)(long, long, int, long, long, long, int))boule_functions[102].address)(a, b, c, d, e, f, g); CHECK return r; }
API int rb_block_given_p(void) { int r = ((int (*)(void))boule_functions[103].address)(); CHECK return r; }
API long rb_block_lambda(void) { long r = ((long (*)(void))boule_functions[104].address)(); CHECK return r; }
API long rb_block_proc(void) { long r = ((long (*)(void))boule_functions[105].address)(); CHECK return r; }
API long rb_call_super(int a, long b) { long r = ((long (*)(int, long))boule_functions[106].address)(a, b); CHECK return r; }
API long rb_call_super_kw(int a, long b, int c) { long r = ((long (*)(int, long, int))boule_functions[107].address)(a, b, c); CHECK return r; }
API long rb_catch(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[108].address)(a, b, c); CHECK return r; }
API long rb_catch_obj(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[109].address)(a, b, c); CHECK return r; }
API long rb_check_array_type(long a) { long r = ((long (*)(long))boule_functions[110].address)(a); CHECK return r; }
API long rb_check_convert_type(long a, int b, long c, long d) { long r = ((long (*)(long, int, long, long))boule_functions[111].address)(a, b, c, d); CHECK return r; }
API long rb_check_funcall(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[112].address)(a, b, c, d); CHECK return r; }
API long rb_check_hash_type(long a) { long r = ((long (*)(long))boule_functions[113].address)(a); CHECK return r; }
API long rb_check_string_type(long a) { long r = ((long (*)(long))boule_functions[114].address)(a); CHECK return r; }
API void rb_check_type(long a, int b) { ((void (*)(long, int))boule_functions[115].address)(a, b); CHECK }
API long rb_check_typeddata(long a, long b) { long r = ((long (*)(long, long))boule_functions[116].address)(a, b); CHECK return r; }
API long rb_class2name(long a) { long r = ((long (*)(long))boule_functions[117].address)(a); CHECK return r; }
API long rb_class_inherited_p(long a, long b) { long r = ((long (*)(long, long))boule_functions[118].address)(a, b); CHECK return r; }
API long rb_class_name(long a) { long r = ((long (*)(long))boule_functions[119].address)(a); CHECK return r; }
API long rb_class_new(long a) { long r = ((long (*)(long))boule_functions[120].address)(a); CHECK return r; }
API long rb_class_new_instance(int a, long b, long c) { long r = ((long (*)(int, long, long))boule_functions[121].address)(a, b, c); CHECK return r; }
API long rb_class_new_instance_kw(int a, long b, long c, int d) { long r = ((long (*)(int, long, long, int))boule_functions[122].address)(a, b, c, d); CHECK return r; }
API long rb_class_of(long a) { long r = ((long (*)(long))boule_functions[123].address)(a); CHECK return r; }
API long rb_class_path(long a) { long r = ((long (*)(long))boule_functions[124].address)(a); CHECK return r; }
API int rb_const_defined(long a, long b) { int r = ((int (*)(long, long))boule_functions[125].address)(a, b); CHECK return r; }
API int rb_const_defined_at(long a, long b) { int r = ((int (*)(long, long))boule_functions[126].address)(a, b); CHECK return r; }
API long rb_const_get(long a, long b) { long r = ((long (*)(long, long))boule_functions[127].address)(a, b); CHECK return r; }
API long rb_const_get_at(long a, long b) { long r = ((long (*)(long, long))boule_functions[128].address)(a, b); CHECK return r; }
API void rb_const_set(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[129].address)(a, b, c); CHECK }
API long rb_convert_type(long a, int b, long c, long d) { long r = ((long (*)(long, int, long, long))boule_functions[130].address)(a, b, c, d); CHECK return r; }
API void rb_copy_generic_ivar(long a, long b) { ((void (*)(long, long))boule_functions[131].address)(a, b); CHECK }
API long rb_cstr2inum(long a, int b) { long r = ((long (*)(long, int))boule_functions[132].address)(a, b); CHECK return r; }
API double rb_cstr_to_dbl(long a, int b) { double r = ((double (*)(long, int))boule_functions[133].address)(a, b); CHECK return r; }
API long rb_cstr_to_inum(long a, int b, int c) { long r = ((long (*)(long, int, int))boule_functions[134].address)(a, b, c); CHECK return r; }
API long rb_cvar_defined(long a, long b) { long r = ((long (*)(long, long))boule_functions[135].address)(a, b); CHECK return r; }
API long rb_cvar_get(long a, long b) { long r = ((long (*)(long, long))boule_functions[136].address)(a, b); CHECK return r; }
API void rb_cvar_set(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[137].address)(a, b, c); CHECK }
API long rb_data_object_wrap(long a, long b, long c, long d) { long r = ((long (*)(long, long, long, long))boule_functions[138].address)(a, b, c, d); CHECK return r; }
API long rb_data_object_zalloc(long a, long b, long c, long d) { long r = ((long (*)(long, long, long, long))boule_functions[139].address)(a, b, c, d); CHECK return r; }
API long rb_data_typed_object_wrap(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[140].address)(a, b, c); CHECK return r; }
API long rb_data_typed_object_zalloc(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[141].address)(a, b, c); CHECK return r; }
API void rb_define_alias(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[142].address)(a, b, c); CHECK }
API void rb_define_alloc_func(long a, long b) { ((void (*)(long, long))boule_functions[143].address)(a, b); CHECK }
API long rb_define_class(long a, long b) { long r = ((long (*)(long, long))boule_functions[144].address)(a, b); CHECK return r; }
API long rb_define_class_under(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[145].address)(a, b, c); CHECK return r; }
API void rb_define_const(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[146].address)(a, b, c); CHECK }
API long rb_define_module(long a) { long r = ((long (*)(long))boule_functions[147].address)(a); CHECK return r; }
API long rb_define_module_under(long a, long b) { long r = ((long (*)(long, long))boule_functions[148].address)(a, b); CHECK return r; }
API int rb_during_gc(void) { int r = ((int (*)(void))boule_functions[149].address)(); CHECK return r; }
API long rb_enc_associate_index(long a, int b) { long r = ((long (*)(long, int))boule_functions[150].address)(a, b); CHECK return r; }
API int rb_enc_find_index(long a) { int r = ((int (*)(long))boule_functions[151].address)(a); CHECK return r; }
API int rb_enc_get_index(long a) { int r = ((int (*)(long))boule_functions[152].address)(a); CHECK return r; }
API void rb_enc_set_index(long a, int b) { ((void (*)(long, int))boule_functions[153].address)(a, b); CHECK }
API int rb_enc_str_asciionly_p(long a) { int r = ((int (*)(long))boule_functions[154].address)(a); CHECK return r; }
API int rb_enc_str_coderange(long a) { int r = ((int (*)(long))boule_functions[155].address)(a); CHECK return r; }
API long rb_ensure(long a, long b, long c, long d) { long r = ((long (*)(long, long, long, long))boule_functions[156].address)(a, b, c, d); CHECK return r; }
API long rb_enumeratorize(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[157].address)(a, b, c, d); CHECK return r; }
API long rb_enumeratorize_with_size(long a, long b, int c, long d, long e) { long r = ((long (*)(long, long, int, long, long))boule_functions[158].address)(a, b, c, d, e); CHECK return r; }
API long rb_errinfo(void) { long r = ((long (*)(void))boule_functions[159].address)(); CHECK return r; }
API void rb_error_arity(int a, int b, int c) { ((void (*)(int, int, int))boule_functions[160].address)(a, b, c); CHECK }
API void rb_error_frozen_object(long a) { ((void (*)(long))boule_functions[161].address)(a); CHECK }
API long rb_exc_new_str(long a, long b) { long r = ((long (*)(long, long))boule_functions[162].address)(a, b); CHECK return r; }
API void rb_exc_raise(long a) { ((void (*)(long))boule_functions[163].address)(a); CHECK }
API long rb_f_sprintf(int a, long b) { long r = ((long (*)(int, long))boule_functions[164].address)(a, b); CHECK return r; }
API long rb_fiber_current(void) { long r = ((long (*)(void))boule_functions[165].address)(); CHECK return r; }
API int rb_filesystem_encindex(void) { int r = ((int (*)(void))boule_functions[166].address)(); CHECK return r; }
API long rb_float_new(double a) { long r = ((long (*)(double))boule_functions[167].address)(a); CHECK return r; }
API long rb_float_new_in_heap(double a) { long r = ((long (*)(double))boule_functions[168].address)(a); CHECK return r; }
API double rb_float_value(long a) { double r = ((double (*)(long))boule_functions[169].address)(a); CHECK return r; }
API long rb_frame_this_func(void) { long r = ((long (*)(void))boule_functions[170].address)(); CHECK return r; }
API void rb_free_tmp_buffer(long a) { ((void (*)(long))boule_functions[171].address)(a); CHECK }
API long rb_funcall_with_block(long a, long b, int c, long d, long e) { long r = ((long (*)(long, long, int, long, long))boule_functions[172].address)(a, b, c, d, e); CHECK return r; }
API long rb_funcallv(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[173].address)(a, b, c, d); CHECK return r; }
API long rb_funcallv_kw(long a, long b, int c, long d, int e) { long r = ((long (*)(long, long, int, long, int))boule_functions[174].address)(a, b, c, d, e); CHECK return r; }
API long rb_funcallv_public(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[175].address)(a, b, c, d); CHECK return r; }
API void rb_gc_adjust_memory_usage(long a) { ((void (*)(long))boule_functions[176].address)(a); CHECK }
API long rb_gc_location(long a) { long r = ((long (*)(long))boule_functions[177].address)(a); CHECK return r; }
API void rb_gc_mark(long a) { ((void (*)(long))boule_functions[178].address)(a); CHECK }
API void rb_gc_mark_maybe(long a) { ((void (*)(long))boule_functions[179].address)(a); CHECK }
API void rb_gc_mark_movable(long a) { ((void (*)(long))boule_functions[180].address)(a); CHECK }
API void rb_gc_register_address(long a) { ((void (*)(long))boule_functions[181].address)(a); CHECK }
API void rb_gc_register_mark_object(long a) { ((void (*)(long))boule_functions[182].address)(a); CHECK }
API void rb_gc_unregister_address(long a) { ((void (*)(long))boule_functions[183].address)(a); CHECK }
API void rb_gc_writebarrier(long a, long b) { ((void (*)(long, long))boule_functions[184].address)(a, b); CHECK }
API void rb_gc_writebarrier_unprotect(long a) { ((void (*)(long))boule_functions[185].address)(a); CHECK }
API long rb_get_alloc_func(long a) { long r = ((long (*)(long))boule_functions[186].address)(a); CHECK return r; }
API long rb_get_path(long a) { long r = ((long (*)(long))boule_functions[187].address)(a); CHECK return r; }
API void rb_global_variable(long a) { ((void (*)(long))boule_functions[188].address)(a); CHECK }
API long rb_gv_get(long a) { long r = ((long (*)(long))boule_functions[189].address)(a); CHECK return r; }
API long rb_gv_set(long a, long b) { long r = ((long (*)(long, long))boule_functions[190].address)(a, b); CHECK return r; }
API long rb_hash(long a) { long r = ((long (*)(long))boule_functions[191].address)(a); CHECK return r; }
API long rb_hash_aref(long a, long b) { long r = ((long (*)(long, long))boule_functions[192].address)(a, b); CHECK return r; }
API long rb_hash_aset(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[193].address)(a, b, c); CHECK return r; }
API void rb_hash_bulk_insert(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[194].address)(a, b, c); CHECK }
API long rb_hash_clear(long a) { long r = ((long (*)(long))boule_functions[195].address)(a); CHECK return r; }
API long rb_hash_delete(long a, long b) { long r = ((long (*)(long, long))boule_functions[196].address)(a, b); CHECK return r; }
API long rb_hash_dup(long a) { long r = ((long (*)(long))boule_functions[197].address)(a); CHECK return r; }
API void rb_hash_foreach(long a, long b, long c) { ((void (*)(long, long, long))boule_functions[198].address)(a, b, c); CHECK }
API long rb_hash_freeze(long a) { long r = ((long (*)(long))boule_functions[199].address)(a); CHECK return r; }
API long rb_hash_lookup(long a, long b) { long r = ((long (*)(long, long))boule_functions[200].address)(a, b); CHECK return r; }
API long rb_hash_lookup2(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[201].address)(a, b, c); CHECK return r; }
API long rb_hash_new(void) { long r = ((long (*)(void))boule_functions[202].address)(); CHECK return r; }
API long rb_hash_new_capa(long a) { long r = ((long (*)(long))boule_functions[203].address)(a); CHECK return r; }
API long rb_hash_set_ifnone(long a, long b) { long r = ((long (*)(long, long))boule_functions[204].address)(a, b); CHECK return r; }
API long rb_hash_size(long a) { long r = ((long (*)(long))boule_functions[205].address)(a); CHECK return r; }
API long rb_hash_size_num(long a) { long r = ((long (*)(long))boule_functions[206].address)(a); CHECK return r; }
API long rb_id2name(long a) { long r = ((long (*)(long))boule_functions[207].address)(a); CHECK return r; }
API long rb_id2str(long a) { long r = ((long (*)(long))boule_functions[208].address)(a); CHECK return r; }
API long rb_id2sym(long a) { long r = ((long (*)(long))boule_functions[209].address)(a); CHECK return r; }
API void rb_include_module(long a, long b) { ((void (*)(long, long))boule_functions[210].address)(a, b); CHECK }
API long rb_inspect(long a) { long r = ((long (*)(long))boule_functions[211].address)(a); CHECK return r; }
API long rb_int2big(long a) { long r = ((long (*)(long))boule_functions[212].address)(a); CHECK return r; }
API long rb_int2inum(long a) { long r = ((long (*)(long))boule_functions[213].address)(a); CHECK return r; }
API long rb_int_positive_pow(long a, long b) { long r = ((long (*)(long, long))boule_functions[214].address)(a, b); CHECK return r; }
API int rb_integer_pack(long a, long b, long c, long d, long e, int f) { int r = ((int (*)(long, long, long, long, long, int))boule_functions[215].address)(a, b, c, d, e, f); CHECK return r; }
API long rb_integer_unpack(long a, long b, long c, long d, int e) { long r = ((long (*)(long, long, long, long, int))boule_functions[216].address)(a, b, c, d, e); CHECK return r; }
API long rb_intern2(long a, long b) { long r = ((long (*)(long, long))boule_functions[217].address)(a, b); CHECK return r; }
API long rb_io_closed_p(long a) { long r = ((long (*)(long))boule_functions[218].address)(a); CHECK return r; }
API int rb_io_descriptor(long a) { int r = ((int (*)(long))boule_functions[219].address)(a); CHECK return r; }
API long rb_io_flush(long a) { long r = ((long (*)(long))boule_functions[220].address)(a); CHECK return r; }
API long rb_io_print(int a, long b, long c) { long r = ((long (*)(int, long, long))boule_functions[221].address)(a, b, c); CHECK return r; }
API long rb_io_puts(int a, long b, long c) { long r = ((long (*)(int, long, long))boule_functions[222].address)(a, b, c); CHECK return r; }
API long rb_io_timeout(long a) { long r = ((long (*)(long))boule_functions[223].address)(a); CHECK return r; }
API long rb_io_wait(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[224].address)(a, b, c); CHECK return r; }
API long rb_io_write(long a, long b) { long r = ((long (*)(long, long))boule_functions[225].address)(a, b); CHECK return r; }
API void rb_iter_break(void) { ((void (*)(void))boule_functions[226].address)(); CHECK }
API void rb_iter_break_value(long a) { ((void (*)(long))boule_functions[227].address)(a); CHECK }
API long rb_iv_get(long a, long b) { long r = ((long (*)(long, long))boule_functions[228].address)(a, b); CHECK return r; }
API long rb_iv_set(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[229].address)(a, b, c); CHECK return r; }
API long rb_ivar_defined(long a, long b) { long r = ((long (*)(long, long))boule_functions[230].address)(a, b); CHECK return r; }
API long rb_ivar_get(long a, long b) { long r = ((long (*)(long, long))boule_functions[231].address)(a, b); CHECK return r; }
API long rb_ivar_set(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[232].address)(a, b, c); CHECK return r; }
API void rb_jump_tag(int a) { ((void (*)(int))boule_functions[233].address)(a); CHECK }
API int rb_keyword_given_p(void) { int r = ((int (*)(void))boule_functions[234].address)(); CHECK return r; }
API long rb_lastline_get(void) { long r = ((long (*)(void))boule_functions[235].address)(); CHECK return r; }
API void rb_lastline_set(long a) { ((void (*)(long))boule_functions[236].address)(a); CHECK }
API long rb_ll2inum(long a) { long r = ((long (*)(long))boule_functions[237].address)(a); CHECK return r; }
API int rb_locale_encindex(void) { int r = ((int (*)(void))boule_functions[238].address)(); CHECK return r; }
API long rb_marshal_dump(long a, long b) { long r = ((long (*)(long, long))boule_functions[239].address)(a, b); CHECK return r; }
API long rb_marshal_load(long a) { long r = ((long (*)(long))boule_functions[240].address)(a); CHECK return r; }
API void rb_match_busy(long a) { ((void (*)(long))boule_functions[241].address)(a); CHECK }
API long rb_memhash(long a, long b) { long r = ((long (*)(long, long))boule_functions[242].address)(a, b); CHECK return r; }
API int rb_method_boundp(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[243].address)(a, b, c); CHECK return r; }
API long rb_mod_ancestors(long a) { long r = ((long (*)(long))boule_functions[244].address)(a); CHECK return r; }
API long rb_mod_name(long a) { long r = ((long (*)(long))boule_functions[245].address)(a); CHECK return r; }
API long rb_module_new(void) { long r = ((long (*)(void))boule_functions[246].address)(); CHECK return r; }
API double rb_num2dbl(long a) { double r = ((double (*)(long))boule_functions[247].address)(a); CHECK return r; }
API long rb_num2int(long a) { long r = ((long (*)(long))boule_functions[248].address)(a); CHECK return r; }
API long rb_num2ll(long a) { long r = ((long (*)(long))boule_functions[249].address)(a); CHECK return r; }
API long rb_num2long(long a) { long r = ((long (*)(long))boule_functions[250].address)(a); CHECK return r; }
API long rb_num2uint(long a) { long r = ((long (*)(long))boule_functions[251].address)(a); CHECK return r; }
API long rb_num2ull(long a) { long r = ((long (*)(long))boule_functions[252].address)(a); CHECK return r; }
API long rb_num2ulong(long a) { long r = ((long (*)(long))boule_functions[253].address)(a); CHECK return r; }
API long rb_obj_alloc(long a) { long r = ((long (*)(long))boule_functions[254].address)(a); CHECK return r; }
API long rb_obj_as_string(long a) { long r = ((long (*)(long))boule_functions[255].address)(a); CHECK return r; }
API void rb_obj_call_init(long a, int b, long c) { ((void (*)(long, int, long))boule_functions[256].address)(a, b, c); CHECK }
API void rb_obj_call_init_kw(long a, int b, long c, int d) { ((void (*)(long, int, long, int))boule_functions[257].address)(a, b, c, d); CHECK }
API long rb_obj_class(long a) { long r = ((long (*)(long))boule_functions[258].address)(a); CHECK return r; }
API long rb_obj_classname(long a) { long r = ((long (*)(long))boule_functions[259].address)(a); CHECK return r; }
API long rb_obj_clone(long a) { long r = ((long (*)(long))boule_functions[260].address)(a); CHECK return r; }
API long rb_obj_dup(long a) { long r = ((long (*)(long))boule_functions[261].address)(a); CHECK return r; }
API long rb_obj_freeze(long a) { long r = ((long (*)(long))boule_functions[262].address)(a); CHECK return r; }
API void rb_obj_freeze_inline(long a) { ((void (*)(long))boule_functions[263].address)(a); CHECK }
API long rb_obj_frozen_p(long a) { long r = ((long (*)(long))boule_functions[264].address)(a); CHECK return r; }
API long rb_obj_hide(long a) { long r = ((long (*)(long))boule_functions[265].address)(a); CHECK return r; }
API long rb_obj_instance_variables(long a) { long r = ((long (*)(long))boule_functions[266].address)(a); CHECK return r; }
API long rb_obj_is_instance_of(long a, long b) { long r = ((long (*)(long, long))boule_functions[267].address)(a, b); CHECK return r; }
API long rb_obj_is_kind_of(long a, long b) { long r = ((long (*)(long, long))boule_functions[268].address)(a, b); CHECK return r; }
API long rb_obj_is_proc(long a) { long r = ((long (*)(long))boule_functions[269].address)(a); CHECK return r; }
API long rb_obj_method(long a, long b) { long r = ((long (*)(long, long))boule_functions[270].address)(a, b); CHECK return r; }
API int rb_obj_method_arity(long a, long b) { int r = ((int (*)(long, long))boule_functions[271].address)(a, b); CHECK return r; }
API int rb_obj_respond_to(long a, long b, int c) { int r = ((int (*)(long, long, int))boule_functions[272].address)(a, b, c); CHECK return r; }
API void rb_out_of_int(long a) { ((void (*)(long))boule_functions[273].address)(a); CHECK }
API long rb_path2class(long a) { long r = ((long (*)(long))boule_functions[274].address)(a); CHECK return r; }
API long rb_path_to_class(long a) { long r = ((long (*)(long))boule_functions[275].address)(a); CHECK return r; }
API void rb_prepend_module(long a, long b) { ((void (*)(long, long))boule_functions[276].address)(a, b); CHECK }
API long rb_proc_call(long a, long b) { long r = ((long (*)(long, long))boule_functions[277].address)(a, b); CHECK return r; }
API long rb_proc_call_with_block(long a, int b, long c, long d) { long r = ((long (*)(long, int, long, long))boule_functions[278].address)(a, b, c, d); CHECK return r; }
API long rb_proc_new(long a, long b) { long r = ((long (*)(long, long))boule_functions[279].address)(a, b); CHECK return r; }
API long rb_protect(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[280].address)(a, b, c); CHECK return r; }
API int rb_range_values(long a, long b, long c, long d) { int r = ((int (*)(long, long, long, long))boule_functions[281].address)(a, b, c, d); CHECK return r; }
API long rb_rational_den(long a) { long r = ((long (*)(long))boule_functions[282].address)(a); CHECK return r; }
API long rb_rational_new(long a, long b) { long r = ((long (*)(long, long))boule_functions[283].address)(a, b); CHECK return r; }
API long rb_rational_num(long a) { long r = ((long (*)(long))boule_functions[284].address)(a); CHECK return r; }
API long rb_reg_new_str(long a, int b) { long r = ((long (*)(long, int))boule_functions[285].address)(a, b); CHECK return r; }
API long rb_reg_nth_match(int a, long b) { long r = ((long (*)(int, long))boule_functions[286].address)(a, b); CHECK return r; }
API long rb_require(long a) { long r = ((long (*)(long))boule_functions[287].address)(a); CHECK return r; }
API int rb_respond_to(long a, long b) { int r = ((int (*)(long, long))boule_functions[288].address)(a, b); CHECK return r; }
API void rb_set_errinfo(long a) { ((void (*)(long))boule_functions[289].address)(a); CHECK }
API long rb_singleton_class(long a) { long r = ((long (*)(long))boule_functions[290].address)(a); CHECK return r; }
API long rb_str2inum(long a, int b) { long r = ((long (*)(long, int))boule_functions[291].address)(a, b); CHECK return r; }
API long rb_str_append(long a, long b) { long r = ((long (*)(long, long))boule_functions[292].address)(a, b); CHECK return r; }
API long rb_str_buf_append(long a, long b) { long r = ((long (*)(long, long))boule_functions[293].address)(a, b); CHECK return r; }
API long rb_str_buf_new(long a) { long r = ((long (*)(long))boule_functions[294].address)(a); CHECK return r; }
API long rb_str_capacity(long a) { long r = ((long (*)(long))boule_functions[295].address)(a); CHECK return r; }
API long rb_str_cat(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[296].address)(a, b, c); CHECK return r; }
API long rb_str_concat(long a, long b) { long r = ((long (*)(long, long))boule_functions[297].address)(a, b); CHECK return r; }
API long rb_str_drop_bytes(long a, long b) { long r = ((long (*)(long, long))boule_functions[298].address)(a, b); CHECK return r; }
API long rb_str_dup(long a) { long r = ((long (*)(long))boule_functions[299].address)(a); CHECK return r; }
API long rb_str_encode(long a, long b, int c, long d) { long r = ((long (*)(long, long, int, long))boule_functions[300].address)(a, b, c, d); CHECK return r; }
API long rb_str_encode_ospath(long a) { long r = ((long (*)(long))boule_functions[301].address)(a); CHECK return r; }
API long rb_str_equal(long a, long b) { long r = ((long (*)(long, long))boule_functions[302].address)(a, b); CHECK return r; }
API long rb_str_format(int a, long b, long c) { long r = ((long (*)(int, long, long))boule_functions[303].address)(a, b, c); CHECK return r; }
API long rb_str_freeze(long a) { long r = ((long (*)(long))boule_functions[304].address)(a); CHECK return r; }
API long rb_str_inspect(long a) { long r = ((long (*)(long))boule_functions[305].address)(a); CHECK return r; }
API long rb_str_intern(long a) { long r = ((long (*)(long))boule_functions[306].address)(a); CHECK return r; }
API long rb_str_locktmp(long a) { long r = ((long (*)(long))boule_functions[307].address)(a); CHECK return r; }
API void rb_str_modify(long a) { ((void (*)(long))boule_functions[308].address)(a); CHECK }
API void rb_str_modify_expand(long a, long b) { ((void (*)(long, long))boule_functions[309].address)(a, b); CHECK }
API long rb_str_new(long a, long b) { long r = ((long (*)(long, long))boule_functions[310].address)(a, b); CHECK return r; }
API long rb_str_new_frozen(long a) { long r = ((long (*)(long))boule_functions[311].address)(a); CHECK return r; }
API long rb_str_new_shared(long a) { long r = ((long (*)(long))boule_functions[312].address)(a); CHECK return r; }
API long rb_str_new_with_class(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[313].address)(a, b, c); CHECK return r; }
API long rb_str_plus(long a, long b) { long r = ((long (*)(long, long))boule_functions[314].address)(a, b); CHECK return r; }
API long rb_str_replace(long a, long b) { long r = ((long (*)(long, long))boule_functions[315].address)(a, b); CHECK return r; }
API long rb_str_resize(long a, long b) { long r = ((long (*)(long, long))boule_functions[316].address)(a, b); CHECK return r; }
API long rb_str_resurrect(long a) { long r = ((long (*)(long))boule_functions[317].address)(a); CHECK return r; }
API void rb_str_set_len(long a, long b) { ((void (*)(long, long))boule_functions[318].address)(a, b); CHECK }
API long rb_str_split(long a, long b) { long r = ((long (*)(long, long))boule_functions[319].address)(a, b); CHECK return r; }
API long rb_str_subseq(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[320].address)(a, b, c); CHECK return r; }
API long rb_str_substr(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[321].address)(a, b, c); CHECK return r; }
API long rb_str_tmp_new(long a) { long r = ((long (*)(long))boule_functions[322].address)(a); CHECK return r; }
API double rb_str_to_dbl(long a, int b) { double r = ((double (*)(long, int))boule_functions[323].address)(a, b); CHECK return r; }
API long rb_str_to_interned_str(long a) { long r = ((long (*)(long))boule_functions[324].address)(a); CHECK return r; }
API long rb_str_to_inum(long a, int b, int c) { long r = ((long (*)(long, int, int))boule_functions[325].address)(a, b, c); CHECK return r; }
API long rb_str_unlocktmp(long a) { long r = ((long (*)(long))boule_functions[326].address)(a); CHECK return r; }
API long rb_string_value(long a) { long r = ((long (*)(long))boule_functions[327].address)(a); CHECK return r; }
API long rb_string_value_ptr(long a) { long r = ((long (*)(long))boule_functions[328].address)(a); CHECK return r; }
API long rb_struct_alloc(long a, long b) { long r = ((long (*)(long, long))boule_functions[329].address)(a, b); CHECK return r; }
API long rb_struct_aref(long a, long b) { long r = ((long (*)(long, long))boule_functions[330].address)(a, b); CHECK return r; }
API long rb_struct_aset(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[331].address)(a, b, c); CHECK return r; }
API long rb_struct_getmember(long a, long b) { long r = ((long (*)(long, long))boule_functions[332].address)(a, b); CHECK return r; }
API long rb_struct_members(long a) { long r = ((long (*)(long))boule_functions[333].address)(a); CHECK return r; }
API long rb_struct_size(long a) { long r = ((long (*)(long))boule_functions[334].address)(a); CHECK return r; }
API long rb_sym2id(long a) { long r = ((long (*)(long))boule_functions[335].address)(a); CHECK return r; }
API long rb_sym2str(long a) { long r = ((long (*)(long))boule_functions[336].address)(a); CHECK return r; }
API long rb_sym_to_s(long a) { long r = ((long (*)(long))boule_functions[337].address)(a); CHECK return r; }
API long rb_syserr_new_str(int a, long b) { long r = ((long (*)(int, long))boule_functions[338].address)(a, b); CHECK return r; }
API void rb_thread_check_ints(void) { ((void (*)(void))boule_functions[339].address)(); CHECK }
API long rb_thread_current(void) { long r = ((long (*)(void))boule_functions[340].address)(); CHECK return r; }
API long rb_thread_local_aref(long a, long b) { long r = ((long (*)(long, long))boule_functions[341].address)(a, b); CHECK return r; }
API long rb_thread_local_aset(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[342].address)(a, b, c); CHECK return r; }
API void rb_throw(long a, long b) { ((void (*)(long, long))boule_functions[343].address)(a, b); CHECK }
API void rb_throw_obj(long a, long b) { ((void (*)(long, long))boule_functions[344].address)(a, b); CHECK }
API int rb_to_encoding_index(long a) { int r = ((int (*)(long))boule_functions[345].address)(a); CHECK return r; }
API long rb_to_id(long a) { long r = ((long (*)(long))boule_functions[346].address)(a); CHECK return r; }
API long rb_to_int(long a) { long r = ((long (*)(long))boule_functions[347].address)(a); CHECK return r; }
API long rb_to_symbol(long a) { long r = ((long (*)(long))boule_functions[348].address)(a); CHECK return r; }
API int rb_typeddata_inherited_p(long a, long b) { int r = ((int (*)(long, long))boule_functions[349].address)(a, b); CHECK return r; }
API int rb_typeddata_is_kind_of(long a, long b) { int r = ((int (*)(long, long))boule_functions[350].address)(a, b); CHECK return r; }
API long rb_uint2big(long a) { long r = ((long (*)(long))boule_functions[351].address)(a); CHECK return r; }
API long rb_uint2inum(long a) { long r = ((long (*)(long))boule_functions[352].address)(a); CHECK return r; }
API long rb_ull2inum(long a) { long r = ((long (*)(long))boule_functions[353].address)(a); CHECK return r; }
API void rb_undef(long a, long b) { ((void (*)(long, long))boule_functions[354].address)(a, b); CHECK }
API void rb_undef_alloc_func(long a) { ((void (*)(long))boule_functions[355].address)(a); CHECK }
API void rb_undef_method(long a, long b) { ((void (*)(long, long))boule_functions[356].address)(a, b); CHECK }
API void rb_unexpected_type(long a, int b) { ((void (*)(long, int))boule_functions[357].address)(a, b); CHECK }
API long rb_yield(long a) { long r = ((long (*)(long))boule_functions[358].address)(a); CHECK return r; }
API long rb_yield_splat(long a) { long r = ((long (*)(long))boule_functions[359].address)(a); CHECK return r; }
API long rb_yield_values2(int a, long b) { long r = ((long (*)(int, long))boule_functions[360].address)(a, b); CHECK return r; }
API long rb_yield_values_kw(int a, long b, int c) { long r = ((long (*)(int, long, int))boule_functions[361].address)(a, b, c); CHECK return r; }
API void ruby_malloc_size_overflow(long a, long b) { ((void (*)(long, long))boule_functions[362].address)(a, b); CHECK }
API int ruby_native_thread_p(void) { int r = ((int (*)(void))boule_functions[363].address)(); CHECK return r; }
API int ruby_stack_check(void) { int r = ((int (*)(void))boule_functions[364].address)(); CHECK return r; }
API long ruby_strdup(long a) { long r = ((long (*)(long))boule_functions[365].address)(a); CHECK return r; }
API int ruby_thread_has_gvl_p(void) { int r = ((int (*)(void))boule_functions[366].address)(); CHECK return r; }
API void ruby_vm_at_exit(long a) { ((void (*)(long))boule_functions[367].address)(a); CHECK }
API long ruby_xcalloc(long a, long b) { long r = ((long (*)(long, long))boule_functions[368].address)(a, b); CHECK return r; }
API void ruby_xfree(long a) { ((void (*)(long))boule_functions[369].address)(a); CHECK }
API long ruby_xmalloc(long a) { long r = ((long (*)(long))boule_functions[370].address)(a); CHECK return r; }
API long ruby_xmalloc2(long a, long b) { long r = ((long (*)(long, long))boule_functions[371].address)(a, b); CHECK return r; }
API long ruby_xrealloc(long a, long b) { long r = ((long (*)(long, long))boule_functions[372].address)(a, b); CHECK return r; }
API long ruby_xrealloc2(long a, long b, long c) { long r = ((long (*)(long, long, long))boule_functions[373].address)(a, b, c); CHECK return r; }
