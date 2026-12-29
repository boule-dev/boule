# What io-console 0.9 added. io/console loads this if the program uses such a version of the gem, whose C part Boule replaces.
Boule::OwnConsole.become_newer
class IO
  module Console
    Mode = ConsoleMode
    VERSION = Gem.loaded_specs["io-console"].version.to_s.freeze
  end

  class ConsoleMode
    remove_const :VERSION
    VERSION = Console::VERSION

    def echo? = __echo?
    alias echo echo?

    # The bytes and seconds of a read, see IO#raw. More than fits becomes the most that does, and so does a negative number.
    def min = __limits[0]
    def time = Rational(__limits[1], 10)

    def min=(bytes)
      __set_limits(__byte(bytes || 1), __limits[1])
    end

    def time=(seconds)
      __set_limits(__limits[0], __byte((seconds || 0) * 10))
    end

    def raw!(min: nil, time: nil, intr: nil)
      __raw!(min && __byte(min), time && Rational(__byte(time * 10), 10), intr)
    end
    def raw(...) = dup.raw!(...)
  end
  deprecate_constant :ConsoleMode
  Console::Mode.deprecate_constant :VERSION

  # Whether there is something to read without waiting
  def input_pending? = wait(READABLE, 0) ? true : false

  def hide_cursor
    write("\e[?25l")
    self
  end

  def show_cursor
    write("\e[?25h")
    self
  end

  # Ruby code cannot write the name platform_tty, which CRuby gives to this module
  prepend(Module.new do
    def tty?(*types)
      types.each do |type|
        next if type.nil? || type == :any
        raise TypeError, "wrong argument type #{type.class} (expected Symbol)" unless Symbol === type
        raise ArgumentError, "unknown tty type: #{type.inspect}"
      end
      super()
    end
    alias_method :isatty, :tty?
  end)
end

require "boule/newer_windows_console" if RUBY_PLATFORM.include?("mingw")
