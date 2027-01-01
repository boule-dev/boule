# CRuby's C API: what is missing

Boule has 1224 of the 1293 public functions that the headers of Ruby 4.0 declare. This is the list of the other 69. Boule has
no functions that only pretend to work. [Gems](gems.md) says which gems work.

What happens with an extension that calls one of them:

- **IL** cannot be made of it, so `boule gem install` goes on with machine code.
- **Machine code** is compiled, as in CRuby. `boule gem install` gives a warning with the names, and calling such a function is a `NotImplementedError`, so the rest of the gem can still work.
  `have_func` in an `extconf.rb` says that it is not there, so gems that can do without one do so.
- **Functions that CRuby does not have either** may belong to another extension that the program loads: see [Gems](gems.md). If nobody has one, calling it ends the program, as it does in CRuby.

## What Boule cannot do

| Functions | Why |
| --- | --- |
| `rb_debug_inspector_open`, `_backtrace_locations`, `_current_depth`, `_frame_binding_get`, `_frame_class_get`, `_frame_depth`, `_frame_iseq_get`, `_frame_self_get` | They show the variables of all methods that are running. Boule compiles these to variables of .NET, which nobody else can read. The gem `debug` works, since Boule compiles a program differently for it. |
| `rb_binding_new` | The same: the variables of the Ruby method that calls the C function are not there. Pass a `binding` as an argument. |
| `rb_internal_thread_add_event_hook`, `rb_internal_thread_remove_event_hook` | They tell when a thread gets or loses the lock of the interpreter. Boule has none: threads run Ruby code at the same time. |
| `rb_hash_tbl` | It gives the `st_table` inside of a Hash, but the Hash is a .NET object. Use `rb_hash_foreach`, `rb_hash_lookup2` and `rb_hash_size`. |
| `rb_big_new`, `rb_big_resize`, `rb_big_2comp` | They make and change the digits of an Integer in place. In .NET it cannot change. Use `rb_integer_pack` and `rb_integer_unpack`. |
| `rb_io_set_write_io` | It ties a second IO to one, for writing. In Boule a single IO reads and writes. |
| `rb_obj_setup`, `rb_singleton_class_clone`, `rb_singleton_class_attached` | They write into the memory of a new object, or do a part of what `clone` does inside. Use `rb_obj_alloc`, `rb_obj_clone` and `rb_singleton_class`. |
| `rb_load_file`, `rb_load_file_str` | They return a syntax tree of CRuby's own compiler. Use `rb_load`. |
| `rb_fiber_scheduler_current_for_threadptr` | Its argument is a private struct of CRuby. Use `rb_fiber_scheduler_current_for_thread`. |

## What makes no sense in an extension

A C program that has Ruby inside starts and ends it with these. An extension is only loaded when Boule runs already:
`ruby_cleanup`, `ruby_exec_node`, `ruby_executable_node`, `ruby_finalize`, `ruby_incpush`, `ruby_init`, `ruby_init_loadpath`, `ruby_init_stack`, `ruby_options`, `ruby_process_options`, `ruby_prog_init`,
`ruby_run_node`, `ruby_set_argv`, `ruby_setup`, `ruby_show_copyright`, `ruby_show_version`, `ruby_sig_finalize`, `ruby_stack_length`, `ruby_stop`, `ruby_sysinit` and `ruby_vm_destruct`.
A .NET program can run Ruby code with `Boule.Hosting`.

## What CRuby does not have either

The headers declare these, but the library of CRuby 4.0.10 for Linux does not export them, so an extension cannot use them there either:
`onig_capture_tree_traverse`, `onig_copyright`, `onig_get_capture_tree`, `onig_new_deluxe`, `onig_version`, `rb_check_safe_str`, `rb_class_descendants`, `rb_clear_constant_cache`,
`rb_fiber_scheduler_supports_process_wait`, `rb_fiber_scheduler_timeout_after`, `rb_fiber_scheduler_timeout_afterv`, `rb_gc_guarded_ptr_val`, `rb_gc_unprotect_logging`, `rb_mod_const_missing`, `rb_obj_set_shareable`,
`rb_scan_args_bad_format`, `rb_scan_args_length_mismatch`, `rb_sparc_flush_register_windows`, `rb_wasm_rt_start`, `ruby_close`, `ruby_getpeername`, `ruby_getsockname`, `ruby_qsort`, `ruby_shutdown`,
`st_locale_insensitive_strcasecmp` and `st_locale_insensitive_strncasecmp`.

## What is there, but not the same

- `onig_*` know only Ruby's syntax. Another `OnigSyntaxType`, or an option such as `ONIG_OPTION_NOTBOL`, gives `ONIG_NO_SUPPORT_CONFIG`.
- Memory views: an extension that is IL sees only its own, not those of other extensions. With machine code all see each other's.
- There are no events for new objects, so profilers count no allocations.
