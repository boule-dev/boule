# What boule/newer_console.rb needs on Windows.
Boule::OwnConsole.define_newer
class IO
  module Console
    module Windows
      Boule::OwnConsole::KEYS.each { |name, number| const_set("VK_#{name}", number) }
      RIGHT_ALT_PRESSED = 0x1
      LEFT_ALT_PRESSED = 0x2
      RIGHT_CTRL_PRESSED = 0x4
      LEFT_CTRL_PRESSED = 0x8
      SHIFT_PRESSED = 0x10
      NUMLOCK_ON = 0x20
      SCROLLLOCK_ON = 0x40
      CAPSLOCK_ON = 0x80
      ENHANCED_KEY = 0x100
    end
  end

  class ConsoleMode
    def min = nil
    def time = nil
  end

  def input_pending? = tty?(nil) ? __key_pending? : wait(READABLE, 0) ? true : false

  # What was typed and done with the mouse and the window, as Hashes. Waits for the first event.
  def console_input_events(max = nil, timeout: nil)
    max = max.nil? ? 1 : Primitive.int(max)
    raise ArgumentError, "max_events must be positive" if max == 0
    limit = timeout && Process.clock_gettime(Process::CLOCK_MONOTONIC) + timeout
    while (events = __console_events(max)).empty?
      left = limit && limit - Process.clock_gettime(Process::CLOCK_MONOTONIC)
      return events if left && left <= 0
      sleep(left ? left.clamp(0, 0.01) : 0.01)
    end
    events.map do |kind, first, *others|
      case kind
      when 1
        names = %i[repeat_count virtual_key_code virtual_scan_code unicode_char control_key_state]
        { type: :key, key_down: first != 0, **names.zip(others).to_h }
      when 2 then { type: :mouse, position: [first, others[0]], button_state: others[1], control_key_state: others[2], event_flags: others[3] }
      when 4 then { type: :window_buffer_size, size: [first, others[0]] }
      when 8 then { type: :menu, command_id: first }
      when 16 then { type: :focus, set_focus: first != 0 }
      else { type: kind }
      end
    end
  end

  prepend(Module.new do
    # Terminals of Cygwin and MSYS2 are pipes, so Windows does not know them as terminals.
    def tty?(*types)
      pipes = %i[cygwin msys]
      others = types - pipes
      return true if (types.empty? || !others.empty?) && super(*others)
      asked = types.include?(:any) ? pipes : pipes & types
      asked.any? && /\A\\(#{asked.join("|")})-.*-pty/.match?(__pipe_name)
    end
    alias_method :isatty, :tty?
  end)

  private :__key_pending?, :__console_events, :__pipe_name
end
