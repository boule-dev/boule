# What CRuby has in ext/objspace. The rest is in ObjectSpaces.cs.
module ObjectSpace
  Primitive.load_library "ObjectSpaces"

  # Nothing is known of any object, as it cannot be traced where one is made: that would make all programs slower
  class << self
    def trace_object_allocations_clear = nil
    def allocation_sourcefile(object) = nil
    def allocation_sourceline(object) = nil
    def allocation_class_path(object) = nil
    def allocation_method_id(object) = nil
    def allocation_generation(object) = nil
  end

  class InternalObjectWrapper
  end
end
