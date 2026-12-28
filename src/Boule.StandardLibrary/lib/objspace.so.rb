# What CRuby has in ext/objspace. The rest is in ObjectSpaces.cs.
module ObjectSpace
  before = singleton_methods(false)
  Primitive.load_library "ObjectSpaces"

  class << self
    def trace_object_allocations
      raise LocalJumpError, "no block given" unless block_given?
      trace_object_allocations_start
      begin
        yield
      ensure
        trace_object_allocations_stop
      end
    end

    # in CRuby this one also adds what it knows to the report of a crash
    def trace_object_allocations_debug_start = trace_object_allocations_start
  end

  # also for programs that include ObjectSpace
  (singleton_methods(false) - before).each do |name|
    define_method(name) { |*args, &block| ObjectSpace.__send__(name, *args, &block) }
    private name
  end

  class InternalObjectWrapper
  end
end
