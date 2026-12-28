# The gem concurrent-ruby chooses its classes by RUBY_ENGINE. For an engine that it does not know, it takes a Concurrent::Map with one Mutex for everything,
# also for reading, so a block that computes a value cannot use the map: i18n, tzinfo and activesupport do that. RT.RequireFile runs this file right after
# the gem's concurrent/utility/engine.rb, before anything asks for the engine.
#
# Boule takes what the gem has for CRuby. Its classes need what CRuby promises about Array and Hash, and Boule promises the same with threads that really run
# at the same time (docs/architecture.md, "Arrays, hashes and strings shared by threads"). They do their own locking for everything that takes several steps.
# Where the gem relies on the lock that only lets one thread of CRuby run, this file has something else. After an update of the gem, look at each place that
# asks `on_cruby?`.
module Concurrent
  unless respond_to?(:on_boule?) # a version of the gem that knows Boule
    # Methods of Concurrent itself come before those that the gem extends it with
    def self.on_cruby? = true

    # The gem concurrent-ruby-ext has the atomic classes in C, for CRuby's lock. Those in Ruby use a Mutex
    def self.allow_c_extensions? = false
    def self.load_native_extensions = nil

    module Synchronization
      # The gem's own does nothing in CRuby
      barrier = Module.new do
        def full_memory_barrier = Primitive.full_barrier
      end
      # The gem's own are ordinary instance variables in CRuby. Here, a processor may delay a write, and what another thread sees may be out of order
      variables = Module.new do
        def attr_volatile(*names)
          names.flat_map do |name|
            class_eval <<~RUBY, __FILE__, __LINE__ + 1
              def #{name}
                value = @volatile_#{name}
                Primitive.read_barrier
                value
              end

              def #{name}=(value)
                Primitive.full_barrier
                @volatile_#{name} = value
                Primitive.full_barrier
              end
            RUBY
            [name, :"#{name}="]
          end
        end
      end
      # The gem opens these modules later, and what is prepended stays in front
      if Concurrent.respond_to?(:on_rbx?) # before version 1.2
        module MriAttrVolatile
          module ClassMethods; end
        end
        MriAttrVolatile.prepend(barrier)
        MriAttrVolatile::ClassMethods.prepend(variables)
      else
        module Volatile
          module ClassMethods; end
        end
        singleton_class.prepend(barrier)
        Volatile::ClassMethods.prepend(variables)
      end
    end
  end
end
