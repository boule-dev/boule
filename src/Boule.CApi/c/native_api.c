/* Made by tools/generate-native-api.py. Only for extensions that are machine code: the functions that are in C#. */
#include "native.h"
#ifdef _WIN32 /* where the linker takes the first of several functions, and `long` is too short for a VALUE */
#define API
#define rb_num2long boule_rb_num2long
#define rb_num2ulong boule_rb_num2ulong
typedef long long word;
#else
#define API __attribute__((weak, visibility("hidden")))
typedef long word;
#endif

struct boule_function boule_functions[] = {
  {"boule_add_jobs"},
  {"boule_alias_variable"},
  {"boule_allocate"},
  {"boule_ary_len"},
  {"boule_ary_ptr"},
  {"boule_buffer_bytes"},
  {"boule_buffer_lock"},
  {"boule_buffer_locked_error"},
  {"boule_buffer_new"},
  {"boule_bug"},
  {"boule_call"},
  {"boule_category_warn"},
  {"boule_check_file"},
  {"boule_class_initialize_copy"},
  {"boule_closed_elsewhere"},
  {"boule_constant"},
  {"boule_default_encoding"},
  {"boule_define"},
  {"boule_define_variable"},
  {"boule_econv_convert"},
  {"boule_econv_decorate"},
  {"boule_econv_error"},
  {"boule_econv_insert"},
  {"boule_econv_insert_encoding"},
  {"boule_econv_leave_newlines"},
  {"boule_econv_open"},
  {"boule_econv_put_back"},
  {"boule_econv_unknown"},
  {"boule_enc_add"},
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
  {"boule_enumerator"},
  {"boule_fatal"},
  {"boule_follow"},
  {"boule_frame_class"},
  {"boule_get_allocator"},
  {"boule_global"},
  {"boule_id_kind"},
  {"boule_io_made"},
  {"boule_io_memory"},
  {"boule_io_path"},
  {"boule_io_settle"},
  {"boule_io_state"},
  {"boule_io_unread"},
  {"boule_io_writer"},
  {"boule_known_symbol"},
  {"boule_leave"},
  {"boule_memory"},
  {"boule_open_mode"},
  {"boule_own_stack"},
  {"boule_profile_frame"},
  {"boule_regexp_groups"},
  {"boule_regexp_match"},
  {"boule_regexp_prepare"},
  {"boule_regexp_warning"},
  {"boule_rescue"},
  {"boule_return"},
  {"boule_same_type"},
  {"boule_scheduler"},
  {"boule_scheduler_used"},
  {"boule_scheduler_uses"},
  {"boule_search"},
  {"boule_select"},
  {"boule_shared"},
  {"boule_sleep"},
  {"boule_socket_forget"},
  {"boule_socket_number"},
  {"boule_socket_of"},
  {"boule_stat_new"},
  {"boule_str_add"},
  {"boule_str_changed"},
  {"boule_str_convert"},
  {"boule_str_len"},
  {"boule_str_ptr"},
  {"boule_str_terminate"},
  {"boule_struct_define"},
  {"boule_struct_define_bare"},
  {"boule_struct_members"},
  {"boule_time"},
  {"boule_trace_arguments"},
  {"boule_trace_event"},
  {"boule_trace_value"},
  {"boule_wait_begin"},
  {"boule_wait_end"},
  {"boule_wait_for_file"},
  {"boule_wake_signal"},
  {"boule_want_jobs"},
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
  {"rb_current_receiver"},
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
  {"rb_econv_prepare_options"},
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
  {"rb_ext_resolve_symbol"},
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
  {"rb_gc_copy_finalizer"},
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
  {"rb_internal_thread_specific_get"},
  {"rb_internal_thread_specific_key_create"},
  {"rb_internal_thread_specific_set"},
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
  {"rb_last_status_set"},
  {"rb_lastline_get"},
  {"rb_lastline_set"},
  {"rb_ll2inum"},
  {"rb_locale_encindex"},
  {"rb_marshal_define_compat"},
  {"rb_marshal_dump"},
  {"rb_marshal_load"},
  {"rb_match_busy"},
  {"rb_memhash"},
  {"rb_method_basic_definition_p"},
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
  {"rb_profile_frames"},
  {"rb_profile_thread_frames"},
  {"rb_protect"},
  {"rb_range_values"},
  {"rb_rational_den"},
  {"rb_rational_new"},
  {"rb_rational_num"},
  {"rb_refinement_new"},
  {"rb_reg_new_str"},
  {"rb_reg_nth_match"},
  {"rb_require"},
  {"rb_respond_to"},
  {"rb_set_class_path_string"},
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

int boule_add_jobs(word a) { int r = ((int (*)(word))boule_functions[0].address)(a); CHECK return r; }
void boule_alias_variable(word a, word b) { ((void (*)(word, word))boule_functions[1].address)(a, b); CHECK }
word boule_allocate(word a) { word r = ((word (*)(word))boule_functions[2].address)(a); CHECK return r; }
long boule_ary_len(word a) { word r = ((word (*)(word))boule_functions[3].address)(a); CHECK return r; }
word boule_ary_ptr(word a) { word r = ((word (*)(word))boule_functions[4].address)(a); CHECK return r; }
int boule_buffer_bytes(word a, int b, word c, word d) { int r = ((int (*)(word, int, word, word))boule_functions[5].address)(a, b, c, d); CHECK return r; }
int boule_buffer_lock(word a, int b) { int r = ((int (*)(word, int))boule_functions[6].address)(a, b); CHECK return r; }
word boule_buffer_locked_error(void) { word r = ((word (*)(void))boule_functions[7].address)(); CHECK return r; }
word boule_buffer_new(word a, word b, int c) { word r = ((word (*)(word, word, int))boule_functions[8].address)(a, b, c); CHECK return r; }
void boule_bug(word a) { ((void (*)(word))boule_functions[9].address)(a); CHECK }
word boule_call(word a, word b, int c, word d, word e, int f, int g) { word r = ((word (*)(word, word, int, word, word, int, int))boule_functions[10].address)(a, b, c, d, e, f, g); CHECK return r; }
void boule_category_warn(word a, int b, int c) { ((void (*)(word, int, int))boule_functions[11].address)(a, b, c); CHECK }
void boule_check_file(word a, int b, int c) { ((void (*)(word, int, int))boule_functions[12].address)(a, b, c); CHECK }
void boule_class_initialize_copy(word a, word b) { ((void (*)(word, word))boule_functions[13].address)(a, b); CHECK }
void boule_closed_elsewhere(void) { ((void (*)(void))boule_functions[14].address)(); CHECK }
word boule_constant(word a) { word r = ((word (*)(word))boule_functions[15].address)(a); CHECK return r; }
int boule_default_encoding(int a) { int r = ((int (*)(int))boule_functions[16].address)(a); CHECK return r; }
void boule_define(word a, word b, word c, int d, int e) { ((void (*)(word, word, word, int, int))boule_functions[17].address)(a, b, c, d, e); CHECK }
void boule_define_variable(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[18].address)(a, b, c); CHECK }
int boule_econv_convert(word a, word b, word c, word d, int e) { int r = ((int (*)(word, word, word, word, int))boule_functions[19].address)(a, b, c, d, e); CHECK return r; }
int boule_econv_decorate(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[20].address)(a, b, c); CHECK return r; }
word boule_econv_error(word a) { word r = ((word (*)(word))boule_functions[21].address)(a); CHECK return r; }
int boule_econv_insert(word a, word b, word c, word d, int e) { int r = ((int (*)(word, word, word, word, int))boule_functions[22].address)(a, b, c, d, e); CHECK return r; }
word boule_econv_insert_encoding(word a) { word r = ((word (*)(word))boule_functions[23].address)(a); CHECK return r; }
void boule_econv_leave_newlines(word a) { ((void (*)(word))boule_functions[24].address)(a); CHECK }
word boule_econv_open(word a, word b, int c) { word r = ((word (*)(word, word, int))boule_functions[25].address)(a, b, c); CHECK return r; }
int boule_econv_put_back(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[26].address)(a, b, c); CHECK return r; }
word boule_econv_unknown(word a, word b, int c) { word r = ((word (*)(word, word, int))boule_functions[27].address)(a, b, c); CHECK return r; }
int boule_enc_add(word a, word b) { int r = ((int (*)(word, word))boule_functions[28].address)(a, b); CHECK return r; }
word boule_enc_character(int a, int b) { word r = ((word (*)(int, int))boule_functions[29].address)(a, b); CHECK return r; }
int boule_enc_code(word a, long b, int c) { int r = ((int (*)(word, word, int))boule_functions[30].address)(a, b, c); CHECK return r; }
int boule_enc_compatible(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[31].address)(a, b, c); CHECK return r; }
int boule_enc_ctype(int a, int b, int c) { int r = ((int (*)(int, int, int))boule_functions[32].address)(a, b, c); CHECK return r; }
int boule_enc_dummy(int a) { int r = ((int (*)(int))boule_functions[33].address)(a); CHECK return r; }
int boule_enc_fold(word a, long b, word c, int d) { int r = ((int (*)(word, word, word, int))boule_functions[34].address)(a, b, c, d); CHECK return r; }
int boule_enc_length(word a, long b, int c) { int r = ((int (*)(word, word, int))boule_functions[35].address)(a, b, c); CHECK return r; }
int boule_enc_lengths(int a) { int r = ((int (*)(int))boule_functions[36].address)(a); CHECK return r; }
word boule_enc_name(int a) { word r = ((word (*)(int))boule_functions[37].address)(a); CHECK return r; }
int boule_enc_put(int a, word b, int c) { int r = ((int (*)(int, word, int))boule_functions[38].address)(a, b, c); CHECK return r; }
word boule_enc_start(word a, word b, word c, int d) { word r = ((word (*)(word, word, word, int))boule_functions[39].address)(a, b, c, d); CHECK return r; }
long boule_enc_strlen(word a, long b, int c) { word r = ((word (*)(word, word, int))boule_functions[40].address)(a, b, c); CHECK return r; }
word boule_encoding(int a) { word r = ((word (*)(int))boule_functions[41].address)(a); CHECK return r; }
word boule_enumerator(word a, word b, int c, word d, word e, int f) { word r = ((word (*)(word, word, int, word, word, int))boule_functions[42].address)(a, b, c, d, e, f); CHECK return r; }
void boule_fatal(word a) { ((void (*)(word))boule_functions[43].address)(a); CHECK }
void boule_follow(word a, word b) { ((void (*)(word, word))boule_functions[44].address)(a, b); CHECK }
word boule_frame_class(void) { word r = ((word (*)(void))boule_functions[45].address)(); CHECK return r; }
word boule_get_allocator(word a) { word r = ((word (*)(word))boule_functions[46].address)(a); CHECK return r; }
word boule_global(int a) { word r = ((word (*)(int))boule_functions[47].address)(a); CHECK return r; }
int boule_id_kind(word a) { int r = ((int (*)(word))boule_functions[48].address)(a); CHECK return r; }
void boule_io_made(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[49].address)(a, b, c); CHECK }
word boule_io_memory(word a, long b, word c, word d) { word r = ((word (*)(word, word, word, word))boule_functions[50].address)(a, b, c, d); CHECK return r; }
word boule_io_path(word a, int b) { word r = ((word (*)(word, int))boule_functions[51].address)(a, b); CHECK return r; }
void boule_io_settle(word a) { ((void (*)(word))boule_functions[52].address)(a); CHECK }
void boule_io_state(word a, word b) { ((void (*)(word, word))boule_functions[53].address)(a, b); CHECK }
int boule_io_unread(word a) { int r = ((int (*)(word))boule_functions[54].address)(a); CHECK return r; }
word boule_io_writer(word a) { word r = ((word (*)(word))boule_functions[55].address)(a); CHECK return r; }
word boule_known_symbol(word a) { word r = ((word (*)(word))boule_functions[56].address)(a); CHECK return r; }
void boule_leave(void) { ((void (*)(void))boule_functions[57].address)(); CHECK }
word boule_memory(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[58].address)(a, b, c); CHECK return r; }
word boule_open_mode(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[59].address)(a, b, c); CHECK return r; }
void boule_own_stack(word a) { ((void (*)(word))boule_functions[60].address)(a); CHECK }
word boule_profile_frame(word a, int b) { word r = ((word (*)(word, int))boule_functions[61].address)(a, b); CHECK return r; }
int boule_regexp_groups(word a) { int r = ((int (*)(word))boule_functions[62].address)(a); CHECK return r; }
word boule_regexp_match(word a, word b, word c, word d, word e, int f, int g, word h) { word r = ((word (*)(word, word, word, word, word, int, int, word))boule_functions[63].address)(a, b, c, d, e, f, g, h); CHECK return r; }
int boule_regexp_prepare(word a, word b) { int r = ((int (*)(word, word))boule_functions[64].address)(a, b); CHECK return r; }
word boule_regexp_warning(word a, int b, word c) { word r = ((word (*)(word, int, word))boule_functions[65].address)(a, b, c); CHECK return r; }
word boule_rescue(word a, word b, word c, word d, int e, word f) { word r = ((word (*)(word, word, word, word, int, word))boule_functions[66].address)(a, b, c, d, e, f); CHECK return r; }
void boule_return(void) { ((void (*)(void))boule_functions[67].address)(); CHECK }
int boule_same_type(word a, word b) { int r = ((int (*)(word, word))boule_functions[68].address)(a, b); CHECK return r; }
word boule_scheduler(word a) { word r = ((word (*)(word))boule_functions[69].address)(a); CHECK return r; }
int boule_scheduler_used(void) { int r = ((int (*)(void))boule_functions[70].address)(); CHECK return r; }
void boule_scheduler_uses(word a, word b) { ((void (*)(word, word))boule_functions[71].address)(a, b); CHECK }
word boule_search(word a, word b, long c, int d) { word r = ((word (*)(word, word, word, int))boule_functions[72].address)(a, b, c, d); CHECK return r; }
int boule_select(int a, word b, word c, word d, double e) { int r = ((int (*)(int, word, word, word, double))boule_functions[73].address)(a, b, c, d, e); CHECK return r; }
word boule_shared(void) { word r = ((word (*)(void))boule_functions[74].address)(); CHECK return r; }
void boule_sleep(double a) { ((void (*)(double))boule_functions[75].address)(a); CHECK }
int boule_socket_forget(int a) { int r = ((int (*)(int))boule_functions[76].address)(a); CHECK return r; }
int boule_socket_number(word a) { int r = ((int (*)(word))boule_functions[77].address)(a); CHECK return r; }
word boule_socket_of(int a) { word r = ((word (*)(int))boule_functions[78].address)(a); CHECK return r; }
word boule_stat_new(word a) { word r = ((word (*)(word))boule_functions[79].address)(a); CHECK return r; }
void boule_str_add(word a, word b, long c, long d) { ((void (*)(word, word, word, word))boule_functions[80].address)(a, b, c, d); CHECK }
void boule_str_changed(word a) { ((void (*)(word))boule_functions[81].address)(a); CHECK }
word boule_str_convert(word a, int b, int c) { word r = ((word (*)(word, int, int))boule_functions[82].address)(a, b, c); CHECK return r; }
long boule_str_len(word a) { word r = ((word (*)(word))boule_functions[83].address)(a); CHECK return r; }
word boule_str_ptr(word a) { word r = ((word (*)(word))boule_functions[84].address)(a); CHECK return r; }
void boule_str_terminate(word a) { ((void (*)(word))boule_functions[85].address)(a); CHECK }
word boule_struct_define(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[86].address)(a, b, c, d); CHECK return r; }
word boule_struct_define_bare(word a, word b, word c, int d, word e) { word r = ((word (*)(word, word, word, int, word))boule_functions[87].address)(a, b, c, d, e); CHECK return r; }
int boule_struct_members(word a) { int r = ((int (*)(word))boule_functions[88].address)(a); CHECK return r; }
word boule_time(word a, word b) { word r = ((word (*)(word, word))boule_functions[89].address)(a, b); CHECK return r; }
void boule_trace_arguments(word a) { ((void (*)(word))boule_functions[90].address)(a); CHECK }
int boule_trace_event(void) { int r = ((int (*)(void))boule_functions[91].address)(); CHECK return r; }
word boule_trace_value(int a) { word r = ((word (*)(int))boule_functions[92].address)(a); CHECK return r; }
int boule_wait_begin(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[93].address)(a, b, c); CHECK return r; }
void boule_wait_end(int a) { ((void (*)(int))boule_functions[94].address)(a); CHECK }
word boule_wait_for_file(int a, int b, double c) { word r = ((word (*)(int, int, double))boule_functions[95].address)(a, b, c); CHECK return r; }
int boule_wake_signal(void) { int r = ((int (*)(void))boule_functions[96].address)(); CHECK return r; }
void boule_want_jobs(int a, word b) { ((void (*)(int, word))boule_functions[97].address)(a, b); CHECK }
void boule_warn(word a, int b) { ((void (*)(word, int))boule_functions[98].address)(a, b); CHECK }
void boule_write_bytes(word a, word b, long c) { ((void (*)(word, word, word))boule_functions[99].address)(a, b, c); CHECK }
API word rb_Array(word a) { word r = ((word (*)(word))boule_functions[100].address)(a); CHECK return r; }
API word rb_Float(word a) { word r = ((word (*)(word))boule_functions[101].address)(a); CHECK return r; }
API word rb_Hash(word a) { word r = ((word (*)(word))boule_functions[102].address)(a); CHECK return r; }
API word rb_Integer(word a) { word r = ((word (*)(word))boule_functions[103].address)(a); CHECK return r; }
API word rb_Rational(word a, word b) { word r = ((word (*)(word, word))boule_functions[104].address)(a, b); CHECK return r; }
API word rb_String(word a) { word r = ((word (*)(word))boule_functions[105].address)(a); CHECK return r; }
API int rb_absint_singlebit_p(word a) { int r = ((int (*)(word))boule_functions[106].address)(a); CHECK return r; }
API word rb_absint_size(word a, word b) { word r = ((word (*)(word, word))boule_functions[107].address)(a, b); CHECK return r; }
API word rb_alloc_tmp_buffer(word a, long b) { word r = ((word (*)(word, word))boule_functions[108].address)(a, b); CHECK return r; }
API word rb_alloc_tmp_buffer_with_count(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[109].address)(a, b, c); CHECK return r; }
API word rb_any_to_s(word a) { word r = ((word (*)(word))boule_functions[110].address)(a); CHECK return r; }
API word rb_apply(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[111].address)(a, b, c); CHECK return r; }
API word rb_ary_cat(word a, word b, long c) { word r = ((word (*)(word, word, word))boule_functions[112].address)(a, b, c); CHECK return r; }
API word rb_ary_clear(word a) { word r = ((word (*)(word))boule_functions[113].address)(a); CHECK return r; }
API word rb_ary_concat(word a, word b) { word r = ((word (*)(word, word))boule_functions[114].address)(a, b); CHECK return r; }
API word rb_ary_delete_at(word a, long b) { word r = ((word (*)(word, word))boule_functions[115].address)(a, b); CHECK return r; }
API word rb_ary_dup(word a) { word r = ((word (*)(word))boule_functions[116].address)(a); CHECK return r; }
API word rb_ary_entry(word a, long b) { word r = ((word (*)(word, word))boule_functions[117].address)(a, b); CHECK return r; }
API word rb_ary_includes(word a, word b) { word r = ((word (*)(word, word))boule_functions[118].address)(a, b); CHECK return r; }
API word rb_ary_join(word a, word b) { word r = ((word (*)(word, word))boule_functions[119].address)(a, b); CHECK return r; }
API word rb_ary_new_capa(long a) { word r = ((word (*)(word))boule_functions[120].address)(a); CHECK return r; }
API word rb_ary_new_from_values(long a, word b) { word r = ((word (*)(word, word))boule_functions[121].address)(a, b); CHECK return r; }
API word rb_ary_pop(word a) { word r = ((word (*)(word))boule_functions[122].address)(a); CHECK return r; }
API word rb_ary_push(word a, word b) { word r = ((word (*)(word, word))boule_functions[123].address)(a, b); CHECK return r; }
API word rb_ary_replace(word a, word b) { word r = ((word (*)(word, word))boule_functions[124].address)(a, b); CHECK return r; }
API word rb_ary_resize(word a, long b) { word r = ((word (*)(word, word))boule_functions[125].address)(a, b); CHECK return r; }
API word rb_ary_reverse(word a) { word r = ((word (*)(word))boule_functions[126].address)(a); CHECK return r; }
API word rb_ary_shift(word a) { word r = ((word (*)(word))boule_functions[127].address)(a); CHECK return r; }
API void rb_ary_store(word a, long b, word c) { ((void (*)(word, word, word))boule_functions[128].address)(a, b, c); CHECK }
API word rb_ary_subseq(word a, long b, long c) { word r = ((word (*)(word, word, word))boule_functions[129].address)(a, b, c); CHECK return r; }
API word rb_ary_unshift(word a, word b) { word r = ((word (*)(word, word))boule_functions[130].address)(a, b); CHECK return r; }
API word rb_assoc_new(word a, word b) { word r = ((word (*)(word, word))boule_functions[131].address)(a, b); CHECK return r; }
API word rb_backref_get(void) { word r = ((word (*)(void))boule_functions[132].address)(); CHECK return r; }
API void rb_backref_set(word a) { ((void (*)(word))boule_functions[133].address)(a); CHECK }
API word rb_big2ll(word a) { word r = ((word (*)(word))boule_functions[134].address)(a); CHECK return r; }
API word rb_big2str(word a, int b) { word r = ((word (*)(word, int))boule_functions[135].address)(a, b); CHECK return r; }
API word rb_big2ull(word a) { word r = ((word (*)(word))boule_functions[136].address)(a); CHECK return r; }
API word rb_big_cmp(word a, word b) { word r = ((word (*)(word, word))boule_functions[137].address)(a, b); CHECK return r; }
API word rb_big_norm(word a) { word r = ((word (*)(word))boule_functions[138].address)(a); CHECK return r; }
API int rb_big_sign(word a) { int r = ((int (*)(word))boule_functions[139].address)(a); CHECK return r; }
API word rb_block_call(word a, word b, int c, word d, word e, word f) { word r = ((word (*)(word, word, int, word, word, word))boule_functions[140].address)(a, b, c, d, e, f); CHECK return r; }
API word rb_block_call_kw(word a, word b, int c, word d, word e, word f, int g) { word r = ((word (*)(word, word, int, word, word, word, int))boule_functions[141].address)(a, b, c, d, e, f, g); CHECK return r; }
API int rb_block_given_p(void) { int r = ((int (*)(void))boule_functions[142].address)(); CHECK return r; }
API word rb_block_lambda(void) { word r = ((word (*)(void))boule_functions[143].address)(); CHECK return r; }
API word rb_block_proc(void) { word r = ((word (*)(void))boule_functions[144].address)(); CHECK return r; }
API word rb_call_super(int a, word b) { word r = ((word (*)(int, word))boule_functions[145].address)(a, b); CHECK return r; }
API word rb_call_super_kw(int a, word b, int c) { word r = ((word (*)(int, word, int))boule_functions[146].address)(a, b, c); CHECK return r; }
API word rb_catch(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[147].address)(a, b, c); CHECK return r; }
API word rb_catch_obj(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[148].address)(a, b, c); CHECK return r; }
API word rb_check_array_type(word a) { word r = ((word (*)(word))boule_functions[149].address)(a); CHECK return r; }
API word rb_check_convert_type(word a, int b, word c, word d) { word r = ((word (*)(word, int, word, word))boule_functions[150].address)(a, b, c, d); CHECK return r; }
API word rb_check_funcall(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[151].address)(a, b, c, d); CHECK return r; }
API word rb_check_hash_type(word a) { word r = ((word (*)(word))boule_functions[152].address)(a); CHECK return r; }
API word rb_check_string_type(word a) { word r = ((word (*)(word))boule_functions[153].address)(a); CHECK return r; }
API void rb_check_type(word a, int b) { ((void (*)(word, int))boule_functions[154].address)(a, b); CHECK }
API word rb_check_typeddata(word a, word b) { word r = ((word (*)(word, word))boule_functions[155].address)(a, b); CHECK return r; }
API word rb_class2name(word a) { word r = ((word (*)(word))boule_functions[156].address)(a); CHECK return r; }
API word rb_class_inherited_p(word a, word b) { word r = ((word (*)(word, word))boule_functions[157].address)(a, b); CHECK return r; }
API word rb_class_name(word a) { word r = ((word (*)(word))boule_functions[158].address)(a); CHECK return r; }
API word rb_class_new(word a) { word r = ((word (*)(word))boule_functions[159].address)(a); CHECK return r; }
API word rb_class_new_instance(int a, word b, word c) { word r = ((word (*)(int, word, word))boule_functions[160].address)(a, b, c); CHECK return r; }
API word rb_class_new_instance_kw(int a, word b, word c, int d) { word r = ((word (*)(int, word, word, int))boule_functions[161].address)(a, b, c, d); CHECK return r; }
API word rb_class_of(word a) { word r = ((word (*)(word))boule_functions[162].address)(a); CHECK return r; }
API word rb_class_path(word a) { word r = ((word (*)(word))boule_functions[163].address)(a); CHECK return r; }
API int rb_const_defined(word a, word b) { int r = ((int (*)(word, word))boule_functions[164].address)(a, b); CHECK return r; }
API int rb_const_defined_at(word a, word b) { int r = ((int (*)(word, word))boule_functions[165].address)(a, b); CHECK return r; }
API word rb_const_get(word a, word b) { word r = ((word (*)(word, word))boule_functions[166].address)(a, b); CHECK return r; }
API word rb_const_get_at(word a, word b) { word r = ((word (*)(word, word))boule_functions[167].address)(a, b); CHECK return r; }
API void rb_const_set(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[168].address)(a, b, c); CHECK }
API word rb_convert_type(word a, int b, word c, word d) { word r = ((word (*)(word, int, word, word))boule_functions[169].address)(a, b, c, d); CHECK return r; }
API void rb_copy_generic_ivar(word a, word b) { ((void (*)(word, word))boule_functions[170].address)(a, b); CHECK }
API word rb_cstr2inum(word a, int b) { word r = ((word (*)(word, int))boule_functions[171].address)(a, b); CHECK return r; }
API double rb_cstr_to_dbl(word a, int b) { double r = ((double (*)(word, int))boule_functions[172].address)(a, b); CHECK return r; }
API word rb_cstr_to_inum(word a, int b, int c) { word r = ((word (*)(word, int, int))boule_functions[173].address)(a, b, c); CHECK return r; }
API word rb_current_receiver(void) { word r = ((word (*)(void))boule_functions[174].address)(); CHECK return r; }
API word rb_cvar_defined(word a, word b) { word r = ((word (*)(word, word))boule_functions[175].address)(a, b); CHECK return r; }
API word rb_cvar_get(word a, word b) { word r = ((word (*)(word, word))boule_functions[176].address)(a, b); CHECK return r; }
API void rb_cvar_set(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[177].address)(a, b, c); CHECK }
API word rb_data_object_wrap(word a, word b, word c, word d) { word r = ((word (*)(word, word, word, word))boule_functions[178].address)(a, b, c, d); CHECK return r; }
API word rb_data_object_zalloc(word a, word b, word c, word d) { word r = ((word (*)(word, word, word, word))boule_functions[179].address)(a, b, c, d); CHECK return r; }
API word rb_data_typed_object_wrap(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[180].address)(a, b, c); CHECK return r; }
API word rb_data_typed_object_zalloc(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[181].address)(a, b, c); CHECK return r; }
API void rb_define_alias(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[182].address)(a, b, c); CHECK }
API void rb_define_alloc_func(word a, word b) { ((void (*)(word, word))boule_functions[183].address)(a, b); CHECK }
API word rb_define_class(word a, word b) { word r = ((word (*)(word, word))boule_functions[184].address)(a, b); CHECK return r; }
API word rb_define_class_under(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[185].address)(a, b, c); CHECK return r; }
API void rb_define_const(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[186].address)(a, b, c); CHECK }
API word rb_define_module(word a) { word r = ((word (*)(word))boule_functions[187].address)(a); CHECK return r; }
API word rb_define_module_under(word a, word b) { word r = ((word (*)(word, word))boule_functions[188].address)(a, b); CHECK return r; }
API int rb_during_gc(void) { int r = ((int (*)(void))boule_functions[189].address)(); CHECK return r; }
API int rb_econv_prepare_options(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[190].address)(a, b, c); CHECK return r; }
API word rb_enc_associate_index(word a, int b) { word r = ((word (*)(word, int))boule_functions[191].address)(a, b); CHECK return r; }
API int rb_enc_find_index(word a) { int r = ((int (*)(word))boule_functions[192].address)(a); CHECK return r; }
API int rb_enc_get_index(word a) { int r = ((int (*)(word))boule_functions[193].address)(a); CHECK return r; }
API void rb_enc_set_index(word a, int b) { ((void (*)(word, int))boule_functions[194].address)(a, b); CHECK }
API int rb_enc_str_asciionly_p(word a) { int r = ((int (*)(word))boule_functions[195].address)(a); CHECK return r; }
API int rb_enc_str_coderange(word a) { int r = ((int (*)(word))boule_functions[196].address)(a); CHECK return r; }
API word rb_ensure(word a, word b, word c, word d) { word r = ((word (*)(word, word, word, word))boule_functions[197].address)(a, b, c, d); CHECK return r; }
API word rb_enumeratorize(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[198].address)(a, b, c, d); CHECK return r; }
API word rb_enumeratorize_with_size(word a, word b, int c, word d, word e) { word r = ((word (*)(word, word, int, word, word))boule_functions[199].address)(a, b, c, d, e); CHECK return r; }
API word rb_errinfo(void) { word r = ((word (*)(void))boule_functions[200].address)(); CHECK return r; }
API void rb_error_arity(int a, int b, int c) { ((void (*)(int, int, int))boule_functions[201].address)(a, b, c); CHECK }
API void rb_error_frozen_object(word a) { ((void (*)(word))boule_functions[202].address)(a); CHECK }
API word rb_exc_new_str(word a, word b) { word r = ((word (*)(word, word))boule_functions[203].address)(a, b); CHECK return r; }
API void rb_exc_raise(word a) { ((void (*)(word))boule_functions[204].address)(a); CHECK }
API word rb_ext_resolve_symbol(word a, word b) { word r = ((word (*)(word, word))boule_functions[205].address)(a, b); CHECK return r; }
API word rb_f_sprintf(int a, word b) { word r = ((word (*)(int, word))boule_functions[206].address)(a, b); CHECK return r; }
API word rb_fiber_current(void) { word r = ((word (*)(void))boule_functions[207].address)(); CHECK return r; }
API int rb_filesystem_encindex(void) { int r = ((int (*)(void))boule_functions[208].address)(); CHECK return r; }
API word rb_float_new(double a) { word r = ((word (*)(double))boule_functions[209].address)(a); CHECK return r; }
API word rb_float_new_in_heap(double a) { word r = ((word (*)(double))boule_functions[210].address)(a); CHECK return r; }
API double rb_float_value(word a) { double r = ((double (*)(word))boule_functions[211].address)(a); CHECK return r; }
API word rb_frame_this_func(void) { word r = ((word (*)(void))boule_functions[212].address)(); CHECK return r; }
API void rb_free_tmp_buffer(word a) { ((void (*)(word))boule_functions[213].address)(a); CHECK }
API word rb_funcall_with_block(word a, word b, int c, word d, word e) { word r = ((word (*)(word, word, int, word, word))boule_functions[214].address)(a, b, c, d, e); CHECK return r; }
API word rb_funcallv(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[215].address)(a, b, c, d); CHECK return r; }
API word rb_funcallv_kw(word a, word b, int c, word d, int e) { word r = ((word (*)(word, word, int, word, int))boule_functions[216].address)(a, b, c, d, e); CHECK return r; }
API word rb_funcallv_public(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[217].address)(a, b, c, d); CHECK return r; }
API void rb_gc_adjust_memory_usage(word a) { ((void (*)(word))boule_functions[218].address)(a); CHECK }
API void rb_gc_copy_finalizer(word a, word b) { ((void (*)(word, word))boule_functions[219].address)(a, b); CHECK }
API word rb_gc_location(word a) { word r = ((word (*)(word))boule_functions[220].address)(a); CHECK return r; }
API void rb_gc_mark(word a) { ((void (*)(word))boule_functions[221].address)(a); CHECK }
API void rb_gc_mark_maybe(word a) { ((void (*)(word))boule_functions[222].address)(a); CHECK }
API void rb_gc_mark_movable(word a) { ((void (*)(word))boule_functions[223].address)(a); CHECK }
API void rb_gc_register_address(word a) { ((void (*)(word))boule_functions[224].address)(a); CHECK }
API void rb_gc_register_mark_object(word a) { ((void (*)(word))boule_functions[225].address)(a); CHECK }
API void rb_gc_unregister_address(word a) { ((void (*)(word))boule_functions[226].address)(a); CHECK }
API void rb_gc_writebarrier(word a, word b) { ((void (*)(word, word))boule_functions[227].address)(a, b); CHECK }
API void rb_gc_writebarrier_unprotect(word a) { ((void (*)(word))boule_functions[228].address)(a); CHECK }
API word rb_get_alloc_func(word a) { word r = ((word (*)(word))boule_functions[229].address)(a); CHECK return r; }
API word rb_get_path(word a) { word r = ((word (*)(word))boule_functions[230].address)(a); CHECK return r; }
API void rb_global_variable(word a) { ((void (*)(word))boule_functions[231].address)(a); CHECK }
API word rb_gv_get(word a) { word r = ((word (*)(word))boule_functions[232].address)(a); CHECK return r; }
API word rb_gv_set(word a, word b) { word r = ((word (*)(word, word))boule_functions[233].address)(a, b); CHECK return r; }
API word rb_hash(word a) { word r = ((word (*)(word))boule_functions[234].address)(a); CHECK return r; }
API word rb_hash_aref(word a, word b) { word r = ((word (*)(word, word))boule_functions[235].address)(a, b); CHECK return r; }
API word rb_hash_aset(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[236].address)(a, b, c); CHECK return r; }
API void rb_hash_bulk_insert(long a, word b, word c) { ((void (*)(word, word, word))boule_functions[237].address)(a, b, c); CHECK }
API word rb_hash_clear(word a) { word r = ((word (*)(word))boule_functions[238].address)(a); CHECK return r; }
API word rb_hash_delete(word a, word b) { word r = ((word (*)(word, word))boule_functions[239].address)(a, b); CHECK return r; }
API word rb_hash_dup(word a) { word r = ((word (*)(word))boule_functions[240].address)(a); CHECK return r; }
API void rb_hash_foreach(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[241].address)(a, b, c); CHECK }
API word rb_hash_freeze(word a) { word r = ((word (*)(word))boule_functions[242].address)(a); CHECK return r; }
API word rb_hash_lookup(word a, word b) { word r = ((word (*)(word, word))boule_functions[243].address)(a, b); CHECK return r; }
API word rb_hash_lookup2(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[244].address)(a, b, c); CHECK return r; }
API word rb_hash_new(void) { word r = ((word (*)(void))boule_functions[245].address)(); CHECK return r; }
API word rb_hash_new_capa(long a) { word r = ((word (*)(word))boule_functions[246].address)(a); CHECK return r; }
API word rb_hash_set_ifnone(word a, word b) { word r = ((word (*)(word, word))boule_functions[247].address)(a, b); CHECK return r; }
API word rb_hash_size(word a) { word r = ((word (*)(word))boule_functions[248].address)(a); CHECK return r; }
API word rb_hash_size_num(word a) { word r = ((word (*)(word))boule_functions[249].address)(a); CHECK return r; }
API word rb_id2name(word a) { word r = ((word (*)(word))boule_functions[250].address)(a); CHECK return r; }
API word rb_id2str(word a) { word r = ((word (*)(word))boule_functions[251].address)(a); CHECK return r; }
API word rb_id2sym(word a) { word r = ((word (*)(word))boule_functions[252].address)(a); CHECK return r; }
API void rb_include_module(word a, word b) { ((void (*)(word, word))boule_functions[253].address)(a, b); CHECK }
API word rb_inspect(word a) { word r = ((word (*)(word))boule_functions[254].address)(a); CHECK return r; }
API word rb_int2big(word a) { word r = ((word (*)(word))boule_functions[255].address)(a); CHECK return r; }
API word rb_int2inum(word a) { word r = ((word (*)(word))boule_functions[256].address)(a); CHECK return r; }
API word rb_int_positive_pow(long a, long b) { word r = ((word (*)(word, word))boule_functions[257].address)(a, b); CHECK return r; }
API int rb_integer_pack(word a, word b, word c, word d, word e, int f) { int r = ((int (*)(word, word, word, word, word, int))boule_functions[258].address)(a, b, c, d, e, f); CHECK return r; }
API word rb_integer_unpack(word a, word b, word c, word d, int e) { word r = ((word (*)(word, word, word, word, int))boule_functions[259].address)(a, b, c, d, e); CHECK return r; }
API word rb_intern2(word a, long b) { word r = ((word (*)(word, word))boule_functions[260].address)(a, b); CHECK return r; }
API word rb_internal_thread_specific_get(word a, int b) { word r = ((word (*)(word, int))boule_functions[261].address)(a, b); CHECK return r; }
API int rb_internal_thread_specific_key_create(void) { int r = ((int (*)(void))boule_functions[262].address)(); CHECK return r; }
API void rb_internal_thread_specific_set(word a, int b, word c) { ((void (*)(word, int, word))boule_functions[263].address)(a, b, c); CHECK }
API word rb_io_closed_p(word a) { word r = ((word (*)(word))boule_functions[264].address)(a); CHECK return r; }
API int rb_io_descriptor(word a) { int r = ((int (*)(word))boule_functions[265].address)(a); CHECK return r; }
API word rb_io_flush(word a) { word r = ((word (*)(word))boule_functions[266].address)(a); CHECK return r; }
API word rb_io_print(int a, word b, word c) { word r = ((word (*)(int, word, word))boule_functions[267].address)(a, b, c); CHECK return r; }
API word rb_io_puts(int a, word b, word c) { word r = ((word (*)(int, word, word))boule_functions[268].address)(a, b, c); CHECK return r; }
API word rb_io_timeout(word a) { word r = ((word (*)(word))boule_functions[269].address)(a); CHECK return r; }
API word rb_io_wait(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[270].address)(a, b, c); CHECK return r; }
API word rb_io_write(word a, word b) { word r = ((word (*)(word, word))boule_functions[271].address)(a, b); CHECK return r; }
API void rb_iter_break(void) { ((void (*)(void))boule_functions[272].address)(); CHECK }
API void rb_iter_break_value(word a) { ((void (*)(word))boule_functions[273].address)(a); CHECK }
API word rb_iv_get(word a, word b) { word r = ((word (*)(word, word))boule_functions[274].address)(a, b); CHECK return r; }
API word rb_iv_set(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[275].address)(a, b, c); CHECK return r; }
API word rb_ivar_defined(word a, word b) { word r = ((word (*)(word, word))boule_functions[276].address)(a, b); CHECK return r; }
API word rb_ivar_get(word a, word b) { word r = ((word (*)(word, word))boule_functions[277].address)(a, b); CHECK return r; }
API word rb_ivar_set(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[278].address)(a, b, c); CHECK return r; }
API void rb_jump_tag(int a) { ((void (*)(int))boule_functions[279].address)(a); CHECK }
API int rb_keyword_given_p(void) { int r = ((int (*)(void))boule_functions[280].address)(); CHECK return r; }
API void rb_last_status_set(int a, int b) { ((void (*)(int, int))boule_functions[281].address)(a, b); CHECK }
API word rb_lastline_get(void) { word r = ((word (*)(void))boule_functions[282].address)(); CHECK return r; }
API void rb_lastline_set(word a) { ((void (*)(word))boule_functions[283].address)(a); CHECK }
API word rb_ll2inum(word a) { word r = ((word (*)(word))boule_functions[284].address)(a); CHECK return r; }
API int rb_locale_encindex(void) { int r = ((int (*)(void))boule_functions[285].address)(); CHECK return r; }
API void rb_marshal_define_compat(word a, word b, word c, word d) { ((void (*)(word, word, word, word))boule_functions[286].address)(a, b, c, d); CHECK }
API word rb_marshal_dump(word a, word b) { word r = ((word (*)(word, word))boule_functions[287].address)(a, b); CHECK return r; }
API word rb_marshal_load(word a) { word r = ((word (*)(word))boule_functions[288].address)(a); CHECK return r; }
API void rb_match_busy(word a) { ((void (*)(word))boule_functions[289].address)(a); CHECK }
API word rb_memhash(word a, long b) { word r = ((word (*)(word, word))boule_functions[290].address)(a, b); CHECK return r; }
API int rb_method_basic_definition_p(word a, word b) { int r = ((int (*)(word, word))boule_functions[291].address)(a, b); CHECK return r; }
API int rb_method_boundp(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[292].address)(a, b, c); CHECK return r; }
API word rb_mod_ancestors(word a) { word r = ((word (*)(word))boule_functions[293].address)(a); CHECK return r; }
API word rb_mod_name(word a) { word r = ((word (*)(word))boule_functions[294].address)(a); CHECK return r; }
API word rb_module_new(void) { word r = ((word (*)(void))boule_functions[295].address)(); CHECK return r; }
API double rb_num2dbl(word a) { double r = ((double (*)(word))boule_functions[296].address)(a); CHECK return r; }
API long rb_num2int(word a) { word r = ((word (*)(word))boule_functions[297].address)(a); CHECK return r; }
API word rb_num2ll(word a) { word r = ((word (*)(word))boule_functions[298].address)(a); CHECK return r; }
API word rb_num2long(word a) { word r = ((word (*)(word))boule_functions[299].address)(a); CHECK return r; }
API long rb_num2uint(word a) { word r = ((word (*)(word))boule_functions[300].address)(a); CHECK return r; }
API word rb_num2ull(word a) { word r = ((word (*)(word))boule_functions[301].address)(a); CHECK return r; }
API word rb_num2ulong(word a) { word r = ((word (*)(word))boule_functions[302].address)(a); CHECK return r; }
API word rb_obj_alloc(word a) { word r = ((word (*)(word))boule_functions[303].address)(a); CHECK return r; }
API word rb_obj_as_string(word a) { word r = ((word (*)(word))boule_functions[304].address)(a); CHECK return r; }
API void rb_obj_call_init(word a, int b, word c) { ((void (*)(word, int, word))boule_functions[305].address)(a, b, c); CHECK }
API void rb_obj_call_init_kw(word a, int b, word c, int d) { ((void (*)(word, int, word, int))boule_functions[306].address)(a, b, c, d); CHECK }
API word rb_obj_class(word a) { word r = ((word (*)(word))boule_functions[307].address)(a); CHECK return r; }
API word rb_obj_classname(word a) { word r = ((word (*)(word))boule_functions[308].address)(a); CHECK return r; }
API word rb_obj_clone(word a) { word r = ((word (*)(word))boule_functions[309].address)(a); CHECK return r; }
API word rb_obj_dup(word a) { word r = ((word (*)(word))boule_functions[310].address)(a); CHECK return r; }
API word rb_obj_freeze(word a) { word r = ((word (*)(word))boule_functions[311].address)(a); CHECK return r; }
API void rb_obj_freeze_inline(word a) { ((void (*)(word))boule_functions[312].address)(a); CHECK }
API word rb_obj_frozen_p(word a) { word r = ((word (*)(word))boule_functions[313].address)(a); CHECK return r; }
API word rb_obj_hide(word a) { word r = ((word (*)(word))boule_functions[314].address)(a); CHECK return r; }
API word rb_obj_instance_variables(word a) { word r = ((word (*)(word))boule_functions[315].address)(a); CHECK return r; }
API word rb_obj_is_instance_of(word a, word b) { word r = ((word (*)(word, word))boule_functions[316].address)(a, b); CHECK return r; }
API word rb_obj_is_kind_of(word a, word b) { word r = ((word (*)(word, word))boule_functions[317].address)(a, b); CHECK return r; }
API word rb_obj_is_proc(word a) { word r = ((word (*)(word))boule_functions[318].address)(a); CHECK return r; }
API word rb_obj_method(word a, word b) { word r = ((word (*)(word, word))boule_functions[319].address)(a, b); CHECK return r; }
API int rb_obj_method_arity(word a, word b) { int r = ((int (*)(word, word))boule_functions[320].address)(a, b); CHECK return r; }
API int rb_obj_respond_to(word a, word b, int c) { int r = ((int (*)(word, word, int))boule_functions[321].address)(a, b, c); CHECK return r; }
API void rb_out_of_int(long a) { ((void (*)(word))boule_functions[322].address)(a); CHECK }
API word rb_path2class(word a) { word r = ((word (*)(word))boule_functions[323].address)(a); CHECK return r; }
API word rb_path_to_class(word a) { word r = ((word (*)(word))boule_functions[324].address)(a); CHECK return r; }
API void rb_prepend_module(word a, word b) { ((void (*)(word, word))boule_functions[325].address)(a, b); CHECK }
API word rb_proc_call(word a, word b) { word r = ((word (*)(word, word))boule_functions[326].address)(a, b); CHECK return r; }
API word rb_proc_call_with_block(word a, int b, word c, word d) { word r = ((word (*)(word, int, word, word))boule_functions[327].address)(a, b, c, d); CHECK return r; }
API word rb_proc_new(word a, word b) { word r = ((word (*)(word, word))boule_functions[328].address)(a, b); CHECK return r; }
API int rb_profile_frames(int a, int b, word c, word d) { int r = ((int (*)(int, int, word, word))boule_functions[329].address)(a, b, c, d); CHECK return r; }
API int rb_profile_thread_frames(word a, int b, int c, word d, word e) { int r = ((int (*)(word, int, int, word, word))boule_functions[330].address)(a, b, c, d, e); CHECK return r; }
API word rb_protect(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[331].address)(a, b, c); CHECK return r; }
API int rb_range_values(word a, word b, word c, word d) { int r = ((int (*)(word, word, word, word))boule_functions[332].address)(a, b, c, d); CHECK return r; }
API word rb_rational_den(word a) { word r = ((word (*)(word))boule_functions[333].address)(a); CHECK return r; }
API word rb_rational_new(word a, word b) { word r = ((word (*)(word, word))boule_functions[334].address)(a, b); CHECK return r; }
API word rb_rational_num(word a) { word r = ((word (*)(word))boule_functions[335].address)(a); CHECK return r; }
API word rb_refinement_new(void) { word r = ((word (*)(void))boule_functions[336].address)(); CHECK return r; }
API word rb_reg_new_str(word a, int b) { word r = ((word (*)(word, int))boule_functions[337].address)(a, b); CHECK return r; }
API word rb_reg_nth_match(int a, word b) { word r = ((word (*)(int, word))boule_functions[338].address)(a, b); CHECK return r; }
API word rb_require(word a) { word r = ((word (*)(word))boule_functions[339].address)(a); CHECK return r; }
API int rb_respond_to(word a, word b) { int r = ((int (*)(word, word))boule_functions[340].address)(a, b); CHECK return r; }
API void rb_set_class_path_string(word a, word b, word c) { ((void (*)(word, word, word))boule_functions[341].address)(a, b, c); CHECK }
API void rb_set_errinfo(word a) { ((void (*)(word))boule_functions[342].address)(a); CHECK }
API word rb_singleton_class(word a) { word r = ((word (*)(word))boule_functions[343].address)(a); CHECK return r; }
API word rb_str2inum(word a, int b) { word r = ((word (*)(word, int))boule_functions[344].address)(a, b); CHECK return r; }
API word rb_str_append(word a, word b) { word r = ((word (*)(word, word))boule_functions[345].address)(a, b); CHECK return r; }
API word rb_str_buf_append(word a, word b) { word r = ((word (*)(word, word))boule_functions[346].address)(a, b); CHECK return r; }
API word rb_str_buf_new(long a) { word r = ((word (*)(word))boule_functions[347].address)(a); CHECK return r; }
API word rb_str_capacity(word a) { word r = ((word (*)(word))boule_functions[348].address)(a); CHECK return r; }
API word rb_str_cat(word a, word b, long c) { word r = ((word (*)(word, word, word))boule_functions[349].address)(a, b, c); CHECK return r; }
API word rb_str_concat(word a, word b) { word r = ((word (*)(word, word))boule_functions[350].address)(a, b); CHECK return r; }
API word rb_str_drop_bytes(word a, long b) { word r = ((word (*)(word, word))boule_functions[351].address)(a, b); CHECK return r; }
API word rb_str_dup(word a) { word r = ((word (*)(word))boule_functions[352].address)(a); CHECK return r; }
API word rb_str_encode(word a, word b, int c, word d) { word r = ((word (*)(word, word, int, word))boule_functions[353].address)(a, b, c, d); CHECK return r; }
API word rb_str_encode_ospath(word a) { word r = ((word (*)(word))boule_functions[354].address)(a); CHECK return r; }
API word rb_str_equal(word a, word b) { word r = ((word (*)(word, word))boule_functions[355].address)(a, b); CHECK return r; }
API word rb_str_format(int a, word b, word c) { word r = ((word (*)(int, word, word))boule_functions[356].address)(a, b, c); CHECK return r; }
API word rb_str_freeze(word a) { word r = ((word (*)(word))boule_functions[357].address)(a); CHECK return r; }
API word rb_str_inspect(word a) { word r = ((word (*)(word))boule_functions[358].address)(a); CHECK return r; }
API word rb_str_intern(word a) { word r = ((word (*)(word))boule_functions[359].address)(a); CHECK return r; }
API word rb_str_locktmp(word a) { word r = ((word (*)(word))boule_functions[360].address)(a); CHECK return r; }
API void rb_str_modify(word a) { ((void (*)(word))boule_functions[361].address)(a); CHECK }
API void rb_str_modify_expand(word a, long b) { ((void (*)(word, word))boule_functions[362].address)(a, b); CHECK }
API word rb_str_new(word a, long b) { word r = ((word (*)(word, word))boule_functions[363].address)(a, b); CHECK return r; }
API word rb_str_new_frozen(word a) { word r = ((word (*)(word))boule_functions[364].address)(a); CHECK return r; }
API word rb_str_new_shared(word a) { word r = ((word (*)(word))boule_functions[365].address)(a); CHECK return r; }
API word rb_str_new_with_class(word a, word b, long c) { word r = ((word (*)(word, word, word))boule_functions[366].address)(a, b, c); CHECK return r; }
API word rb_str_plus(word a, word b) { word r = ((word (*)(word, word))boule_functions[367].address)(a, b); CHECK return r; }
API word rb_str_replace(word a, word b) { word r = ((word (*)(word, word))boule_functions[368].address)(a, b); CHECK return r; }
API word rb_str_resize(word a, long b) { word r = ((word (*)(word, word))boule_functions[369].address)(a, b); CHECK return r; }
API word rb_str_resurrect(word a) { word r = ((word (*)(word))boule_functions[370].address)(a); CHECK return r; }
API void rb_str_set_len(word a, long b) { ((void (*)(word, word))boule_functions[371].address)(a, b); CHECK }
API word rb_str_split(word a, word b) { word r = ((word (*)(word, word))boule_functions[372].address)(a, b); CHECK return r; }
API word rb_str_subseq(word a, long b, long c) { word r = ((word (*)(word, word, word))boule_functions[373].address)(a, b, c); CHECK return r; }
API word rb_str_substr(word a, long b, long c) { word r = ((word (*)(word, word, word))boule_functions[374].address)(a, b, c); CHECK return r; }
API word rb_str_tmp_new(long a) { word r = ((word (*)(word))boule_functions[375].address)(a); CHECK return r; }
API double rb_str_to_dbl(word a, int b) { double r = ((double (*)(word, int))boule_functions[376].address)(a, b); CHECK return r; }
API word rb_str_to_interned_str(word a) { word r = ((word (*)(word))boule_functions[377].address)(a); CHECK return r; }
API word rb_str_to_inum(word a, int b, int c) { word r = ((word (*)(word, int, int))boule_functions[378].address)(a, b, c); CHECK return r; }
API word rb_str_unlocktmp(word a) { word r = ((word (*)(word))boule_functions[379].address)(a); CHECK return r; }
API word rb_string_value(word a) { word r = ((word (*)(word))boule_functions[380].address)(a); CHECK return r; }
API word rb_string_value_ptr(word a) { word r = ((word (*)(word))boule_functions[381].address)(a); CHECK return r; }
API word rb_struct_alloc(word a, word b) { word r = ((word (*)(word, word))boule_functions[382].address)(a, b); CHECK return r; }
API word rb_struct_aref(word a, word b) { word r = ((word (*)(word, word))boule_functions[383].address)(a, b); CHECK return r; }
API word rb_struct_aset(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[384].address)(a, b, c); CHECK return r; }
API word rb_struct_getmember(word a, word b) { word r = ((word (*)(word, word))boule_functions[385].address)(a, b); CHECK return r; }
API word rb_struct_members(word a) { word r = ((word (*)(word))boule_functions[386].address)(a); CHECK return r; }
API word rb_struct_size(word a) { word r = ((word (*)(word))boule_functions[387].address)(a); CHECK return r; }
API word rb_sym2id(word a) { word r = ((word (*)(word))boule_functions[388].address)(a); CHECK return r; }
API word rb_sym2str(word a) { word r = ((word (*)(word))boule_functions[389].address)(a); CHECK return r; }
API word rb_sym_to_s(word a) { word r = ((word (*)(word))boule_functions[390].address)(a); CHECK return r; }
API word rb_syserr_new_str(int a, word b) { word r = ((word (*)(int, word))boule_functions[391].address)(a, b); CHECK return r; }
API void rb_thread_check_ints(void) { ((void (*)(void))boule_functions[392].address)(); CHECK }
API word rb_thread_current(void) { word r = ((word (*)(void))boule_functions[393].address)(); CHECK return r; }
API word rb_thread_local_aref(word a, word b) { word r = ((word (*)(word, word))boule_functions[394].address)(a, b); CHECK return r; }
API word rb_thread_local_aset(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[395].address)(a, b, c); CHECK return r; }
API void rb_throw(word a, word b) { ((void (*)(word, word))boule_functions[396].address)(a, b); CHECK }
API void rb_throw_obj(word a, word b) { ((void (*)(word, word))boule_functions[397].address)(a, b); CHECK }
API int rb_to_encoding_index(word a) { int r = ((int (*)(word))boule_functions[398].address)(a); CHECK return r; }
API word rb_to_id(word a) { word r = ((word (*)(word))boule_functions[399].address)(a); CHECK return r; }
API word rb_to_int(word a) { word r = ((word (*)(word))boule_functions[400].address)(a); CHECK return r; }
API word rb_to_symbol(word a) { word r = ((word (*)(word))boule_functions[401].address)(a); CHECK return r; }
API int rb_typeddata_inherited_p(word a, word b) { int r = ((int (*)(word, word))boule_functions[402].address)(a, b); CHECK return r; }
API int rb_typeddata_is_kind_of(word a, word b) { int r = ((int (*)(word, word))boule_functions[403].address)(a, b); CHECK return r; }
API word rb_uint2big(word a) { word r = ((word (*)(word))boule_functions[404].address)(a); CHECK return r; }
API word rb_uint2inum(word a) { word r = ((word (*)(word))boule_functions[405].address)(a); CHECK return r; }
API word rb_ull2inum(word a) { word r = ((word (*)(word))boule_functions[406].address)(a); CHECK return r; }
API void rb_undef(word a, word b) { ((void (*)(word, word))boule_functions[407].address)(a, b); CHECK }
API void rb_undef_alloc_func(word a) { ((void (*)(word))boule_functions[408].address)(a); CHECK }
API void rb_undef_method(word a, word b) { ((void (*)(word, word))boule_functions[409].address)(a, b); CHECK }
API void rb_unexpected_type(word a, int b) { ((void (*)(word, int))boule_functions[410].address)(a, b); CHECK }
API word rb_yield(word a) { word r = ((word (*)(word))boule_functions[411].address)(a); CHECK return r; }
API word rb_yield_splat(word a) { word r = ((word (*)(word))boule_functions[412].address)(a); CHECK return r; }
API word rb_yield_values2(int a, word b) { word r = ((word (*)(int, word))boule_functions[413].address)(a, b); CHECK return r; }
API word rb_yield_values_kw(int a, word b, int c) { word r = ((word (*)(int, word, int))boule_functions[414].address)(a, b, c); CHECK return r; }
API void ruby_malloc_size_overflow(word a, word b) { ((void (*)(word, word))boule_functions[415].address)(a, b); CHECK }
API int ruby_native_thread_p(void) { int r = ((int (*)(void))boule_functions[416].address)(); CHECK return r; }
API int ruby_stack_check(void) { int r = ((int (*)(void))boule_functions[417].address)(); CHECK return r; }
API word ruby_strdup(word a) { word r = ((word (*)(word))boule_functions[418].address)(a); CHECK return r; }
API int ruby_thread_has_gvl_p(void) { int r = ((int (*)(void))boule_functions[419].address)(); CHECK return r; }
API void ruby_vm_at_exit(word a) { ((void (*)(word))boule_functions[420].address)(a); CHECK }
API word ruby_xcalloc(word a, word b) { word r = ((word (*)(word, word))boule_functions[421].address)(a, b); CHECK return r; }
API void ruby_xfree(word a) { ((void (*)(word))boule_functions[422].address)(a); CHECK }
API word ruby_xmalloc(word a) { word r = ((word (*)(word))boule_functions[423].address)(a); CHECK return r; }
API word ruby_xmalloc2(word a, word b) { word r = ((word (*)(word, word))boule_functions[424].address)(a, b); CHECK return r; }
API word ruby_xrealloc(word a, word b) { word r = ((word (*)(word, word))boule_functions[425].address)(a, b); CHECK return r; }
API word ruby_xrealloc2(word a, word b, word c) { word r = ((word (*)(word, word, word))boule_functions[426].address)(a, b, c); CHECK return r; }
