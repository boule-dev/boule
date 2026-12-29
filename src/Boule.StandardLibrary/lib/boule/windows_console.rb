# The parts of io/console that are different on Windows. The rest is in io/console.so.rb, and the calls of the system are in WindowsConsoleMethods.cs.
module Boule
  module OwnConsole
    # The names of keys without VK_, and their numbers
    KEYS = <<~KEYS.split.to_h { |key| name, number = key.split("="); [name, number.hex] }.freeze
      LBUTTON=1 RBUTTON=2 CANCEL=3 MBUTTON=4 XBUTTON1=5 XBUTTON2=6 BACK=8 TAB=9 CLEAR=C RETURN=D SHIFT=10 CONTROL=11 MENU=12 PAUSE=13 CAPITAL=14 KANA=15
      HANGEUL=15 HANGUL=15 JUNJA=17 FINAL=18 HANJA=19 KANJI=19 ESCAPE=1B CONVERT=1C NONCONVERT=1D ACCEPT=1E MODECHANGE=1F SPACE=20 PRIOR=21 NEXT=22 END=23
      HOME=24 LEFT=25 UP=26 RIGHT=27 DOWN=28 SELECT=29 PRINT=2A EXECUTE=2B SNAPSHOT=2C INSERT=2D DELETE=2E HELP=2F LWIN=5B RWIN=5C APPS=5D SLEEP=5F
      NUMPAD0=60 NUMPAD1=61 NUMPAD2=62 NUMPAD3=63 NUMPAD4=64 NUMPAD5=65 NUMPAD6=66 NUMPAD7=67 NUMPAD8=68 NUMPAD9=69 MULTIPLY=6A ADD=6B SEPARATOR=6C
      SUBTRACT=6D DECIMAL=6E DIVIDE=6F F1=70 F2=71 F3=72 F4=73 F5=74 F6=75 F7=76 F8=77 F9=78 F10=79 F11=7A F12=7B F13=7C F14=7D F15=7E F16=7F F17=80 F18=81
      F19=82 F20=83 F21=84 F22=85 F23=86 F24=87 NUMLOCK=90 SCROLL=91 OEM_NEC_EQUAL=92 OEM_FJ_JISHO=92 OEM_FJ_MASSHOU=93 OEM_FJ_TOUROKU=94 OEM_FJ_LOYA=95
      OEM_FJ_ROYA=96 LSHIFT=A0 RSHIFT=A1 LCONTROL=A2 RCONTROL=A3 LMENU=A4 RMENU=A5 BROWSER_BACK=A6 BROWSER_FORWARD=A7 BROWSER_REFRESH=A8 BROWSER_STOP=A9
      BROWSER_SEARCH=AA BROWSER_FAVORITES=AB BROWSER_HOME=AC VOLUME_MUTE=AD VOLUME_DOWN=AE VOLUME_UP=AF MEDIA_NEXT_TRACK=B0 MEDIA_PREV_TRACK=B1
      MEDIA_STOP=B2 MEDIA_PLAY_PAUSE=B3 LAUNCH_MAIL=B4 LAUNCH_MEDIA_SELECT=B5 LAUNCH_APP1=B6 LAUNCH_APP2=B7 OEM_1=BA OEM_PLUS=BB OEM_COMMA=BC OEM_MINUS=BD
      OEM_PERIOD=BE OEM_2=BF OEM_3=C0 OEM_4=DB OEM_5=DC OEM_6=DD OEM_7=DE OEM_8=DF OEM_AX=E1 OEM_102=E2 ICO_HELP=E3 ICO_00=E4 PROCESSKEY=E5 ICO_CLEAR=E6
      PACKET=E7 OEM_RESET=E9 OEM_JUMP=EA OEM_PA1=EB OEM_PA2=EC OEM_PA3=ED OEM_WSCTRL=EE OEM_CUSEL=EF OEM_ATTN=F0 OEM_FINISH=F1 OEM_COPY=F2 OEM_AUTO=F3
      OEM_ENLW=F4 OEM_BACKTAB=F5 ATTN=F6 CRSEL=F7 EXSEL=F8 EREOF=F9 PLAY=FA ZOOM=FB NONAME=FC PA1=FD OEM_CLEAR=FE
    KEYS
  end
end

class IO
  # Like CRuby, this always asks the console of the program, whatever this IO is.
  def getch(min: nil, time: nil, intr: nil)
    ConsoleMode.allocate.raw!(min: min, time: time, intr: intr) # checks the types
    unless min.nil? && time.nil? && intr.nil?
      min = min.nil? ? 1 : Primitive.int(min)
      tenths = time.nil? ? 0 : Primitive.int(time * 10)
      warn("min option larger than 1 ignored", uplevel: 0) if $VERBOSE && min != 1 && (min != 0 || tenths == 0)
      if intr
        return unless wait(READABLE, tenths == 0 ? nil : tenths / 10r)
      elsif tenths != 0 && $VERBOSE
        warn("Non-zero vtime option ignored if intr flag is unset", uplevel: 0)
      end
    end
    first, second = __getwch
    if second
      [first, *(second < 256 ? [second] : [second & 255, second >> 8])].pack("C*")
    elsif first
      key = [first].pack("U")
      begin
        key.encode(Encoding.default_external)
      rescue EncodingError # it does not have this character
        key
      end
    end
  end

  def pressed?(key)
    unless Integer === key
      key = Symbol === key ? key.name : Primitive.str(key)
      number = Boule::OwnConsole::KEYS[key.upcase] or raise ArgumentError, "unknown virtual key code: #{key}"
      key = number
    end
    __pressed?(key)
  end

  def check_winsize_changed
    until (changed = __pass_event).nil?
      yield if changed
    end
    self
  end

  private :__getwch, :__pressed?, :__pass_event
end
