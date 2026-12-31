# The part of the gem io-event that is in C changes from one Fiber to another inside of C, or calls blocks that do. In Boule each of these Fibers then keeps
# a thread of the system, so all this is slower than the same in Ruby, which the gem has as well. That is the default here; IO_EVENT_SELECTOR still chooses
# another selector.
# RT.RequireFile runs this file after the gem's selector.rb.
if defined?(IO::Event::Selector::Select)
  begin
    require "io/event/selector/nonblock"
  rescue LoadError # an older version
  end
  module IO::Event::Selector
    singleton_class.prepend(Module.new do
      def default(env = ENV) = env["IO_EVENT_SELECTOR"] ? super : IO::Event::Selector::Select
    end)

    # select looks whether a Fiber is ready, says that it is going to wait, and waits. In CRuby no other thread runs in between. Here one could make a
    # Fiber ready then and see nobody to wake up, so other threads always do.
    Select.prepend(Module.new do
      def select(...)
        @selecting = Thread.current
        super
      end

      def wakeup
        return true if super
        return false if Thread.current == @selecting
        @interrupt&.signal
        true
      end
    end)
  end
end
