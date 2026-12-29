# What CRuby has in ext/io/console/console.c. The system calls are in Console.cs.
module Boule
  module OwnConsole
    class << self
      attr_accessor :device # for IO.console

      def opened = (device unless device&.closed?)

      def open(io_class)
        console = io_class.for_fd(IO.sysopen("/dev/tty", IO::RDWR), "r+", path: "/dev/tty")
        console.sync = true
        console
      rescue SystemCallError
        nil
      end
    end
  end
  Primitive.load_library "Console"
end

class IO
  class ConsoleMode
    VERSION = "0.8.2".freeze
    undef_method :initialize

    def raw!(min: nil, time: nil, intr: nil) = __send__(:__raw!, min, time, intr)
    def raw(min: nil, time: nil, intr: nil) = dup.__send__(:__raw!, min, time, intr)
    private :__raw!, :__cook, :__echo?, :__limits, :__set_limits, :__byte
  end

  # ---- modes. Those with a block restore what was there before.

  def raw(min: nil, time: nil, intr: nil)
    __with_mode(->(mode) { mode.raw!(min: min, time: time, intr: intr) }) { yield self }
  end

  def raw!(min: nil, time: nil, intr: nil)
    mode = console_mode
    self.console_mode = mode.raw!(min: min, time: time, intr: intr)
    self
  end

  def cooked = __with_mode(->(mode) { mode.__send__(:__cook) }) { yield self }

  def cooked!
    self.console_mode = console_mode.__send__(:__cook)
    self
  end

  def noecho = __with_mode(->(mode) { mode.echo = false }) { yield self }

  def echo=(on)
    mode = console_mode
    mode.echo = on
    self.console_mode = mode
  end

  def echo? = console_mode.__send__(:__echo?)

  # ---- input

  def getch(min: nil, time: nil, intr: nil)
    __with_mode(->(mode) { mode.raw!(min: min, time: time, intr: intr) }) { getc }
  end

  def getpass(prompt = nil)
    out = equal?($stdin) && !__two_descriptors? ? $stderr : self
    out.write(Boule::OwnConsole.check_prompt(prompt)) unless prompt.nil?
    out.flush
    line =
      begin
        __with_mode(->(mode) { mode.echo = false }) { gets("\n") }
      ensure
        out.write("\n")
      end
    line&.chomp!("\n")
    line
  end

  # ---- size and cursor

  def winsize=(size)
    size = Array(size)
    raise ArgumentError, "wrong number of arguments (given #{size.size}, expected 2 or 4)" unless size.size == 2 || size.size == 4
    __set_winsize(size[0], size[1], size[2], size[3])
  end

  def cursor=(position)
    position = Primitive.ary(position)
    raise ArgumentError, "expected 2D coordinate" unless position.size == 2
    goto(*position)
  end

  def clear_screen
    erase_screen(2)
    goto(0, 0)
  end

  unless RUBY_PLATFORM.include?("mingw") # where Console.cs has these
    # Asks the terminal, which answers with what looks like input
    def cursor
      answer = __with_mode(->(mode) { mode.raw! }) do
        write("\e[6n")
        flush
        next unless getbyte == 0x1b && getbyte == 0x5b
        numbers = [0]
        while byte = getbyte
          case byte
          when 0x30..0x39 then numbers[-1] = numbers[-1] * 10 + byte - 0x30
          when 0x3b then numbers << 0
          else break numbers if byte == 0x52
            break
          end
        end
      end
      answer.map { |n| n - 1 } if answer&.size == 2
    end

    def goto(line, column)
      write("\e[#{__position(line)};#{__position(column)}H")
      self
    end

    def goto_column(column)
      write("\e[#{__position(column)}G")
      self
    end

    def cursor_up(lines) = __move(-__distance(lines), "B", "A")
    def cursor_down(lines) = __move(__distance(lines), "B", "A")
    def cursor_left(columns) = __move(-__distance(columns), "C", "D")
    def cursor_right(columns) = __move(__distance(columns), "C", "D")

    def scroll_forward(lines) = __scroll(__distance(lines))
    def scroll_backward(lines) = __scroll(-__distance(lines))

    def erase_line(mode)
      write("\e[#{__erase_mode(mode, 2, "line")}K")
      self
    end

    def erase_screen(mode)
      write("\e[#{__erase_mode(mode, 3, "screen")}J")
      self
    end
  end

  # ---- the terminal of the program

  # Without a terminal, nil
  def self.console(name = (none = true), *args, **options)
    raise TypeError, "wrong argument type #{name.nil? || name == true || name == false ? name.inspect : name.class} (expected Symbol)" unless none || Symbol === name
    console = Boule::OwnConsole.opened
    if name == :close && args.empty? && options.empty?
      console&.close
      return Boule::OwnConsole.device = nil
    end
    unless console
      console = Boule::OwnConsole.device = Boule::OwnConsole.open(equal?(IO) ? File : self) or return
    end
    none ? console : console.__send__(name, *args, **options)
  end

  private

  # Runs the block in another mode. An IO from popen has two descriptors, each of which may be a terminal.
  def __with_mode(change)
    before = [__console_mode(false)]
    before << __console_mode(true) if __two_descriptors? || Integer === before[0]
    raise SystemCallError.new(nil, before.last) if before.all?(Integer)
    begin
      before.each_with_index do |mode, i|
        next if Integer === mode
        now = mode.dup
        change.(now)
        error = __set_console_mode(i == 1, now)
        raise SystemCallError.new(nil, error) if error != 0
      end
      yield
    ensure
      error = 0
      before.each_with_index do |mode, i|
        next if Integer === mode
        failed = __set_console_mode(i == 1, mode)
        error = failed if failed != 0
      end
      raise SystemCallError.new(nil, error) if error != 0
    end
  end

  def __move(distance, forward, back)
    if distance != 0
      write("\e[#{distance.abs}#{distance > 0 ? forward : back}")
      flush
    end
    self
  end

  def __scroll(lines)
    write("\e[#{lines.abs}#{lines > 0 ? "S" : "T"}") if lines != 0
    self
  end

  def __erase_mode(mode, most, name)
    return 0 if mode.nil?
    return mode if Integer === mode && __distance(mode).between?(0, most)
    raise ArgumentError, "wrong #{name} erase mode: #{mode}"
  end

  private :__console_mode, :__set_console_mode, :__two_descriptors?, :__set_winsize, :__position, :__distance
end

require "boule/windows_console" if RUBY_PLATFORM.include?("mingw")

if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  gem = Gem.loaded_specs["io-console"]
  require "boule/newer_console" if gem && gem.version >= Gem::Version.new("0.9")
end
