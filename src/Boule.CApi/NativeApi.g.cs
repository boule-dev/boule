// Made by tools/generate-native-api.py
using System.Runtime.InteropServices;

namespace Boule.CApi;

/// <summary>The functions of <see cref="Api"/> for extensions that are machine code. No exception may pass that, so it waits until C has been left.</summary>
static unsafe class NativeApi
{
    internal static readonly Dictionary<string, nint> All = new()
    {
        ["boule_add_jobs"] = (nint)(delegate* unmanaged<long, int>)&boule_add_jobs,
        ["boule_alias_variable"] = (nint)(delegate* unmanaged<long, long, void>)&boule_alias_variable,
        ["boule_allocate"] = (nint)(delegate* unmanaged<long, long>)&boule_allocate,
        ["boule_ary_len"] = (nint)(delegate* unmanaged<long, long>)&boule_ary_len,
        ["boule_ary_ptr"] = (nint)(delegate* unmanaged<long, long>)&boule_ary_ptr,
        ["boule_buffer_bytes"] = (nint)(delegate* unmanaged<long, int, long, long, int>)&boule_buffer_bytes,
        ["boule_buffer_lock"] = (nint)(delegate* unmanaged<long, int, int>)&boule_buffer_lock,
        ["boule_buffer_locked_error"] = (nint)(delegate* unmanaged<long>)&boule_buffer_locked_error,
        ["boule_buffer_new"] = (nint)(delegate* unmanaged<long, long, int, long>)&boule_buffer_new,
        ["boule_bug"] = (nint)(delegate* unmanaged<long, void>)&boule_bug,
        ["boule_call"] = (nint)(delegate* unmanaged<long, long, int, long, long, int, int, long>)&boule_call,
        ["boule_category_warn"] = (nint)(delegate* unmanaged<long, int, int, void>)&boule_category_warn,
        ["boule_check_file"] = (nint)(delegate* unmanaged<long, int, int, void>)&boule_check_file,
        ["boule_class_initialize_copy"] = (nint)(delegate* unmanaged<long, long, void>)&boule_class_initialize_copy,
        ["boule_closed_elsewhere"] = (nint)(delegate* unmanaged<void>)&boule_closed_elsewhere,
        ["boule_constant"] = (nint)(delegate* unmanaged<long, long>)&boule_constant,
        ["boule_default_encoding"] = (nint)(delegate* unmanaged<int, int>)&boule_default_encoding,
        ["boule_define"] = (nint)(delegate* unmanaged<long, long, long, int, int, void>)&boule_define,
        ["boule_define_variable"] = (nint)(delegate* unmanaged<long, long, long, void>)&boule_define_variable,
        ["boule_econv_convert"] = (nint)(delegate* unmanaged<long, long, long, long, int, int>)&boule_econv_convert,
        ["boule_econv_decorate"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_econv_decorate,
        ["boule_econv_error"] = (nint)(delegate* unmanaged<long, long>)&boule_econv_error,
        ["boule_econv_insert"] = (nint)(delegate* unmanaged<long, long, long, long, int, int>)&boule_econv_insert,
        ["boule_econv_insert_encoding"] = (nint)(delegate* unmanaged<long, long>)&boule_econv_insert_encoding,
        ["boule_econv_leave_newlines"] = (nint)(delegate* unmanaged<long, void>)&boule_econv_leave_newlines,
        ["boule_econv_open"] = (nint)(delegate* unmanaged<long, long, int, long>)&boule_econv_open,
        ["boule_econv_put_back"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_econv_put_back,
        ["boule_econv_unknown"] = (nint)(delegate* unmanaged<long, long, int, long>)&boule_econv_unknown,
        ["boule_enc_add"] = (nint)(delegate* unmanaged<long, long, int>)&boule_enc_add,
        ["boule_enc_character"] = (nint)(delegate* unmanaged<int, int, long>)&boule_enc_character,
        ["boule_enc_code"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_enc_code,
        ["boule_enc_compatible"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_enc_compatible,
        ["boule_enc_ctype"] = (nint)(delegate* unmanaged<int, int, int, int>)&boule_enc_ctype,
        ["boule_enc_dummy"] = (nint)(delegate* unmanaged<int, int>)&boule_enc_dummy,
        ["boule_enc_fold"] = (nint)(delegate* unmanaged<long, long, long, int, int>)&boule_enc_fold,
        ["boule_enc_length"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_enc_length,
        ["boule_enc_lengths"] = (nint)(delegate* unmanaged<int, int>)&boule_enc_lengths,
        ["boule_enc_name"] = (nint)(delegate* unmanaged<int, long>)&boule_enc_name,
        ["boule_enc_put"] = (nint)(delegate* unmanaged<int, long, int, int>)&boule_enc_put,
        ["boule_enc_start"] = (nint)(delegate* unmanaged<long, long, long, int, long>)&boule_enc_start,
        ["boule_enc_strlen"] = (nint)(delegate* unmanaged<long, long, int, long>)&boule_enc_strlen,
        ["boule_encoding"] = (nint)(delegate* unmanaged<int, long>)&boule_encoding,
        ["boule_enumerator"] = (nint)(delegate* unmanaged<long, long, int, long, long, int, long>)&boule_enumerator,
        ["boule_fatal"] = (nint)(delegate* unmanaged<long, void>)&boule_fatal,
        ["boule_follow"] = (nint)(delegate* unmanaged<long, long, void>)&boule_follow,
        ["boule_frame_class"] = (nint)(delegate* unmanaged<long>)&boule_frame_class,
        ["boule_get_allocator"] = (nint)(delegate* unmanaged<long, long>)&boule_get_allocator,
        ["boule_global"] = (nint)(delegate* unmanaged<int, long>)&boule_global,
        ["boule_id_kind"] = (nint)(delegate* unmanaged<long, int>)&boule_id_kind,
        ["boule_io_made"] = (nint)(delegate* unmanaged<long, long, long, void>)&boule_io_made,
        ["boule_io_memory"] = (nint)(delegate* unmanaged<long, long, long, long, long>)&boule_io_memory,
        ["boule_io_path"] = (nint)(delegate* unmanaged<long, int, long>)&boule_io_path,
        ["boule_io_settle"] = (nint)(delegate* unmanaged<long, void>)&boule_io_settle,
        ["boule_io_state"] = (nint)(delegate* unmanaged<long, long, void>)&boule_io_state,
        ["boule_io_unread"] = (nint)(delegate* unmanaged<long, int>)&boule_io_unread,
        ["boule_io_writer"] = (nint)(delegate* unmanaged<long, long>)&boule_io_writer,
        ["boule_known_symbol"] = (nint)(delegate* unmanaged<long, long>)&boule_known_symbol,
        ["boule_leave"] = (nint)(delegate* unmanaged<void>)&boule_leave,
        ["boule_memory"] = (nint)(delegate* unmanaged<long, long, long, long>)&boule_memory,
        ["boule_open_mode"] = (nint)(delegate* unmanaged<long, long, long, long>)&boule_open_mode,
        ["boule_own_stack"] = (nint)(delegate* unmanaged<long, void>)&boule_own_stack,
        ["boule_profile_frame"] = (nint)(delegate* unmanaged<long, int, long>)&boule_profile_frame,
        ["boule_regexp_groups"] = (nint)(delegate* unmanaged<long, int>)&boule_regexp_groups,
        ["boule_regexp_match"] = (nint)(delegate* unmanaged<long, long, long, long, long, int, int, long, long>)&boule_regexp_match,
        ["boule_regexp_prepare"] = (nint)(delegate* unmanaged<long, long, int>)&boule_regexp_prepare,
        ["boule_regexp_warning"] = (nint)(delegate* unmanaged<long, int, long, long>)&boule_regexp_warning,
        ["boule_rescue"] = (nint)(delegate* unmanaged<long, long, long, long, int, long, long>)&boule_rescue,
        ["boule_return"] = (nint)(delegate* unmanaged<void>)&boule_return,
        ["boule_same_type"] = (nint)(delegate* unmanaged<long, long, int>)&boule_same_type,
        ["boule_scheduler"] = (nint)(delegate* unmanaged<long, long>)&boule_scheduler,
        ["boule_scheduler_used"] = (nint)(delegate* unmanaged<int>)&boule_scheduler_used,
        ["boule_scheduler_uses"] = (nint)(delegate* unmanaged<long, long, void>)&boule_scheduler_uses,
        ["boule_search"] = (nint)(delegate* unmanaged<long, long, long, int, long>)&boule_search,
        ["boule_select"] = (nint)(delegate* unmanaged<int, long, long, long, double, int>)&boule_select,
        ["boule_shared"] = (nint)(delegate* unmanaged<long>)&boule_shared,
        ["boule_sleep"] = (nint)(delegate* unmanaged<double, void>)&boule_sleep,
        ["boule_socket_forget"] = (nint)(delegate* unmanaged<int, int>)&boule_socket_forget,
        ["boule_socket_number"] = (nint)(delegate* unmanaged<long, int>)&boule_socket_number,
        ["boule_socket_of"] = (nint)(delegate* unmanaged<int, long>)&boule_socket_of,
        ["boule_stat_new"] = (nint)(delegate* unmanaged<long, long>)&boule_stat_new,
        ["boule_str_add"] = (nint)(delegate* unmanaged<long, long, long, long, void>)&boule_str_add,
        ["boule_str_changed"] = (nint)(delegate* unmanaged<long, void>)&boule_str_changed,
        ["boule_str_convert"] = (nint)(delegate* unmanaged<long, int, int, long>)&boule_str_convert,
        ["boule_str_len"] = (nint)(delegate* unmanaged<long, long>)&boule_str_len,
        ["boule_str_ptr"] = (nint)(delegate* unmanaged<long, long>)&boule_str_ptr,
        ["boule_str_terminate"] = (nint)(delegate* unmanaged<long, void>)&boule_str_terminate,
        ["boule_struct_define"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&boule_struct_define,
        ["boule_struct_define_bare"] = (nint)(delegate* unmanaged<long, long, long, int, long, long>)&boule_struct_define_bare,
        ["boule_struct_members"] = (nint)(delegate* unmanaged<long, int>)&boule_struct_members,
        ["boule_time"] = (nint)(delegate* unmanaged<long, long, long>)&boule_time,
        ["boule_trace_arguments"] = (nint)(delegate* unmanaged<long, void>)&boule_trace_arguments,
        ["boule_trace_event"] = (nint)(delegate* unmanaged<int>)&boule_trace_event,
        ["boule_trace_value"] = (nint)(delegate* unmanaged<int, long>)&boule_trace_value,
        ["boule_wait_begin"] = (nint)(delegate* unmanaged<long, long, int, int>)&boule_wait_begin,
        ["boule_wait_end"] = (nint)(delegate* unmanaged<int, void>)&boule_wait_end,
        ["boule_wait_for_file"] = (nint)(delegate* unmanaged<int, int, double, long>)&boule_wait_for_file,
        ["boule_wake_signal"] = (nint)(delegate* unmanaged<int>)&boule_wake_signal,
        ["boule_want_jobs"] = (nint)(delegate* unmanaged<int, long, void>)&boule_want_jobs,
        ["boule_warn"] = (nint)(delegate* unmanaged<long, int, void>)&boule_warn,
        ["boule_write_bytes"] = (nint)(delegate* unmanaged<long, long, long, void>)&boule_write_bytes,
        ["rb_Array"] = (nint)(delegate* unmanaged<long, long>)&rb_Array,
        ["rb_Float"] = (nint)(delegate* unmanaged<long, long>)&rb_Float,
        ["rb_Hash"] = (nint)(delegate* unmanaged<long, long>)&rb_Hash,
        ["rb_Integer"] = (nint)(delegate* unmanaged<long, long>)&rb_Integer,
        ["rb_Rational"] = (nint)(delegate* unmanaged<long, long, long>)&rb_Rational,
        ["rb_String"] = (nint)(delegate* unmanaged<long, long>)&rb_String,
        ["rb_absint_singlebit_p"] = (nint)(delegate* unmanaged<long, int>)&rb_absint_singlebit_p,
        ["rb_absint_size"] = (nint)(delegate* unmanaged<long, long, long>)&rb_absint_size,
        ["rb_alloc_tmp_buffer"] = (nint)(delegate* unmanaged<long, long, long>)&rb_alloc_tmp_buffer,
        ["rb_alloc_tmp_buffer_with_count"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_alloc_tmp_buffer_with_count,
        ["rb_any_to_s"] = (nint)(delegate* unmanaged<long, long>)&rb_any_to_s,
        ["rb_apply"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_apply,
        ["rb_ary_cat"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_ary_cat,
        ["rb_ary_clear"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_clear,
        ["rb_ary_concat"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_concat,
        ["rb_ary_delete_at"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_delete_at,
        ["rb_ary_dup"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_dup,
        ["rb_ary_entry"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_entry,
        ["rb_ary_includes"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_includes,
        ["rb_ary_join"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_join,
        ["rb_ary_new_capa"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_new_capa,
        ["rb_ary_new_from_values"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_new_from_values,
        ["rb_ary_pop"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_pop,
        ["rb_ary_push"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_push,
        ["rb_ary_replace"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_replace,
        ["rb_ary_resize"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_resize,
        ["rb_ary_reverse"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_reverse,
        ["rb_ary_shift"] = (nint)(delegate* unmanaged<long, long>)&rb_ary_shift,
        ["rb_ary_store"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_ary_store,
        ["rb_ary_subseq"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_ary_subseq,
        ["rb_ary_unshift"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ary_unshift,
        ["rb_assoc_new"] = (nint)(delegate* unmanaged<long, long, long>)&rb_assoc_new,
        ["rb_backref_get"] = (nint)(delegate* unmanaged<long>)&rb_backref_get,
        ["rb_backref_set"] = (nint)(delegate* unmanaged<long, void>)&rb_backref_set,
        ["rb_big2ll"] = (nint)(delegate* unmanaged<long, long>)&rb_big2ll,
        ["rb_big2str"] = (nint)(delegate* unmanaged<long, int, long>)&rb_big2str,
        ["rb_big2ull"] = (nint)(delegate* unmanaged<long, long>)&rb_big2ull,
        ["rb_big_cmp"] = (nint)(delegate* unmanaged<long, long, long>)&rb_big_cmp,
        ["rb_big_norm"] = (nint)(delegate* unmanaged<long, long>)&rb_big_norm,
        ["rb_big_sign"] = (nint)(delegate* unmanaged<long, int>)&rb_big_sign,
        ["rb_block_call"] = (nint)(delegate* unmanaged<long, long, int, long, long, long, long>)&rb_block_call,
        ["rb_block_call_kw"] = (nint)(delegate* unmanaged<long, long, int, long, long, long, int, long>)&rb_block_call_kw,
        ["rb_block_given_p"] = (nint)(delegate* unmanaged<int>)&rb_block_given_p,
        ["rb_block_lambda"] = (nint)(delegate* unmanaged<long>)&rb_block_lambda,
        ["rb_block_proc"] = (nint)(delegate* unmanaged<long>)&rb_block_proc,
        ["rb_call_super"] = (nint)(delegate* unmanaged<int, long, long>)&rb_call_super,
        ["rb_call_super_kw"] = (nint)(delegate* unmanaged<int, long, int, long>)&rb_call_super_kw,
        ["rb_catch"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_catch,
        ["rb_catch_obj"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_catch_obj,
        ["rb_check_array_type"] = (nint)(delegate* unmanaged<long, long>)&rb_check_array_type,
        ["rb_check_convert_type"] = (nint)(delegate* unmanaged<long, int, long, long, long>)&rb_check_convert_type,
        ["rb_check_funcall"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&rb_check_funcall,
        ["rb_check_hash_type"] = (nint)(delegate* unmanaged<long, long>)&rb_check_hash_type,
        ["rb_check_string_type"] = (nint)(delegate* unmanaged<long, long>)&rb_check_string_type,
        ["rb_check_type"] = (nint)(delegate* unmanaged<long, int, void>)&rb_check_type,
        ["rb_check_typeddata"] = (nint)(delegate* unmanaged<long, long, long>)&rb_check_typeddata,
        ["rb_class2name"] = (nint)(delegate* unmanaged<long, long>)&rb_class2name,
        ["rb_class_inherited_p"] = (nint)(delegate* unmanaged<long, long, long>)&rb_class_inherited_p,
        ["rb_class_name"] = (nint)(delegate* unmanaged<long, long>)&rb_class_name,
        ["rb_class_new"] = (nint)(delegate* unmanaged<long, long>)&rb_class_new,
        ["rb_class_new_instance"] = (nint)(delegate* unmanaged<int, long, long, long>)&rb_class_new_instance,
        ["rb_class_new_instance_kw"] = (nint)(delegate* unmanaged<int, long, long, int, long>)&rb_class_new_instance_kw,
        ["rb_class_of"] = (nint)(delegate* unmanaged<long, long>)&rb_class_of,
        ["rb_class_path"] = (nint)(delegate* unmanaged<long, long>)&rb_class_path,
        ["rb_const_defined"] = (nint)(delegate* unmanaged<long, long, int>)&rb_const_defined,
        ["rb_const_defined_at"] = (nint)(delegate* unmanaged<long, long, int>)&rb_const_defined_at,
        ["rb_const_get"] = (nint)(delegate* unmanaged<long, long, long>)&rb_const_get,
        ["rb_const_get_at"] = (nint)(delegate* unmanaged<long, long, long>)&rb_const_get_at,
        ["rb_const_set"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_const_set,
        ["rb_convert_type"] = (nint)(delegate* unmanaged<long, int, long, long, long>)&rb_convert_type,
        ["rb_copy_generic_ivar"] = (nint)(delegate* unmanaged<long, long, void>)&rb_copy_generic_ivar,
        ["rb_cstr2inum"] = (nint)(delegate* unmanaged<long, int, long>)&rb_cstr2inum,
        ["rb_cstr_to_dbl"] = (nint)(delegate* unmanaged<long, int, double>)&rb_cstr_to_dbl,
        ["rb_cstr_to_inum"] = (nint)(delegate* unmanaged<long, int, int, long>)&rb_cstr_to_inum,
        ["rb_current_receiver"] = (nint)(delegate* unmanaged<long>)&rb_current_receiver,
        ["rb_cvar_defined"] = (nint)(delegate* unmanaged<long, long, long>)&rb_cvar_defined,
        ["rb_cvar_get"] = (nint)(delegate* unmanaged<long, long, long>)&rb_cvar_get,
        ["rb_cvar_set"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_cvar_set,
        ["rb_data_object_wrap"] = (nint)(delegate* unmanaged<long, long, long, long, long>)&rb_data_object_wrap,
        ["rb_data_object_zalloc"] = (nint)(delegate* unmanaged<long, long, long, long, long>)&rb_data_object_zalloc,
        ["rb_data_typed_object_wrap"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_data_typed_object_wrap,
        ["rb_data_typed_object_zalloc"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_data_typed_object_zalloc,
        ["rb_define_alias"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_define_alias,
        ["rb_define_alloc_func"] = (nint)(delegate* unmanaged<long, long, void>)&rb_define_alloc_func,
        ["rb_define_class"] = (nint)(delegate* unmanaged<long, long, long>)&rb_define_class,
        ["rb_define_class_under"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_define_class_under,
        ["rb_define_const"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_define_const,
        ["rb_define_module"] = (nint)(delegate* unmanaged<long, long>)&rb_define_module,
        ["rb_define_module_under"] = (nint)(delegate* unmanaged<long, long, long>)&rb_define_module_under,
        ["rb_during_gc"] = (nint)(delegate* unmanaged<int>)&rb_during_gc,
        ["rb_econv_prepare_options"] = (nint)(delegate* unmanaged<long, long, int, int>)&rb_econv_prepare_options,
        ["rb_enc_associate_index"] = (nint)(delegate* unmanaged<long, int, long>)&rb_enc_associate_index,
        ["rb_enc_find_index"] = (nint)(delegate* unmanaged<long, int>)&rb_enc_find_index,
        ["rb_enc_get_index"] = (nint)(delegate* unmanaged<long, int>)&rb_enc_get_index,
        ["rb_enc_set_index"] = (nint)(delegate* unmanaged<long, int, void>)&rb_enc_set_index,
        ["rb_enc_str_asciionly_p"] = (nint)(delegate* unmanaged<long, int>)&rb_enc_str_asciionly_p,
        ["rb_enc_str_coderange"] = (nint)(delegate* unmanaged<long, int>)&rb_enc_str_coderange,
        ["rb_ensure"] = (nint)(delegate* unmanaged<long, long, long, long, long>)&rb_ensure,
        ["rb_enumeratorize"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&rb_enumeratorize,
        ["rb_enumeratorize_with_size"] = (nint)(delegate* unmanaged<long, long, int, long, long, long>)&rb_enumeratorize_with_size,
        ["rb_errinfo"] = (nint)(delegate* unmanaged<long>)&rb_errinfo,
        ["rb_error_arity"] = (nint)(delegate* unmanaged<int, int, int, void>)&rb_error_arity,
        ["rb_error_frozen_object"] = (nint)(delegate* unmanaged<long, void>)&rb_error_frozen_object,
        ["rb_exc_new_str"] = (nint)(delegate* unmanaged<long, long, long>)&rb_exc_new_str,
        ["rb_exc_raise"] = (nint)(delegate* unmanaged<long, void>)&rb_exc_raise,
        ["rb_ext_resolve_symbol"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ext_resolve_symbol,
        ["rb_f_sprintf"] = (nint)(delegate* unmanaged<int, long, long>)&rb_f_sprintf,
        ["rb_fiber_current"] = (nint)(delegate* unmanaged<long>)&rb_fiber_current,
        ["rb_filesystem_encindex"] = (nint)(delegate* unmanaged<int>)&rb_filesystem_encindex,
        ["rb_float_new"] = (nint)(delegate* unmanaged<double, long>)&rb_float_new,
        ["rb_float_new_in_heap"] = (nint)(delegate* unmanaged<double, long>)&rb_float_new_in_heap,
        ["rb_float_value"] = (nint)(delegate* unmanaged<long, double>)&rb_float_value,
        ["rb_frame_this_func"] = (nint)(delegate* unmanaged<long>)&rb_frame_this_func,
        ["rb_free_tmp_buffer"] = (nint)(delegate* unmanaged<long, void>)&rb_free_tmp_buffer,
        ["rb_funcall_with_block"] = (nint)(delegate* unmanaged<long, long, int, long, long, long>)&rb_funcall_with_block,
        ["rb_funcallv"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&rb_funcallv,
        ["rb_funcallv_kw"] = (nint)(delegate* unmanaged<long, long, int, long, int, long>)&rb_funcallv_kw,
        ["rb_funcallv_public"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&rb_funcallv_public,
        ["rb_gc_adjust_memory_usage"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_adjust_memory_usage,
        ["rb_gc_copy_finalizer"] = (nint)(delegate* unmanaged<long, long, void>)&rb_gc_copy_finalizer,
        ["rb_gc_location"] = (nint)(delegate* unmanaged<long, long>)&rb_gc_location,
        ["rb_gc_mark"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_mark,
        ["rb_gc_mark_maybe"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_mark_maybe,
        ["rb_gc_mark_movable"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_mark_movable,
        ["rb_gc_register_address"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_register_address,
        ["rb_gc_register_mark_object"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_register_mark_object,
        ["rb_gc_unregister_address"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_unregister_address,
        ["rb_gc_writebarrier"] = (nint)(delegate* unmanaged<long, long, void>)&rb_gc_writebarrier,
        ["rb_gc_writebarrier_unprotect"] = (nint)(delegate* unmanaged<long, void>)&rb_gc_writebarrier_unprotect,
        ["rb_get_alloc_func"] = (nint)(delegate* unmanaged<long, long>)&rb_get_alloc_func,
        ["rb_get_path"] = (nint)(delegate* unmanaged<long, long>)&rb_get_path,
        ["rb_global_variable"] = (nint)(delegate* unmanaged<long, void>)&rb_global_variable,
        ["rb_gv_get"] = (nint)(delegate* unmanaged<long, long>)&rb_gv_get,
        ["rb_gv_set"] = (nint)(delegate* unmanaged<long, long, long>)&rb_gv_set,
        ["rb_hash"] = (nint)(delegate* unmanaged<long, long>)&rb_hash,
        ["rb_hash_aref"] = (nint)(delegate* unmanaged<long, long, long>)&rb_hash_aref,
        ["rb_hash_aset"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_hash_aset,
        ["rb_hash_bulk_insert"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_hash_bulk_insert,
        ["rb_hash_clear"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_clear,
        ["rb_hash_delete"] = (nint)(delegate* unmanaged<long, long, long>)&rb_hash_delete,
        ["rb_hash_dup"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_dup,
        ["rb_hash_foreach"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_hash_foreach,
        ["rb_hash_freeze"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_freeze,
        ["rb_hash_lookup"] = (nint)(delegate* unmanaged<long, long, long>)&rb_hash_lookup,
        ["rb_hash_lookup2"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_hash_lookup2,
        ["rb_hash_new"] = (nint)(delegate* unmanaged<long>)&rb_hash_new,
        ["rb_hash_new_capa"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_new_capa,
        ["rb_hash_set_ifnone"] = (nint)(delegate* unmanaged<long, long, long>)&rb_hash_set_ifnone,
        ["rb_hash_size"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_size,
        ["rb_hash_size_num"] = (nint)(delegate* unmanaged<long, long>)&rb_hash_size_num,
        ["rb_id2name"] = (nint)(delegate* unmanaged<long, long>)&rb_id2name,
        ["rb_id2str"] = (nint)(delegate* unmanaged<long, long>)&rb_id2str,
        ["rb_id2sym"] = (nint)(delegate* unmanaged<long, long>)&rb_id2sym,
        ["rb_include_module"] = (nint)(delegate* unmanaged<long, long, void>)&rb_include_module,
        ["rb_inspect"] = (nint)(delegate* unmanaged<long, long>)&rb_inspect,
        ["rb_int2big"] = (nint)(delegate* unmanaged<long, long>)&rb_int2big,
        ["rb_int2inum"] = (nint)(delegate* unmanaged<long, long>)&rb_int2inum,
        ["rb_int_positive_pow"] = (nint)(delegate* unmanaged<long, long, long>)&rb_int_positive_pow,
        ["rb_integer_pack"] = (nint)(delegate* unmanaged<long, long, long, long, long, int, int>)&rb_integer_pack,
        ["rb_integer_unpack"] = (nint)(delegate* unmanaged<long, long, long, long, int, long>)&rb_integer_unpack,
        ["rb_intern2"] = (nint)(delegate* unmanaged<long, long, long>)&rb_intern2,
        ["rb_internal_thread_specific_get"] = (nint)(delegate* unmanaged<long, int, long>)&rb_internal_thread_specific_get,
        ["rb_internal_thread_specific_key_create"] = (nint)(delegate* unmanaged<int>)&rb_internal_thread_specific_key_create,
        ["rb_internal_thread_specific_set"] = (nint)(delegate* unmanaged<long, int, long, void>)&rb_internal_thread_specific_set,
        ["rb_io_closed_p"] = (nint)(delegate* unmanaged<long, long>)&rb_io_closed_p,
        ["rb_io_descriptor"] = (nint)(delegate* unmanaged<long, int>)&rb_io_descriptor,
        ["rb_io_flush"] = (nint)(delegate* unmanaged<long, long>)&rb_io_flush,
        ["rb_io_print"] = (nint)(delegate* unmanaged<int, long, long, long>)&rb_io_print,
        ["rb_io_puts"] = (nint)(delegate* unmanaged<int, long, long, long>)&rb_io_puts,
        ["rb_io_timeout"] = (nint)(delegate* unmanaged<long, long>)&rb_io_timeout,
        ["rb_io_wait"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_io_wait,
        ["rb_io_write"] = (nint)(delegate* unmanaged<long, long, long>)&rb_io_write,
        ["rb_iter_break"] = (nint)(delegate* unmanaged<void>)&rb_iter_break,
        ["rb_iter_break_value"] = (nint)(delegate* unmanaged<long, void>)&rb_iter_break_value,
        ["rb_iv_get"] = (nint)(delegate* unmanaged<long, long, long>)&rb_iv_get,
        ["rb_iv_set"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_iv_set,
        ["rb_ivar_defined"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ivar_defined,
        ["rb_ivar_get"] = (nint)(delegate* unmanaged<long, long, long>)&rb_ivar_get,
        ["rb_ivar_set"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_ivar_set,
        ["rb_jump_tag"] = (nint)(delegate* unmanaged<int, void>)&rb_jump_tag,
        ["rb_keyword_given_p"] = (nint)(delegate* unmanaged<int>)&rb_keyword_given_p,
        ["rb_last_status_set"] = (nint)(delegate* unmanaged<int, int, void>)&rb_last_status_set,
        ["rb_lastline_get"] = (nint)(delegate* unmanaged<long>)&rb_lastline_get,
        ["rb_lastline_set"] = (nint)(delegate* unmanaged<long, void>)&rb_lastline_set,
        ["rb_ll2inum"] = (nint)(delegate* unmanaged<long, long>)&rb_ll2inum,
        ["rb_locale_encindex"] = (nint)(delegate* unmanaged<int>)&rb_locale_encindex,
        ["rb_marshal_define_compat"] = (nint)(delegate* unmanaged<long, long, long, long, void>)&rb_marshal_define_compat,
        ["rb_marshal_dump"] = (nint)(delegate* unmanaged<long, long, long>)&rb_marshal_dump,
        ["rb_marshal_load"] = (nint)(delegate* unmanaged<long, long>)&rb_marshal_load,
        ["rb_match_busy"] = (nint)(delegate* unmanaged<long, void>)&rb_match_busy,
        ["rb_memhash"] = (nint)(delegate* unmanaged<long, long, long>)&rb_memhash,
        ["rb_method_basic_definition_p"] = (nint)(delegate* unmanaged<long, long, int>)&rb_method_basic_definition_p,
        ["rb_method_boundp"] = (nint)(delegate* unmanaged<long, long, int, int>)&rb_method_boundp,
        ["rb_mod_ancestors"] = (nint)(delegate* unmanaged<long, long>)&rb_mod_ancestors,
        ["rb_mod_name"] = (nint)(delegate* unmanaged<long, long>)&rb_mod_name,
        ["rb_module_new"] = (nint)(delegate* unmanaged<long>)&rb_module_new,
        ["rb_num2dbl"] = (nint)(delegate* unmanaged<long, double>)&rb_num2dbl,
        ["rb_num2int"] = (nint)(delegate* unmanaged<long, long>)&rb_num2int,
        ["rb_num2ll"] = (nint)(delegate* unmanaged<long, long>)&rb_num2ll,
        ["rb_num2long"] = (nint)(delegate* unmanaged<long, long>)&rb_num2long,
        ["rb_num2uint"] = (nint)(delegate* unmanaged<long, long>)&rb_num2uint,
        ["rb_num2ull"] = (nint)(delegate* unmanaged<long, long>)&rb_num2ull,
        ["rb_num2ulong"] = (nint)(delegate* unmanaged<long, long>)&rb_num2ulong,
        ["rb_obj_alloc"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_alloc,
        ["rb_obj_as_string"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_as_string,
        ["rb_obj_call_init"] = (nint)(delegate* unmanaged<long, int, long, void>)&rb_obj_call_init,
        ["rb_obj_call_init_kw"] = (nint)(delegate* unmanaged<long, int, long, int, void>)&rb_obj_call_init_kw,
        ["rb_obj_class"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_class,
        ["rb_obj_classname"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_classname,
        ["rb_obj_clone"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_clone,
        ["rb_obj_dup"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_dup,
        ["rb_obj_freeze"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_freeze,
        ["rb_obj_freeze_inline"] = (nint)(delegate* unmanaged<long, void>)&rb_obj_freeze_inline,
        ["rb_obj_frozen_p"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_frozen_p,
        ["rb_obj_hide"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_hide,
        ["rb_obj_instance_variables"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_instance_variables,
        ["rb_obj_is_instance_of"] = (nint)(delegate* unmanaged<long, long, long>)&rb_obj_is_instance_of,
        ["rb_obj_is_kind_of"] = (nint)(delegate* unmanaged<long, long, long>)&rb_obj_is_kind_of,
        ["rb_obj_is_proc"] = (nint)(delegate* unmanaged<long, long>)&rb_obj_is_proc,
        ["rb_obj_method"] = (nint)(delegate* unmanaged<long, long, long>)&rb_obj_method,
        ["rb_obj_method_arity"] = (nint)(delegate* unmanaged<long, long, int>)&rb_obj_method_arity,
        ["rb_obj_respond_to"] = (nint)(delegate* unmanaged<long, long, int, int>)&rb_obj_respond_to,
        ["rb_out_of_int"] = (nint)(delegate* unmanaged<long, void>)&rb_out_of_int,
        ["rb_path2class"] = (nint)(delegate* unmanaged<long, long>)&rb_path2class,
        ["rb_path_to_class"] = (nint)(delegate* unmanaged<long, long>)&rb_path_to_class,
        ["rb_prepend_module"] = (nint)(delegate* unmanaged<long, long, void>)&rb_prepend_module,
        ["rb_proc_call"] = (nint)(delegate* unmanaged<long, long, long>)&rb_proc_call,
        ["rb_proc_call_with_block"] = (nint)(delegate* unmanaged<long, int, long, long, long>)&rb_proc_call_with_block,
        ["rb_proc_new"] = (nint)(delegate* unmanaged<long, long, long>)&rb_proc_new,
        ["rb_profile_frames"] = (nint)(delegate* unmanaged<int, int, long, long, int>)&rb_profile_frames,
        ["rb_profile_thread_frames"] = (nint)(delegate* unmanaged<long, int, int, long, long, int>)&rb_profile_thread_frames,
        ["rb_protect"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_protect,
        ["rb_range_values"] = (nint)(delegate* unmanaged<long, long, long, long, int>)&rb_range_values,
        ["rb_rational_den"] = (nint)(delegate* unmanaged<long, long>)&rb_rational_den,
        ["rb_rational_new"] = (nint)(delegate* unmanaged<long, long, long>)&rb_rational_new,
        ["rb_rational_num"] = (nint)(delegate* unmanaged<long, long>)&rb_rational_num,
        ["rb_refinement_new"] = (nint)(delegate* unmanaged<long>)&rb_refinement_new,
        ["rb_reg_new_str"] = (nint)(delegate* unmanaged<long, int, long>)&rb_reg_new_str,
        ["rb_reg_nth_match"] = (nint)(delegate* unmanaged<int, long, long>)&rb_reg_nth_match,
        ["rb_require"] = (nint)(delegate* unmanaged<long, long>)&rb_require,
        ["rb_respond_to"] = (nint)(delegate* unmanaged<long, long, int>)&rb_respond_to,
        ["rb_set_class_path_string"] = (nint)(delegate* unmanaged<long, long, long, void>)&rb_set_class_path_string,
        ["rb_set_errinfo"] = (nint)(delegate* unmanaged<long, void>)&rb_set_errinfo,
        ["rb_singleton_class"] = (nint)(delegate* unmanaged<long, long>)&rb_singleton_class,
        ["rb_str2inum"] = (nint)(delegate* unmanaged<long, int, long>)&rb_str2inum,
        ["rb_str_append"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_append,
        ["rb_str_buf_append"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_buf_append,
        ["rb_str_buf_new"] = (nint)(delegate* unmanaged<long, long>)&rb_str_buf_new,
        ["rb_str_capacity"] = (nint)(delegate* unmanaged<long, long>)&rb_str_capacity,
        ["rb_str_cat"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_str_cat,
        ["rb_str_concat"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_concat,
        ["rb_str_drop_bytes"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_drop_bytes,
        ["rb_str_dup"] = (nint)(delegate* unmanaged<long, long>)&rb_str_dup,
        ["rb_str_encode"] = (nint)(delegate* unmanaged<long, long, int, long, long>)&rb_str_encode,
        ["rb_str_encode_ospath"] = (nint)(delegate* unmanaged<long, long>)&rb_str_encode_ospath,
        ["rb_str_equal"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_equal,
        ["rb_str_format"] = (nint)(delegate* unmanaged<int, long, long, long>)&rb_str_format,
        ["rb_str_freeze"] = (nint)(delegate* unmanaged<long, long>)&rb_str_freeze,
        ["rb_str_inspect"] = (nint)(delegate* unmanaged<long, long>)&rb_str_inspect,
        ["rb_str_intern"] = (nint)(delegate* unmanaged<long, long>)&rb_str_intern,
        ["rb_str_locktmp"] = (nint)(delegate* unmanaged<long, long>)&rb_str_locktmp,
        ["rb_str_modify"] = (nint)(delegate* unmanaged<long, void>)&rb_str_modify,
        ["rb_str_modify_expand"] = (nint)(delegate* unmanaged<long, long, void>)&rb_str_modify_expand,
        ["rb_str_new"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_new,
        ["rb_str_new_frozen"] = (nint)(delegate* unmanaged<long, long>)&rb_str_new_frozen,
        ["rb_str_new_shared"] = (nint)(delegate* unmanaged<long, long>)&rb_str_new_shared,
        ["rb_str_new_with_class"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_str_new_with_class,
        ["rb_str_plus"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_plus,
        ["rb_str_replace"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_replace,
        ["rb_str_resize"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_resize,
        ["rb_str_resurrect"] = (nint)(delegate* unmanaged<long, long>)&rb_str_resurrect,
        ["rb_str_set_len"] = (nint)(delegate* unmanaged<long, long, void>)&rb_str_set_len,
        ["rb_str_split"] = (nint)(delegate* unmanaged<long, long, long>)&rb_str_split,
        ["rb_str_subseq"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_str_subseq,
        ["rb_str_substr"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_str_substr,
        ["rb_str_tmp_new"] = (nint)(delegate* unmanaged<long, long>)&rb_str_tmp_new,
        ["rb_str_to_dbl"] = (nint)(delegate* unmanaged<long, int, double>)&rb_str_to_dbl,
        ["rb_str_to_interned_str"] = (nint)(delegate* unmanaged<long, long>)&rb_str_to_interned_str,
        ["rb_str_to_inum"] = (nint)(delegate* unmanaged<long, int, int, long>)&rb_str_to_inum,
        ["rb_str_unlocktmp"] = (nint)(delegate* unmanaged<long, long>)&rb_str_unlocktmp,
        ["rb_string_value"] = (nint)(delegate* unmanaged<long, long>)&rb_string_value,
        ["rb_string_value_ptr"] = (nint)(delegate* unmanaged<long, long>)&rb_string_value_ptr,
        ["rb_struct_alloc"] = (nint)(delegate* unmanaged<long, long, long>)&rb_struct_alloc,
        ["rb_struct_aref"] = (nint)(delegate* unmanaged<long, long, long>)&rb_struct_aref,
        ["rb_struct_aset"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_struct_aset,
        ["rb_struct_getmember"] = (nint)(delegate* unmanaged<long, long, long>)&rb_struct_getmember,
        ["rb_struct_members"] = (nint)(delegate* unmanaged<long, long>)&rb_struct_members,
        ["rb_struct_size"] = (nint)(delegate* unmanaged<long, long>)&rb_struct_size,
        ["rb_sym2id"] = (nint)(delegate* unmanaged<long, long>)&rb_sym2id,
        ["rb_sym2str"] = (nint)(delegate* unmanaged<long, long>)&rb_sym2str,
        ["rb_sym_to_s"] = (nint)(delegate* unmanaged<long, long>)&rb_sym_to_s,
        ["rb_syserr_new_str"] = (nint)(delegate* unmanaged<int, long, long>)&rb_syserr_new_str,
        ["rb_thread_check_ints"] = (nint)(delegate* unmanaged<void>)&rb_thread_check_ints,
        ["rb_thread_current"] = (nint)(delegate* unmanaged<long>)&rb_thread_current,
        ["rb_thread_local_aref"] = (nint)(delegate* unmanaged<long, long, long>)&rb_thread_local_aref,
        ["rb_thread_local_aset"] = (nint)(delegate* unmanaged<long, long, long, long>)&rb_thread_local_aset,
        ["rb_throw"] = (nint)(delegate* unmanaged<long, long, void>)&rb_throw,
        ["rb_throw_obj"] = (nint)(delegate* unmanaged<long, long, void>)&rb_throw_obj,
        ["rb_to_encoding_index"] = (nint)(delegate* unmanaged<long, int>)&rb_to_encoding_index,
        ["rb_to_id"] = (nint)(delegate* unmanaged<long, long>)&rb_to_id,
        ["rb_to_int"] = (nint)(delegate* unmanaged<long, long>)&rb_to_int,
        ["rb_to_symbol"] = (nint)(delegate* unmanaged<long, long>)&rb_to_symbol,
        ["rb_typeddata_inherited_p"] = (nint)(delegate* unmanaged<long, long, int>)&rb_typeddata_inherited_p,
        ["rb_typeddata_is_kind_of"] = (nint)(delegate* unmanaged<long, long, int>)&rb_typeddata_is_kind_of,
        ["rb_uint2big"] = (nint)(delegate* unmanaged<long, long>)&rb_uint2big,
        ["rb_uint2inum"] = (nint)(delegate* unmanaged<long, long>)&rb_uint2inum,
        ["rb_ull2inum"] = (nint)(delegate* unmanaged<long, long>)&rb_ull2inum,
        ["rb_undef"] = (nint)(delegate* unmanaged<long, long, void>)&rb_undef,
        ["rb_undef_alloc_func"] = (nint)(delegate* unmanaged<long, void>)&rb_undef_alloc_func,
        ["rb_undef_method"] = (nint)(delegate* unmanaged<long, long, void>)&rb_undef_method,
        ["rb_unexpected_type"] = (nint)(delegate* unmanaged<long, int, void>)&rb_unexpected_type,
        ["rb_yield"] = (nint)(delegate* unmanaged<long, long>)&rb_yield,
        ["rb_yield_splat"] = (nint)(delegate* unmanaged<long, long>)&rb_yield_splat,
        ["rb_yield_values2"] = (nint)(delegate* unmanaged<int, long, long>)&rb_yield_values2,
        ["rb_yield_values_kw"] = (nint)(delegate* unmanaged<int, long, int, long>)&rb_yield_values_kw,
        ["ruby_malloc_size_overflow"] = (nint)(delegate* unmanaged<long, long, void>)&ruby_malloc_size_overflow,
        ["ruby_native_thread_p"] = (nint)(delegate* unmanaged<int>)&ruby_native_thread_p,
        ["ruby_stack_check"] = (nint)(delegate* unmanaged<int>)&ruby_stack_check,
        ["ruby_strdup"] = (nint)(delegate* unmanaged<long, long>)&ruby_strdup,
        ["ruby_thread_has_gvl_p"] = (nint)(delegate* unmanaged<int>)&ruby_thread_has_gvl_p,
        ["ruby_vm_at_exit"] = (nint)(delegate* unmanaged<long, void>)&ruby_vm_at_exit,
        ["ruby_xcalloc"] = (nint)(delegate* unmanaged<long, long, long>)&ruby_xcalloc,
        ["ruby_xfree"] = (nint)(delegate* unmanaged<long, void>)&ruby_xfree,
        ["ruby_xmalloc"] = (nint)(delegate* unmanaged<long, long>)&ruby_xmalloc,
        ["ruby_xmalloc2"] = (nint)(delegate* unmanaged<long, long, long>)&ruby_xmalloc2,
        ["ruby_xrealloc"] = (nint)(delegate* unmanaged<long, long, long>)&ruby_xrealloc,
        ["ruby_xrealloc2"] = (nint)(delegate* unmanaged<long, long, long, long>)&ruby_xrealloc2,
    };

    [UnmanagedCallersOnly]
    static int boule_add_jobs(long a)
    {
        try { return Api.boule_add_jobs(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_alias_variable(long a, long b)
    {
        try { Api.boule_alias_variable(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_allocate(long a)
    {
        try { return Api.boule_allocate(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_ary_len(long a)
    {
        try { return Api.boule_ary_len(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_ary_ptr(long a)
    {
        try { return Api.boule_ary_ptr(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_buffer_bytes(long a, int b, long c, long d)
    {
        try { return Api.boule_buffer_bytes(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_buffer_lock(long a, int b)
    {
        try { return Api.boule_buffer_lock(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_buffer_locked_error()
    {
        try { return Api.boule_buffer_locked_error(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_buffer_new(long a, long b, int c)
    {
        try { return Api.boule_buffer_new(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_bug(long a)
    {
        try { Api.boule_bug(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_call(long a, long b, int c, long d, long e, int f, int g)
    {
        try { return Api.boule_call(a, b, c, d, e, f, g); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_category_warn(long a, int b, int c)
    {
        try { Api.boule_category_warn(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_check_file(long a, int b, int c)
    {
        try { Api.boule_check_file(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_class_initialize_copy(long a, long b)
    {
        try { Api.boule_class_initialize_copy(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_closed_elsewhere()
    {
        try { Api.boule_closed_elsewhere(); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_constant(long a)
    {
        try { return Api.boule_constant(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_default_encoding(int a)
    {
        try { return Api.boule_default_encoding(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_define(long a, long b, long c, int d, int e)
    {
        try { Api.boule_define(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_define_variable(long a, long b, long c)
    {
        try { Api.boule_define_variable(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int boule_econv_convert(long a, long b, long c, long d, int e)
    {
        try { return Api.boule_econv_convert(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_econv_decorate(long a, long b, int c)
    {
        try { return Api.boule_econv_decorate(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_econv_error(long a)
    {
        try { return Api.boule_econv_error(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_econv_insert(long a, long b, long c, long d, int e)
    {
        try { return Api.boule_econv_insert(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_econv_insert_encoding(long a)
    {
        try { return Api.boule_econv_insert_encoding(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_econv_leave_newlines(long a)
    {
        try { Api.boule_econv_leave_newlines(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_econv_open(long a, long b, int c)
    {
        try { return Api.boule_econv_open(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_econv_put_back(long a, long b, int c)
    {
        try { return Api.boule_econv_put_back(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_econv_unknown(long a, long b, int c)
    {
        try { return Api.boule_econv_unknown(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_add(long a, long b)
    {
        try { return Api.boule_enc_add(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_enc_character(int a, int b)
    {
        try { return Api.boule_enc_character(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_code(long a, long b, int c)
    {
        try { return Api.boule_enc_code(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_compatible(long a, long b, int c)
    {
        try { return Api.boule_enc_compatible(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_ctype(int a, int b, int c)
    {
        try { return Api.boule_enc_ctype(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_dummy(int a)
    {
        try { return Api.boule_enc_dummy(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_fold(long a, long b, long c, int d)
    {
        try { return Api.boule_enc_fold(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_length(long a, long b, int c)
    {
        try { return Api.boule_enc_length(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_lengths(int a)
    {
        try { return Api.boule_enc_lengths(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_enc_name(int a)
    {
        try { return Api.boule_enc_name(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_enc_put(int a, long b, int c)
    {
        try { return Api.boule_enc_put(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_enc_start(long a, long b, long c, int d)
    {
        try { return Api.boule_enc_start(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_enc_strlen(long a, long b, int c)
    {
        try { return Api.boule_enc_strlen(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_encoding(int a)
    {
        try { return Api.boule_encoding(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_enumerator(long a, long b, int c, long d, long e, int f)
    {
        try { return Api.boule_enumerator(a, b, c, d, e, f); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_fatal(long a)
    {
        try { Api.boule_fatal(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_follow(long a, long b)
    {
        try { Api.boule_follow(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_frame_class()
    {
        try { return Api.boule_frame_class(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_get_allocator(long a)
    {
        try { return Api.boule_get_allocator(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_global(int a)
    {
        try { return Api.boule_global(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_id_kind(long a)
    {
        try { return Api.boule_id_kind(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_io_made(long a, long b, long c)
    {
        try { Api.boule_io_made(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_io_memory(long a, long b, long c, long d)
    {
        try { return Api.boule_io_memory(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_io_path(long a, int b)
    {
        try { return Api.boule_io_path(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_io_settle(long a)
    {
        try { Api.boule_io_settle(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_io_state(long a, long b)
    {
        try { Api.boule_io_state(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int boule_io_unread(long a)
    {
        try { return Api.boule_io_unread(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_io_writer(long a)
    {
        try { return Api.boule_io_writer(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_known_symbol(long a)
    {
        try { return Api.boule_known_symbol(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_leave()
    {
        try { Api.boule_leave(); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_memory(long a, long b, long c)
    {
        try { return Api.boule_memory(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_open_mode(long a, long b, long c)
    {
        try { return Api.boule_open_mode(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_own_stack(long a)
    {
        try { Api.boule_own_stack(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_profile_frame(long a, int b)
    {
        try { return Api.boule_profile_frame(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_regexp_groups(long a)
    {
        try { return Api.boule_regexp_groups(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_regexp_match(long a, long b, long c, long d, long e, int f, int g, long h)
    {
        try { return Api.boule_regexp_match(a, b, c, d, e, f, g, h); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_regexp_prepare(long a, long b)
    {
        try { return Api.boule_regexp_prepare(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_regexp_warning(long a, int b, long c)
    {
        try { return Api.boule_regexp_warning(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_rescue(long a, long b, long c, long d, int e, long f)
    {
        try { return Api.boule_rescue(a, b, c, d, e, f); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_return()
    {
        try { Api.boule_return(); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int boule_same_type(long a, long b)
    {
        try { return Api.boule_same_type(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_scheduler(long a)
    {
        try { return Api.boule_scheduler(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_scheduler_used()
    {
        try { return Api.boule_scheduler_used(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_scheduler_uses(long a, long b)
    {
        try { Api.boule_scheduler_uses(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_search(long a, long b, long c, int d)
    {
        try { return Api.boule_search(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_select(int a, long b, long c, long d, double e)
    {
        try { return Api.boule_select(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_shared()
    {
        try { return Api.boule_shared(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_sleep(double a)
    {
        try { Api.boule_sleep(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int boule_socket_forget(int a)
    {
        try { return Api.boule_socket_forget(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_socket_number(long a)
    {
        try { return Api.boule_socket_number(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_socket_of(int a)
    {
        try { return Api.boule_socket_of(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_stat_new(long a)
    {
        try { return Api.boule_stat_new(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_str_add(long a, long b, long c, long d)
    {
        try { Api.boule_str_add(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_str_changed(long a)
    {
        try { Api.boule_str_changed(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_str_convert(long a, int b, int c)
    {
        try { return Api.boule_str_convert(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_str_len(long a)
    {
        try { return Api.boule_str_len(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_str_ptr(long a)
    {
        try { return Api.boule_str_ptr(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_str_terminate(long a)
    {
        try { Api.boule_str_terminate(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_struct_define(long a, long b, int c, long d)
    {
        try { return Api.boule_struct_define(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_struct_define_bare(long a, long b, long c, int d, long e)
    {
        try { return Api.boule_struct_define_bare(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_struct_members(long a)
    {
        try { return Api.boule_struct_members(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_time(long a, long b)
    {
        try { return Api.boule_time(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_trace_arguments(long a)
    {
        try { Api.boule_trace_arguments(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int boule_trace_event()
    {
        try { return Api.boule_trace_event(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long boule_trace_value(int a)
    {
        try { return Api.boule_trace_value(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_wait_begin(long a, long b, int c)
    {
        try { return Api.boule_wait_begin(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_wait_end(int a)
    {
        try { Api.boule_wait_end(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long boule_wait_for_file(int a, int b, double c)
    {
        try { return Api.boule_wait_for_file(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int boule_wake_signal()
    {
        try { return Api.boule_wake_signal(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void boule_want_jobs(int a, long b)
    {
        try { Api.boule_want_jobs(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_warn(long a, int b)
    {
        try { Api.boule_warn(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void boule_write_bytes(long a, long b, long c)
    {
        try { Api.boule_write_bytes(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_Array(long a)
    {
        try { return Api.rb_Array(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_Float(long a)
    {
        try { return Api.rb_Float(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_Hash(long a)
    {
        try { return Api.rb_Hash(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_Integer(long a)
    {
        try { return Api.rb_Integer(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_Rational(long a, long b)
    {
        try { return Api.rb_Rational(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_String(long a)
    {
        try { return Api.rb_String(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_absint_singlebit_p(long a)
    {
        try { return Api.rb_absint_singlebit_p(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_absint_size(long a, long b)
    {
        try { return Api.rb_absint_size(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_alloc_tmp_buffer(long a, long b)
    {
        try { return Api.rb_alloc_tmp_buffer(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_alloc_tmp_buffer_with_count(long a, long b, long c)
    {
        try { return Api.rb_alloc_tmp_buffer_with_count(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_any_to_s(long a)
    {
        try { return Api.rb_any_to_s(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_apply(long a, long b, long c)
    {
        try { return Api.rb_apply(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_cat(long a, long b, long c)
    {
        try { return Api.rb_ary_cat(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_clear(long a)
    {
        try { return Api.rb_ary_clear(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_concat(long a, long b)
    {
        try { return Api.rb_ary_concat(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_delete_at(long a, long b)
    {
        try { return Api.rb_ary_delete_at(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_dup(long a)
    {
        try { return Api.rb_ary_dup(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_entry(long a, long b)
    {
        try { return Api.rb_ary_entry(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_includes(long a, long b)
    {
        try { return Api.rb_ary_includes(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_join(long a, long b)
    {
        try { return Api.rb_ary_join(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_new_capa(long a)
    {
        try { return Api.rb_ary_new_capa(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_new_from_values(long a, long b)
    {
        try { return Api.rb_ary_new_from_values(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_pop(long a)
    {
        try { return Api.rb_ary_pop(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_push(long a, long b)
    {
        try { return Api.rb_ary_push(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_replace(long a, long b)
    {
        try { return Api.rb_ary_replace(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_resize(long a, long b)
    {
        try { return Api.rb_ary_resize(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_reverse(long a)
    {
        try { return Api.rb_ary_reverse(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_shift(long a)
    {
        try { return Api.rb_ary_shift(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_ary_store(long a, long b, long c)
    {
        try { Api.rb_ary_store(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_subseq(long a, long b, long c)
    {
        try { return Api.rb_ary_subseq(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ary_unshift(long a, long b)
    {
        try { return Api.rb_ary_unshift(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_assoc_new(long a, long b)
    {
        try { return Api.rb_assoc_new(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_backref_get()
    {
        try { return Api.rb_backref_get(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_backref_set(long a)
    {
        try { Api.rb_backref_set(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_big2ll(long a)
    {
        try { return Api.rb_big2ll(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_big2str(long a, int b)
    {
        try { return Api.rb_big2str(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_big2ull(long a)
    {
        try { return Api.rb_big2ull(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_big_cmp(long a, long b)
    {
        try { return Api.rb_big_cmp(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_big_norm(long a)
    {
        try { return Api.rb_big_norm(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_big_sign(long a)
    {
        try { return Api.rb_big_sign(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_block_call(long a, long b, int c, long d, long e, long f)
    {
        try { return Api.rb_block_call(a, b, c, d, e, f); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_block_call_kw(long a, long b, int c, long d, long e, long f, int g)
    {
        try { return Api.rb_block_call_kw(a, b, c, d, e, f, g); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_block_given_p()
    {
        try { return Api.rb_block_given_p(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_block_lambda()
    {
        try { return Api.rb_block_lambda(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_block_proc()
    {
        try { return Api.rb_block_proc(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_call_super(int a, long b)
    {
        try { return Api.rb_call_super(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_call_super_kw(int a, long b, int c)
    {
        try { return Api.rb_call_super_kw(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_catch(long a, long b, long c)
    {
        try { return Api.rb_catch(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_catch_obj(long a, long b, long c)
    {
        try { return Api.rb_catch_obj(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_check_array_type(long a)
    {
        try { return Api.rb_check_array_type(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_check_convert_type(long a, int b, long c, long d)
    {
        try { return Api.rb_check_convert_type(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_check_funcall(long a, long b, int c, long d)
    {
        try { return Api.rb_check_funcall(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_check_hash_type(long a)
    {
        try { return Api.rb_check_hash_type(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_check_string_type(long a)
    {
        try { return Api.rb_check_string_type(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_check_type(long a, int b)
    {
        try { Api.rb_check_type(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_check_typeddata(long a, long b)
    {
        try { return Api.rb_check_typeddata(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class2name(long a)
    {
        try { return Api.rb_class2name(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_inherited_p(long a, long b)
    {
        try { return Api.rb_class_inherited_p(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_name(long a)
    {
        try { return Api.rb_class_name(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_new(long a)
    {
        try { return Api.rb_class_new(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_new_instance(int a, long b, long c)
    {
        try { return Api.rb_class_new_instance(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_new_instance_kw(int a, long b, long c, int d)
    {
        try { return Api.rb_class_new_instance_kw(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_of(long a)
    {
        try { return Api.rb_class_of(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_class_path(long a)
    {
        try { return Api.rb_class_path(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_const_defined(long a, long b)
    {
        try { return Api.rb_const_defined(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_const_defined_at(long a, long b)
    {
        try { return Api.rb_const_defined_at(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_const_get(long a, long b)
    {
        try { return Api.rb_const_get(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_const_get_at(long a, long b)
    {
        try { return Api.rb_const_get_at(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_const_set(long a, long b, long c)
    {
        try { Api.rb_const_set(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_convert_type(long a, int b, long c, long d)
    {
        try { return Api.rb_convert_type(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_copy_generic_ivar(long a, long b)
    {
        try { Api.rb_copy_generic_ivar(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_cstr2inum(long a, int b)
    {
        try { return Api.rb_cstr2inum(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static double rb_cstr_to_dbl(long a, int b)
    {
        try { return Api.rb_cstr_to_dbl(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_cstr_to_inum(long a, int b, int c)
    {
        try { return Api.rb_cstr_to_inum(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_current_receiver()
    {
        try { return Api.rb_current_receiver(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_cvar_defined(long a, long b)
    {
        try { return Api.rb_cvar_defined(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_cvar_get(long a, long b)
    {
        try { return Api.rb_cvar_get(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_cvar_set(long a, long b, long c)
    {
        try { Api.rb_cvar_set(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_data_object_wrap(long a, long b, long c, long d)
    {
        try { return Api.rb_data_object_wrap(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_data_object_zalloc(long a, long b, long c, long d)
    {
        try { return Api.rb_data_object_zalloc(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_data_typed_object_wrap(long a, long b, long c)
    {
        try { return Api.rb_data_typed_object_wrap(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_data_typed_object_zalloc(long a, long b, long c)
    {
        try { return Api.rb_data_typed_object_zalloc(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_define_alias(long a, long b, long c)
    {
        try { Api.rb_define_alias(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_define_alloc_func(long a, long b)
    {
        try { Api.rb_define_alloc_func(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_define_class(long a, long b)
    {
        try { return Api.rb_define_class(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_define_class_under(long a, long b, long c)
    {
        try { return Api.rb_define_class_under(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_define_const(long a, long b, long c)
    {
        try { Api.rb_define_const(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_define_module(long a)
    {
        try { return Api.rb_define_module(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_define_module_under(long a, long b)
    {
        try { return Api.rb_define_module_under(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_during_gc()
    {
        try { return Api.rb_during_gc(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_econv_prepare_options(long a, long b, int c)
    {
        try { return Api.rb_econv_prepare_options(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_enc_associate_index(long a, int b)
    {
        try { return Api.rb_enc_associate_index(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_enc_find_index(long a)
    {
        try { return Api.rb_enc_find_index(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_enc_get_index(long a)
    {
        try { return Api.rb_enc_get_index(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_enc_set_index(long a, int b)
    {
        try { Api.rb_enc_set_index(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int rb_enc_str_asciionly_p(long a)
    {
        try { return Api.rb_enc_str_asciionly_p(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_enc_str_coderange(long a)
    {
        try { return Api.rb_enc_str_coderange(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ensure(long a, long b, long c, long d)
    {
        try { return Api.rb_ensure(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_enumeratorize(long a, long b, int c, long d)
    {
        try { return Api.rb_enumeratorize(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_enumeratorize_with_size(long a, long b, int c, long d, long e)
    {
        try { return Api.rb_enumeratorize_with_size(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_errinfo()
    {
        try { return Api.rb_errinfo(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_error_arity(int a, int b, int c)
    {
        try { Api.rb_error_arity(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_error_frozen_object(long a)
    {
        try { Api.rb_error_frozen_object(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_exc_new_str(long a, long b)
    {
        try { return Api.rb_exc_new_str(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_exc_raise(long a)
    {
        try { Api.rb_exc_raise(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_ext_resolve_symbol(long a, long b)
    {
        try { return Api.rb_ext_resolve_symbol(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_f_sprintf(int a, long b)
    {
        try { return Api.rb_f_sprintf(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_fiber_current()
    {
        try { return Api.rb_fiber_current(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_filesystem_encindex()
    {
        try { return Api.rb_filesystem_encindex(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_float_new(double a)
    {
        try { return Api.rb_float_new(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_float_new_in_heap(double a)
    {
        try { return Api.rb_float_new_in_heap(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static double rb_float_value(long a)
    {
        try { return Api.rb_float_value(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_frame_this_func()
    {
        try { return Api.rb_frame_this_func(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_free_tmp_buffer(long a)
    {
        try { Api.rb_free_tmp_buffer(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_funcall_with_block(long a, long b, int c, long d, long e)
    {
        try { return Api.rb_funcall_with_block(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_funcallv(long a, long b, int c, long d)
    {
        try { return Api.rb_funcallv(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_funcallv_kw(long a, long b, int c, long d, int e)
    {
        try { return Api.rb_funcallv_kw(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_funcallv_public(long a, long b, int c, long d)
    {
        try { return Api.rb_funcallv_public(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_adjust_memory_usage(long a)
    {
        try { Api.rb_gc_adjust_memory_usage(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_copy_finalizer(long a, long b)
    {
        try { Api.rb_gc_copy_finalizer(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_gc_location(long a)
    {
        try { return Api.rb_gc_location(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_mark(long a)
    {
        try { Api.rb_gc_mark(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_mark_maybe(long a)
    {
        try { Api.rb_gc_mark_maybe(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_mark_movable(long a)
    {
        try { Api.rb_gc_mark_movable(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_register_address(long a)
    {
        try { Api.rb_gc_register_address(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_register_mark_object(long a)
    {
        try { Api.rb_gc_register_mark_object(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_unregister_address(long a)
    {
        try { Api.rb_gc_unregister_address(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_writebarrier(long a, long b)
    {
        try { Api.rb_gc_writebarrier(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_gc_writebarrier_unprotect(long a)
    {
        try { Api.rb_gc_writebarrier_unprotect(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_get_alloc_func(long a)
    {
        try { return Api.rb_get_alloc_func(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_get_path(long a)
    {
        try { return Api.rb_get_path(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_global_variable(long a)
    {
        try { Api.rb_global_variable(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_gv_get(long a)
    {
        try { return Api.rb_gv_get(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_gv_set(long a, long b)
    {
        try { return Api.rb_gv_set(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash(long a)
    {
        try { return Api.rb_hash(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_aref(long a, long b)
    {
        try { return Api.rb_hash_aref(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_aset(long a, long b, long c)
    {
        try { return Api.rb_hash_aset(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_hash_bulk_insert(long a, long b, long c)
    {
        try { Api.rb_hash_bulk_insert(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_clear(long a)
    {
        try { return Api.rb_hash_clear(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_delete(long a, long b)
    {
        try { return Api.rb_hash_delete(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_dup(long a)
    {
        try { return Api.rb_hash_dup(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_hash_foreach(long a, long b, long c)
    {
        try { Api.rb_hash_foreach(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_freeze(long a)
    {
        try { return Api.rb_hash_freeze(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_lookup(long a, long b)
    {
        try { return Api.rb_hash_lookup(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_lookup2(long a, long b, long c)
    {
        try { return Api.rb_hash_lookup2(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_new()
    {
        try { return Api.rb_hash_new(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_new_capa(long a)
    {
        try { return Api.rb_hash_new_capa(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_set_ifnone(long a, long b)
    {
        try { return Api.rb_hash_set_ifnone(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_size(long a)
    {
        try { return Api.rb_hash_size(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_hash_size_num(long a)
    {
        try { return Api.rb_hash_size_num(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_id2name(long a)
    {
        try { return Api.rb_id2name(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_id2str(long a)
    {
        try { return Api.rb_id2str(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_id2sym(long a)
    {
        try { return Api.rb_id2sym(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_include_module(long a, long b)
    {
        try { Api.rb_include_module(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_inspect(long a)
    {
        try { return Api.rb_inspect(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_int2big(long a)
    {
        try { return Api.rb_int2big(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_int2inum(long a)
    {
        try { return Api.rb_int2inum(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_int_positive_pow(long a, long b)
    {
        try { return Api.rb_int_positive_pow(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_integer_pack(long a, long b, long c, long d, long e, int f)
    {
        try { return Api.rb_integer_pack(a, b, c, d, e, f); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_integer_unpack(long a, long b, long c, long d, int e)
    {
        try { return Api.rb_integer_unpack(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_intern2(long a, long b)
    {
        try { return Api.rb_intern2(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_internal_thread_specific_get(long a, int b)
    {
        try { return Api.rb_internal_thread_specific_get(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_internal_thread_specific_key_create()
    {
        try { return Api.rb_internal_thread_specific_key_create(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_internal_thread_specific_set(long a, int b, long c)
    {
        try { Api.rb_internal_thread_specific_set(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_io_closed_p(long a)
    {
        try { return Api.rb_io_closed_p(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_io_descriptor(long a)
    {
        try { return Api.rb_io_descriptor(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_flush(long a)
    {
        try { return Api.rb_io_flush(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_print(int a, long b, long c)
    {
        try { return Api.rb_io_print(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_puts(int a, long b, long c)
    {
        try { return Api.rb_io_puts(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_timeout(long a)
    {
        try { return Api.rb_io_timeout(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_wait(long a, long b, long c)
    {
        try { return Api.rb_io_wait(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_io_write(long a, long b)
    {
        try { return Api.rb_io_write(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_iter_break()
    {
        try { Api.rb_iter_break(); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_iter_break_value(long a)
    {
        try { Api.rb_iter_break_value(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_iv_get(long a, long b)
    {
        try { return Api.rb_iv_get(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_iv_set(long a, long b, long c)
    {
        try { return Api.rb_iv_set(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ivar_defined(long a, long b)
    {
        try { return Api.rb_ivar_defined(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ivar_get(long a, long b)
    {
        try { return Api.rb_ivar_get(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ivar_set(long a, long b, long c)
    {
        try { return Api.rb_ivar_set(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_jump_tag(int a)
    {
        try { Api.rb_jump_tag(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int rb_keyword_given_p()
    {
        try { return Api.rb_keyword_given_p(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_last_status_set(int a, int b)
    {
        try { Api.rb_last_status_set(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_lastline_get()
    {
        try { return Api.rb_lastline_get(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_lastline_set(long a)
    {
        try { Api.rb_lastline_set(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_ll2inum(long a)
    {
        try { return Api.rb_ll2inum(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_locale_encindex()
    {
        try { return Api.rb_locale_encindex(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_marshal_define_compat(long a, long b, long c, long d)
    {
        try { Api.rb_marshal_define_compat(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_marshal_dump(long a, long b)
    {
        try { return Api.rb_marshal_dump(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_marshal_load(long a)
    {
        try { return Api.rb_marshal_load(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_match_busy(long a)
    {
        try { Api.rb_match_busy(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_memhash(long a, long b)
    {
        try { return Api.rb_memhash(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_method_basic_definition_p(long a, long b)
    {
        try { return Api.rb_method_basic_definition_p(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_method_boundp(long a, long b, int c)
    {
        try { return Api.rb_method_boundp(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_mod_ancestors(long a)
    {
        try { return Api.rb_mod_ancestors(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_mod_name(long a)
    {
        try { return Api.rb_mod_name(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_module_new()
    {
        try { return Api.rb_module_new(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static double rb_num2dbl(long a)
    {
        try { return Api.rb_num2dbl(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2int(long a)
    {
        try { return Api.rb_num2int(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2ll(long a)
    {
        try { return Api.rb_num2ll(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2long(long a)
    {
        try { return Api.rb_num2long(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2uint(long a)
    {
        try { return Api.rb_num2uint(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2ull(long a)
    {
        try { return Api.rb_num2ull(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_num2ulong(long a)
    {
        try { return Api.rb_num2ulong(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_alloc(long a)
    {
        try { return Api.rb_obj_alloc(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_as_string(long a)
    {
        try { return Api.rb_obj_as_string(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_obj_call_init(long a, int b, long c)
    {
        try { Api.rb_obj_call_init(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_obj_call_init_kw(long a, int b, long c, int d)
    {
        try { Api.rb_obj_call_init_kw(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_class(long a)
    {
        try { return Api.rb_obj_class(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_classname(long a)
    {
        try { return Api.rb_obj_classname(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_clone(long a)
    {
        try { return Api.rb_obj_clone(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_dup(long a)
    {
        try { return Api.rb_obj_dup(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_freeze(long a)
    {
        try { return Api.rb_obj_freeze(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_obj_freeze_inline(long a)
    {
        try { Api.rb_obj_freeze_inline(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_frozen_p(long a)
    {
        try { return Api.rb_obj_frozen_p(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_hide(long a)
    {
        try { return Api.rb_obj_hide(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_instance_variables(long a)
    {
        try { return Api.rb_obj_instance_variables(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_is_instance_of(long a, long b)
    {
        try { return Api.rb_obj_is_instance_of(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_is_kind_of(long a, long b)
    {
        try { return Api.rb_obj_is_kind_of(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_is_proc(long a)
    {
        try { return Api.rb_obj_is_proc(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_obj_method(long a, long b)
    {
        try { return Api.rb_obj_method(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_obj_method_arity(long a, long b)
    {
        try { return Api.rb_obj_method_arity(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_obj_respond_to(long a, long b, int c)
    {
        try { return Api.rb_obj_respond_to(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_out_of_int(long a)
    {
        try { Api.rb_out_of_int(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_path2class(long a)
    {
        try { return Api.rb_path2class(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_path_to_class(long a)
    {
        try { return Api.rb_path_to_class(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_prepend_module(long a, long b)
    {
        try { Api.rb_prepend_module(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_proc_call(long a, long b)
    {
        try { return Api.rb_proc_call(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_proc_call_with_block(long a, int b, long c, long d)
    {
        try { return Api.rb_proc_call_with_block(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_proc_new(long a, long b)
    {
        try { return Api.rb_proc_new(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_profile_frames(int a, int b, long c, long d)
    {
        try { return Api.rb_profile_frames(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_profile_thread_frames(long a, int b, int c, long d, long e)
    {
        try { return Api.rb_profile_thread_frames(a, b, c, d, e); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_protect(long a, long b, long c)
    {
        try { return Api.rb_protect(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_range_values(long a, long b, long c, long d)
    {
        try { return Api.rb_range_values(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_rational_den(long a)
    {
        try { return Api.rb_rational_den(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_rational_new(long a, long b)
    {
        try { return Api.rb_rational_new(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_rational_num(long a)
    {
        try { return Api.rb_rational_num(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_refinement_new()
    {
        try { return Api.rb_refinement_new(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_reg_new_str(long a, int b)
    {
        try { return Api.rb_reg_new_str(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_reg_nth_match(int a, long b)
    {
        try { return Api.rb_reg_nth_match(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_require(long a)
    {
        try { return Api.rb_require(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_respond_to(long a, long b)
    {
        try { return Api.rb_respond_to(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_set_class_path_string(long a, long b, long c)
    {
        try { Api.rb_set_class_path_string(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_set_errinfo(long a)
    {
        try { Api.rb_set_errinfo(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_singleton_class(long a)
    {
        try { return Api.rb_singleton_class(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str2inum(long a, int b)
    {
        try { return Api.rb_str2inum(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_append(long a, long b)
    {
        try { return Api.rb_str_append(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_buf_append(long a, long b)
    {
        try { return Api.rb_str_buf_append(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_buf_new(long a)
    {
        try { return Api.rb_str_buf_new(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_capacity(long a)
    {
        try { return Api.rb_str_capacity(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_cat(long a, long b, long c)
    {
        try { return Api.rb_str_cat(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_concat(long a, long b)
    {
        try { return Api.rb_str_concat(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_drop_bytes(long a, long b)
    {
        try { return Api.rb_str_drop_bytes(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_dup(long a)
    {
        try { return Api.rb_str_dup(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_encode(long a, long b, int c, long d)
    {
        try { return Api.rb_str_encode(a, b, c, d); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_encode_ospath(long a)
    {
        try { return Api.rb_str_encode_ospath(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_equal(long a, long b)
    {
        try { return Api.rb_str_equal(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_format(int a, long b, long c)
    {
        try { return Api.rb_str_format(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_freeze(long a)
    {
        try { return Api.rb_str_freeze(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_inspect(long a)
    {
        try { return Api.rb_str_inspect(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_intern(long a)
    {
        try { return Api.rb_str_intern(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_locktmp(long a)
    {
        try { return Api.rb_str_locktmp(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_str_modify(long a)
    {
        try { Api.rb_str_modify(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_str_modify_expand(long a, long b)
    {
        try { Api.rb_str_modify_expand(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_str_new(long a, long b)
    {
        try { return Api.rb_str_new(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_new_frozen(long a)
    {
        try { return Api.rb_str_new_frozen(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_new_shared(long a)
    {
        try { return Api.rb_str_new_shared(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_new_with_class(long a, long b, long c)
    {
        try { return Api.rb_str_new_with_class(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_plus(long a, long b)
    {
        try { return Api.rb_str_plus(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_replace(long a, long b)
    {
        try { return Api.rb_str_replace(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_resize(long a, long b)
    {
        try { return Api.rb_str_resize(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_resurrect(long a)
    {
        try { return Api.rb_str_resurrect(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_str_set_len(long a, long b)
    {
        try { Api.rb_str_set_len(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_str_split(long a, long b)
    {
        try { return Api.rb_str_split(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_subseq(long a, long b, long c)
    {
        try { return Api.rb_str_subseq(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_substr(long a, long b, long c)
    {
        try { return Api.rb_str_substr(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_tmp_new(long a)
    {
        try { return Api.rb_str_tmp_new(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static double rb_str_to_dbl(long a, int b)
    {
        try { return Api.rb_str_to_dbl(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_to_interned_str(long a)
    {
        try { return Api.rb_str_to_interned_str(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_to_inum(long a, int b, int c)
    {
        try { return Api.rb_str_to_inum(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_str_unlocktmp(long a)
    {
        try { return Api.rb_str_unlocktmp(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_string_value(long a)
    {
        try { return Api.rb_string_value(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_string_value_ptr(long a)
    {
        try { return Api.rb_string_value_ptr(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_alloc(long a, long b)
    {
        try { return Api.rb_struct_alloc(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_aref(long a, long b)
    {
        try { return Api.rb_struct_aref(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_aset(long a, long b, long c)
    {
        try { return Api.rb_struct_aset(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_getmember(long a, long b)
    {
        try { return Api.rb_struct_getmember(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_members(long a)
    {
        try { return Api.rb_struct_members(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_struct_size(long a)
    {
        try { return Api.rb_struct_size(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_sym2id(long a)
    {
        try { return Api.rb_sym2id(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_sym2str(long a)
    {
        try { return Api.rb_sym2str(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_sym_to_s(long a)
    {
        try { return Api.rb_sym_to_s(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_syserr_new_str(int a, long b)
    {
        try { return Api.rb_syserr_new_str(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_thread_check_ints()
    {
        try { Api.rb_thread_check_ints(); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_thread_current()
    {
        try { return Api.rb_thread_current(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_thread_local_aref(long a, long b)
    {
        try { return Api.rb_thread_local_aref(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_thread_local_aset(long a, long b, long c)
    {
        try { return Api.rb_thread_local_aset(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_throw(long a, long b)
    {
        try { Api.rb_throw(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_throw_obj(long a, long b)
    {
        try { Api.rb_throw_obj(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int rb_to_encoding_index(long a)
    {
        try { return Api.rb_to_encoding_index(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_to_id(long a)
    {
        try { return Api.rb_to_id(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_to_int(long a)
    {
        try { return Api.rb_to_int(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_to_symbol(long a)
    {
        try { return Api.rb_to_symbol(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_typeddata_inherited_p(long a, long b)
    {
        try { return Api.rb_typeddata_inherited_p(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int rb_typeddata_is_kind_of(long a, long b)
    {
        try { return Api.rb_typeddata_is_kind_of(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_uint2big(long a)
    {
        try { return Api.rb_uint2big(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_uint2inum(long a)
    {
        try { return Api.rb_uint2inum(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_ull2inum(long a)
    {
        try { return Api.rb_ull2inum(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void rb_undef(long a, long b)
    {
        try { Api.rb_undef(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_undef_alloc_func(long a)
    {
        try { Api.rb_undef_alloc_func(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_undef_method(long a, long b)
    {
        try { Api.rb_undef_method(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static void rb_unexpected_type(long a, int b)
    {
        try { Api.rb_unexpected_type(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long rb_yield(long a)
    {
        try { return Api.rb_yield(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_yield_splat(long a)
    {
        try { return Api.rb_yield_splat(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_yield_values2(int a, long b)
    {
        try { return Api.rb_yield_values2(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long rb_yield_values_kw(int a, long b, int c)
    {
        try { return Api.rb_yield_values_kw(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void ruby_malloc_size_overflow(long a, long b)
    {
        try { Api.ruby_malloc_size_overflow(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static int ruby_native_thread_p()
    {
        try { return Api.ruby_native_thread_p(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int ruby_stack_check()
    {
        try { return Api.ruby_stack_check(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long ruby_strdup(long a)
    {
        try { return Api.ruby_strdup(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static int ruby_thread_has_gvl_p()
    {
        try { return Api.ruby_thread_has_gvl_p(); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void ruby_vm_at_exit(long a)
    {
        try { Api.ruby_vm_at_exit(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long ruby_xcalloc(long a, long b)
    {
        try { return Api.ruby_xcalloc(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static void ruby_xfree(long a)
    {
        try { Api.ruby_xfree(a); }
        catch (Exception error) { NativeExtension.Wait(error); }
    }

    [UnmanagedCallersOnly]
    static long ruby_xmalloc(long a)
    {
        try { return Api.ruby_xmalloc(a); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long ruby_xmalloc2(long a, long b)
    {
        try { return Api.ruby_xmalloc2(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long ruby_xrealloc(long a, long b)
    {
        try { return Api.ruby_xrealloc(a, b); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }

    [UnmanagedCallersOnly]
    static long ruby_xrealloc2(long a, long b, long c)
    {
        try { return Api.ruby_xrealloc2(a, b, c); }
        catch (Exception error) { NativeExtension.Wait(error); return 0; }
    }
}
