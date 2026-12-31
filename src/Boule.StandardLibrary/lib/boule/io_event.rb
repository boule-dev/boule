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
  end
end
