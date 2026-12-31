# Date and DateTime. The calendar, strftime and _strptime are in Date.cs, DateFormat.cs and DateReader.cs, and what _parse and the
# like do is in boule/date_parser.rb. It follows date_core.c.
Primitive.load_library "Date"
module Boule
  autoload :DateParser, "boule/date_parser"
end

class Date
  class Error < ArgumentError
  end

  ITALY = 2299161 # the day of the change from the Julian to the Gregorian calendar
  ENGLAND = 2361222
  JULIAN = Float::INFINITY
  GREGORIAN = -Float::INFINITY

  MONTHNAMES = [nil, "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"]
  ABBR_MONTHNAMES = [nil, "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
  DAYNAMES = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]
  ABBR_DAYNAMES = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"]
  [MONTHNAMES, ABBR_MONTHNAMES, DAYNAMES, ABBR_DAYNAMES].each { |names| names.each { |name| name&.force_encoding("US-ASCII")&.freeze }.freeze }

  class << self
    def jd(jd = 0, start = ITALY)
      start = __start(start)
      jd, rest = __whole(jd, "jd")
      __later(__new(jd, 0, 0, 0, start), rest)
    end

    def ordinal(year = -4712, yday = 1, start = ITALY)
      start = __start(start)
      yday, rest = __whole(yday, "yday")
      __later(__new(__ordinal(__number(year, "year"), yday, start) || __invalid, 0, 0, 0, start), rest)
    end

    def civil(year = -4712, month = 1, day = 1, start = ITALY)
      usual = __try_civil(year, month, day, start) and return usual
      start = __start(start)
      day, rest = __whole(day, "day")
      month = __number(month, "month")
      __later(__new(__civil(__number(year, "year"), month, day, start) || __invalid, 0, 0, 0, start), rest)
    end

    def commercial(cwyear = -4712, cweek = 1, cwday = 1, start = ITALY)
      start = __start(start)
      cwday, rest = __whole(cwday, "cwday")
      cweek = __number(cweek, "cweek")
      __later(__new(__commercial(__number(cwyear, "year"), cweek, cwday, start) || __invalid, 0, 0, 0, start), rest)
    end

    def today(start = ITALY)
      now = Time.now
      __new(__civil(now.year, now.month, now.day, GREGORIAN), 0, 0, 0, __start(start))
    end

    def valid_jd?(jd, start = ITALY) = Numeric === jd

    def valid_civil?(year, month, day, start = ITALY)
      return false unless Numeric === year && Numeric === month && Numeric === day
      !!__civil(year, month, day, __start(start))
    end
    alias valid_date? valid_civil?

    def valid_ordinal?(year, yday, start = ITALY)
      return false unless Numeric === year && Numeric === yday
      !!__ordinal(year, yday, __start(start))
    end

    def valid_commercial?(cwyear, cweek, cwday, start = ITALY)
      return false unless Numeric === cwyear && Numeric === cweek && Numeric === cwday
      !!__commercial(cwyear, cweek, cwday, __start(start))
    end

    def julian_leap?(year) = __number(year, "year") % 4 == 0
    def gregorian_leap?(year) = __number(year, "year") % 4 == 0 && year % 100 != 0 || year % 400 == 0
    alias leap? gregorian_leap?

    def _strptime(string, format = "%F") = __strptime(string, format)
    def _parse(string, comp = true, limit: 128) = Boule::DateParser.parse(__text(string, limit), comp)
    def _iso8601(string, limit: 128) = string.nil? ? {} : Boule::DateParser.iso8601(__text(string, limit))
    def _rfc3339(string, limit: 128) = string.nil? ? {} : Boule::DateParser.rfc3339(__text(string, limit))
    def _xmlschema(string, limit: 128) = string.nil? ? {} : Boule::DateParser.xmlschema(__text(string, limit))
    def _rfc2822(string, limit: 128) = string.nil? ? {} : Boule::DateParser.rfc2822(__text(string, limit))
    def _httpdate(string, limit: 128) = string.nil? ? {} : Boule::DateParser.httpdate(__text(string, limit))
    def _jisx0301(string, limit: 128) = string.nil? ? {} : Boule::DateParser.jisx0301(__text(string, limit))
    alias _rfc822 _rfc2822

    def strptime(string = "-4712-01-01", format = "%F", start = ITALY) = __from(_strptime(string, format), start)
    def parse(string = "-4712-01-01", comp = true, start = ITALY, limit: 128) = __from(_parse(string, comp, limit:), start)
    def iso8601(string = "-4712-01-01", start = ITALY, limit: 128) = __from(_iso8601(string, limit:), start)
    def rfc3339(string = "-4712-01-01T00:00:00+00:00", start = ITALY, limit: 128) = __from(_rfc3339(string, limit:), start)
    def xmlschema(string = "-4712-01-01", start = ITALY, limit: 128) = __from(_xmlschema(string, limit:), start)
    def rfc2822(string = "Mon, 1 Jan -4712 00:00:00 +0000", start = ITALY, limit: 128) = __from(_rfc2822(string, limit:), start)
    def httpdate(string = "Mon, 01 Jan -4712 00:00:00 GMT", start = ITALY, limit: 128) = __from(_httpdate(string, limit:), start)
    def jisx0301(string = "-4712-01-01", start = ITALY, limit: 128) = __from(_jisx0301(string, limit:), start)
    alias rfc822 rfc2822

    def _load(data) = allocate.marshal_load(Marshal.load(data))

    private

    def __invalid = raise(Error, "invalid date")

    def __number(value, name)
      raise TypeError, "invalid #{name} (not numeric)" unless Numeric === value
      value
    end

    # The number without its fraction, and the fraction.
    def __whole(value, name)
      return value, 0 if Integer === __number(value, name)
      return value.to_i, 0 if value == value.round
      [value.div(1), value % 1]
    end

    def __later(date, days) = days == 0 ? date : date + days

    def __text(string, limit)
      string = Primitive.str(string)
      if limit && string.bytesize > (limit = Primitive.int(limit))
        raise ArgumentError, "string length (#{string.bytesize}) exceeds the limit #{limit}"
      end
      raise ArgumentError, "string should have ASCII compatible encoding" unless string.encoding.ascii_compatible?
      string
    end

    # Makes a date from what the methods with an underscore return.
    def __from(parts, start)
      start = __start(start)
      __invalid unless parts
      __new(__day_of(parts, start), 0, 0, 0, start)
    end

    def __day_of(parts, start)
      if !parts[:jd] && !parts[:yday] && parts[:year] && parts[:mon] && parts[:mday]
        return __civil(parts[:year], parts[:mon], parts[:mday], start) || __invalid
      end
      __split_seconds(parts)
      __complete(parts)
      __find_day(parts, start) || __invalid
    end

    def __split_seconds(parts)
      seconds = parts.delete(:seconds) or return
      seconds += parts[:offset] if parts[:offset]
      days, seconds = seconds.divmod(86400)
      parts[:jd] = 2440588 + days
      parts[:hour], seconds = seconds.divmod(3600)
      parts[:min], seconds = seconds.divmod(60)
      parts[:sec], parts[:sec_fraction] = seconds.divmod(1)
    end

    TIME = [:hour, :min, :sec]
    # What makes up a date, and what the parts are if they are missing after the first one that is there.
    WAYS = [
      [:time, TIME],
      [nil, [:jd]],
      [:ordinal, [:year, :yday, *TIME], {yday: 1}],
      [:civil, [:year, :mon, :mday, *TIME], {mon: 1, mday: 1}],
      [:commercial, [:cwyear, :cweek, :cwday, *TIME], {cweek: 1, cwday: 1}],
      [:wday, [:wday, *TIME]],
      [:wnum0, [:year, :wnum0, :wday, *TIME], {wnum0: 0, wday: 0}],
      [:wnum1, [:year, :wnum1, :wday, *TIME], {wnum1: 0, wday: 1}],
      [nil, [:cwyear, :cweek, :wday, *TIME]],
      [nil, [:year, :wnum0, :cwday, *TIME]],
      [nil, [:year, :wnum1, :cwday, *TIME]],
    ]
    private_constant :TIME, :WAYS

    # Takes the way of writing a date that most parts belong to. Larger units that are missing are those of today.
    def __complete(parts)
      way, names, defaults = WAYS.max_by.with_index { |(_, names), i| [names.count { |name| parts[name] }, -i] }
      count = names.count { |name| parts[name] }
      way = nil if count == 0
      if way && count < names.length
        case way
        when :time
          parts[:jd] ||= Date.today.jd if self <= DateTime
        when :wday
          today = Date.today
          parts[:jd] = (today - today.wday + parts[:wday]).jd
        when :ordinal
          parts[:year] ||= Date.today.year
          parts[:yday] ||= 1
        else
          today = nil
          names.each do |name|
            break if parts[name]
            parts[name] = (today ||= Date.today).__send__(name)
          end
          defaults.each { |name, value| parts[name] ||= value }
        end
      elsif way == :time && self <= DateTime
        parts[:jd] ||= Date.today.jd
      end
      parts[:hour] ||= 0
      parts[:min] ||= 0
      parts[:sec] = parts[:sec] ? [parts[:sec], 59].min : 0
    end

    def __find_day(parts, start)
      year, cwyear, wday, cwday = parts.values_at(:year, :cwyear, :wday, :cwday)
      parts[:jd] ||
        year && parts[:yday] && __ordinal(year, parts[:yday], start) ||
        year && parts[:mon] && parts[:mday] && __civil(year, parts[:mon], parts[:mday], start) ||
        cwyear && parts[:cweek] && (cwday || wday) &&
          __commercial(cwyear, parts[:cweek], cwday || (wday == 0 ? 7 : wday), start) ||
        year && parts[:wnum0] && (wday || cwday) && __week(year, parts[:wnum0], wday || cwday % 7, 0, start) ||
        year && parts[:wnum1] && (wday || cwday) && __week(year, parts[:wnum1], ((wday || cwday) - 1) % 7, 1, start)
    end
  end

  # A fraction of a day is checked but left out, as in CRuby. Date.civil keeps it.
  def initialize(year = -4712, month = 1, day = 1, start = ITALY)
    return self if __set_civil(year, month, day, start)
    date = Date.civil(year, month, day, start)
    __set(date.jd, 0, 0, 0, date.start)
    self
  end

  def ajd = Rational(2 * __day - 1, 2) + __time_of_day
  def amjd = Rational(__day - 2400001) + __time_of_day

  def day_fraction
    return 0 if __local_seconds == 0 && __nanoseconds == 0
    Rational(__local_seconds, 86400) + Rational(__nanoseconds, 86400_000_000_000)
  end

  def new_start(start = ITALY) = self.class.__new(__day, __seconds, __nanoseconds, __offset, Date.__start(start))
  def italy = new_start(ITALY)
  def england = new_start(ENGLAND)
  def julian = new_start(JULIAN)
  def gregorian = new_start(GREGORIAN)

  def >>(months)
    months = year * 12 + (mon - 1) + months
    year = months.div(12)
    month = (months % 12).to_i + 1
    day = mday
    until (found = Date.__civil(year, month, day, start))
      raise Error, "invalid date" if (day -= 1) < 1
    end
    self + (found - jd)
  end

  def <<(months)
    raise TypeError, "expected numeric" unless Numeric === months
    self >> -months
  end

  def next_day(n = 1) = self + n
  def prev_day(n = 1) = self - n
  def next_month(n = 1) = self >> n
  def prev_month(n = 1) = self << n
  def next_year(n = 1) = self >> n * 12
  def prev_year(n = 1) = self << n * 12
  def next = next_day
  alias succ next

  def step(limit, by = 1)
    return to_enum(:step, limit, by) unless block_given?
    date = self
    side = by <=> 0 or raise ArgumentError, "comparison of #{by.class} with 0 failed"
    if side < 0
      while (date <=> limit) >= 0
        yield date
        date += by
      end
    elsif side == 0
      yield date while true
    else
      while (date <=> limit) <= 0
        yield date
        date += by
      end
    end
    self
  end

  def upto(max, &block) = block ? step(max, 1, &block) : to_enum(:upto, max)
  def downto(min, &block) = block ? step(min, -1, &block) : to_enum(:downto, min)

  def inspect
    "#<#{self.class}: #{self} ((#{__day}j,#{__seconds}s,#{__nanoseconds.inspect}n),#{"%+d" % __offset}s,#{"%.0f" % start}j)>"
      .force_encoding(Encoding::US_ASCII)
  end

  def asctime = __strftime("%a %b %e %H:%M:%S %Y")
  alias ctime asctime
  def iso8601 = __strftime("%Y-%m-%d")
  alias xmlschema iso8601
  def rfc3339 = __strftime("%Y-%m-%dT%H:%M:%S%:z")
  def rfc2822 = __strftime("%a, %-d %b %Y %T %z")
  alias rfc822 rfc2822
  def httpdate = self.class.__new(__day, __seconds, __nanoseconds, 0, start).__strftime("%a, %d %b %Y %T GMT")

  def jisx0301
    era, before =
      case jd
      when ...2405160 then return __strftime("%Y-%m-%d")
      when ...2419614 then ["M", 1867]
      when ...2424875 then ["T", 1911]
      when ...2447535 then ["S", 1925]
      when ...2458605 then ["H", 1988]
      else ["R", 2018]
      end
    __strftime(format("%s%02d.%%m.%%d", era, year - before))
  end

  def deconstruct_keys(keys)
    return {year:, month:, day:, yday:, wday:} if keys.nil?
    __deconstruct(keys, [:year, :month, :day, :yday, :wday])
  end

  PERIOD = 213447717 # CRuby keeps the days as a number of these periods and a rest
  private_constant :PERIOD

  def marshal_dump
    data = [*__day.divmod(PERIOD), __seconds, __nanoseconds, __offset, start]
    instance_variables.each { |name| data.instance_variable_set(name, instance_variable_get(name)) }
    data
  end

  def marshal_load(data)
    raise FrozenError.new("can't modify frozen #{self.class}: #{inspect}", receiver: self) if frozen?
    raise TypeError, "expected an array" unless Array === data
    case data.length
    when 2, 3 # from old versions of Ruby
      ajd, offset, start = data
      if data.length == 2
        ajd, offset, start = ajd - Rational(1, 2), 0, offset
        start = start ? GREGORIAN : JULIAN unless Numeric === start
      end
      day, seconds = (ajd + Rational(1, 2)).divmod(1)
      seconds, nanoseconds = (seconds * 86400).divmod(1)
      __set(day, seconds, nanoseconds * 1_000_000_000, (offset * 86400).to_i, start)
    when 6
      period, day, *rest = data
      __set(period * PERIOD + day, *rest)
    else
      raise TypeError, "invalid size"
    end
    data.instance_variables.each { |name| instance_variable_set(name, data.instance_variable_get(name)) }
    self
  end

  def to_time
    date = julian? ? gregorian : self
    Time.local(date.year, date.mon, date.mday)
  end
  def to_date = self
  def to_datetime = DateTime.__new(__day, 0, 0, __offset, start)

  private

  def __time_of_day
    return 0 if __seconds == 0 && __nanoseconds == 0
    Rational(__seconds, 86400) + Rational(__nanoseconds, 86400_000_000_000)
  end

  # self + days, if they are no small Integer.
  def __add(days)
    raise TypeError, "expected numeric" unless Numeric === days
    return self.class.__new(__day + days, __seconds, __nanoseconds, __offset, start) if Integer === days
    if Float === days
      whole = days.truncate
      rest = (days - whole) * 86400
      seconds = rest.truncate
      nanoseconds = ((rest - seconds) * 1_000_000_000).round
    else
      days = days.to_r
      whole, rest = days.divmod(1)
      seconds, rest = (rest * 86400).divmod(1)
      nanoseconds = rest * 1_000_000_000
    end
    carry, nanoseconds = (__nanoseconds + nanoseconds).divmod(1_000_000_000)
    carry, seconds = (__seconds + seconds + carry).divmod(86400)
    self.class.__new(__day + whole + carry, seconds, nanoseconds, __offset, start)
  end

  def __subtract(other)
    case other
    when Date
      days = Rational(__day - other.__day)
      return days if __seconds == other.__seconds && __nanoseconds == other.__nanoseconds
      days + Rational(__seconds - other.__seconds, 86400) + Rational(__nanoseconds - other.__nanoseconds, 86400_000_000_000)
    when Numeric then self + -other
    else raise TypeError, "expected numeric"
    end
  end

  def __compare(other)
    return ajd <=> other if Numeric === other
    a, b = other.coerce(self) if other.respond_to?(:coerce)
    a && a <=> b
  end

  def __same_day(other)
    return jd == other if Numeric === other
    a, b = other.coerce(self) if other.respond_to?(:coerce)
    a && a == b
  end

  def __deconstruct(keys, known)
    raise TypeError, "wrong argument type #{keys.class} (expected Array or nil)" unless Array === keys
    keys.each_with_object({}) { |key, parts| parts[key] = __send__(key) if known.include?(key) }
  end
end

class DateTime < Date
  class << self
    def jd(jd = 0, hour = (last = :day; 0), minute = (last ||= :hour; 0), second = (last ||= :minute; 0), offset = 0, start = Date::ITALY)
      start = __start(start)
      jd, rest = __whole(jd, "jd", last == :day)
      __at(jd, rest, hour, minute, second, last, offset, start)
    end

    def ordinal(year = -4712, yday = 1, hour = (last = :day; 0), minute = (last ||= :hour; 0), second = (last ||= :minute; 0),
        offset = 0, start = Date::ITALY)
      start = __start(start)
      yday, rest = __whole(yday, "yday", last == :day)
      __at(__ordinal(__number(year, "year"), yday, start), rest, hour, minute, second, last, offset, start)
    end

    def civil(year = -4712, month = 1, day = 1, hour = (last = :day; 0), minute = (last ||= :hour; 0), second = (last ||= :minute; 0),
        offset = 0, start = Date::ITALY)
      start = __start(start)
      day, rest = __whole(day, "day", last == :day)
      month = __number(month, "month")
      __at(__civil(__number(year, "year"), month, day, start), rest, hour, minute, second, last, offset, start)
    end

    def commercial(cwyear = -4712, cweek = 1, cwday = 1, hour = (last = :day; 0), minute = (last ||= :hour; 0),
        second = (last ||= :minute; 0), offset = 0, start = Date::ITALY)
      start = __start(start)
      cwday, rest = __whole(cwday, "cwday", last == :day)
      cweek = __number(cweek, "cweek")
      __at(__commercial(__number(cwyear, "year"), cweek, cwday, start), rest, hour, minute, second, last, offset, start)
    end

    undef_method :today

    def now(start = Date::ITALY)
      now = Time.now.to_datetime
      __new(now.__day, now.__seconds, now.__nanoseconds, now.__offset, __start(start))
    end

    def _strptime(string, format = "%FT%T%z") = __strptime(string, format)

    # Without super: programs replace the methods of Date, such as the gem timecop
    def strptime(string = "-4712-01-01T00:00:00+00:00", format = "%FT%T%z", start = Date::ITALY) = __from(_strptime(string, format), start)
    def parse(string = "-4712-01-01T00:00:00+00:00", comp = true, start = Date::ITALY, limit: 128) = __from(_parse(string, comp, limit:), start)
    def iso8601(string = "-4712-01-01T00:00:00+00:00", start = Date::ITALY, limit: 128) = __from(_iso8601(string, limit:), start)
    def xmlschema(string = "-4712-01-01T00:00:00+00:00", start = Date::ITALY, limit: 128) = __from(_xmlschema(string, limit:), start)
    def jisx0301(string = "-4712-01-01T00:00:00+00:00", start = Date::ITALY, limit: 128) = __from(_jisx0301(string, limit:), start)

    private

    # Only the last part may have a fraction.
    def __whole(value, name, last = true)
      whole, rest = super(value, name)
      raise Date::Error, "invalid fraction" unless rest == 0 || last
      [whole, rest]
    end

    # rest is the fraction of the day, which is there only if the hour is not.
    def __at(day, rest, hour, minute, second, last, offset, start)
      offset = __offset(offset)
      second, seconds = __whole(second, "second")
      minute, minutes = __whole(minute, "minute", last == :minute)
      hour, hours = __whole(hour, "hour", last == :hour)
      rest += seconds.quo(86400) + minutes.quo(1440) + hours.quo(24) unless last == :day
      __later(__new(*__utc(day || __invalid, hour, minute, second, offset), start), rest)
    end

    # A day and time at an offset, as the first arguments of __new.
    def __utc(day, hour, minute, second, offset, nanoseconds = 0)
      hour += 24 if hour < 0
      minute += 60 if minute < 0
      second += 60 if second < 0
      unless hour.between?(0, 24) && minute.between?(0, 59) && second.between?(0, 59) && (hour < 24 || minute == 0 && second == 0)
        __invalid
      end
      days, seconds = (hour * 3600 + minute * 60 + second - offset).divmod(86400)
      [day + days, seconds, nanoseconds, offset]
    end

    # An offset as a fraction of a day or as text, in seconds.
    def __offset(offset)
      return 0 if 0.equal?(offset)
      exact =
        case offset
        when Integer then offset.abs <= 1 && offset * 86400
        when String then Boule::DateParser.offset(offset)
        when Float then offset * 86400
        when Numeric then offset.to_r * 86400
        else raise TypeError, "expected numeric"
        end
      seconds = exact.round if exact && !(String === offset && !(Integer === exact))
      if !seconds || seconds.abs > 86400
        __warn("invalid offset is ignored")
        return 0
      end
      __warn("fraction of offset is ignored") if seconds != exact
      seconds
    end

    def __from(parts, start)
      start = __start(start)
      __invalid unless parts
      day = __day_of(parts, start)
      offset = parts[:offset]&.to_i || 0
      if offset.abs > 86400
        __warn("invalid offset is ignored")
        offset = 0
      end
      second = parts[:sec] || 0
      second = 59 if second == 60
      nanoseconds = (parts[:sec_fraction] || 0) * 1_000_000_000
      __new(*__utc(day, parts[:hour] || 0, parts[:min] || 0, second, offset, nanoseconds), start)
    end
  end
  singleton_class.alias_method :new, :civil

  def initialize(...)
    date = DateTime.civil(...)
    __set(date.__day, date.__seconds, date.__nanoseconds, date.__offset, date.start)
    self
  end

  def sec_fraction = Rational(__nanoseconds, 1_000_000_000)
  alias second_fraction sec_fraction
  def offset = Rational(__offset, 86400)

  def new_offset(offset = 0)
    self.class.__new(__day, __seconds, __nanoseconds, DateTime.__send__(:__offset, offset), start)
  end

  def iso8601(digits = 0)
    digits = Primitive.int(digits)
    __strftime("%Y-%m-%dT%H:%M:%S#{".%#{digits}N" if digits > 0}%:z")
  end
  alias xmlschema iso8601
  alias rfc3339 iso8601

  def jisx0301(digits = 0)
    digits = Primitive.int(digits)
    super() + __strftime("T%H:%M:%S#{".%#{digits}N" if digits > 0}%:z")
  end

  def deconstruct_keys(keys)
    return {year:, month:, day:, yday:, wday:, hour:, min:, sec:, sec_fraction:, zone:} if keys.nil?
    __deconstruct(keys, [:year, :month, :day, :yday, :wday, :hour, :min, :sec, :sec_fraction, :zone])
  end

  def to_time
    date = julian? ? gregorian : self
    Time.new(date.year, date.mon, date.mday, hour, min, sec + sec_fraction, __offset)
  end
  def to_date = Date.__new(jd, 0, 0, 0, start)
  def to_datetime = self
end

class Time
  def to_time = self
  def to_date = Date.__new(Date.__civil(year, mon, mday, Date::GREGORIAN), 0, 0, 0, Date::ITALY)

  def to_datetime
    day = Date.__civil(year, mon, mday, Date::GREGORIAN)
    days, seconds = (hour * 3600 + min * 60 + [sec, 59].min - utc_offset).divmod(86400)
    DateTime.__new(day + days, seconds, subsec * 1_000_000_000, utc_offset, Date::ITALY)
  end
end
