# The gem vernier first starts a thread that sends signals, and then asks for a function that Boule's C API does not have. The handler of these signals would end the process,
# as .NET cannot run there. So this raises the error before anything has started.
# RT.RequireFile runs this file after the gem's vernier/collector.rb.
if defined?(Vernier::Collector::TimeCollector)
  Vernier::Collector::TimeCollector.define_singleton_method(:new) do |*|
    raise NotImplementedError, "vernier cannot measure time in Boule, whose C API has no rb_internal_thread_add_event_hook. The gem stackprof can"
  end
end
