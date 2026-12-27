# Finds the parts of a date in text, for Date._parse, _iso8601 and so on. It follows date_parse.c.
module Boule
end

module Boule::DateParser
  DAYS = "sunday|monday|tuesday|wednesday|thursday|friday|saturday"
  ABBR_DAYS = "sun|mon|tue|wed|thu|fri|sat"
  ABBR_MONTHS = "jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec"
  NUMBER = "(?<!\\d)\\d" # the first digit of a number
  SIGNED = "(?:\\s*[-+]?\\d+)?" # what C's strtoul reads
  ERA = "c(?:e|\\.e\\.)|b(?:ce|\\.c\\.e\\.)|a(?:d|\\.d\\.)|b(?:c|\\.c\\.)"
  JAPANESE_ERAS = {"m" => 1867, "t" => 1911, "s" => 1925, "h" => 1988, "r" => 2018}.freeze # the year before the first
  private_constant :DAYS, :ABBR_DAYS, :ABBR_MONTHS, :NUMBER, :SIGNED, :ERA, :JAPANESE_ERAS

  # The time zones with a name, by their offset in seconds.
  ZONES = <<~LIST.split(/\n(?! )/).flat_map { |line|
    -43200: aoe, dateline, idlw, y
    -39600: nt, nut, samoa, sst, x
    -36000: ahst, ckt, hast, hawaiian, hst, taht, w
    -32400: akst, alaskan, gamt, hadt, hdt, v, yst
    -30600: mart
    -28800: akdt, pacific, pst, u, ydt
    -25200: mountain, mst, pdt, t, us mountain
    -21600: canada central, central, central america, cst, east, galt, mdt, mexico, s
    -18000: act, cdt, cist, cot, easst, eastern, ect, est, pet, r, sa pacific, us eastern
    -14400: ast, atlantic, bot, cidst, clt, edt, fkt, gyt, pacific sa, q, sa western, vet
    -12600: newfoundland
    -10800: adt, art, brt, clst, e. south america, fkst, gft, greenland, p, pmst, pyst, rott, sa eastern, srt, uyt, warst
    -9000: nst
    -7200: at, brst, fnt, mid-atlantic, o, pmdt, uyst, wgt
    -5400: ndt
    -3600: azores, azot, cape verde, cvt, egt, n, wgst
    0: azost, egst, gmt, greenwich, ut, utc, wet, wt, z
    3600: a, bst, central europe, central european, cet, fwt, met, mewt, mez, romance, swt, w. central africa, w. europe,
      wat, west
    7200: b, cat, cest, e. europe, eet, egypt, fle, fst, gtb, jerusalem, mest, mesz, sast, south africa, wast
    10800: arab, arabic, bt, c, e. africa, eat, eest, fet, idt, msk, russian, syot, trt
    12600: iran, irst
    14400: arabian, azt, caucasus, d, get, kuyt, msd, mut, ret, samt, sct, zp4
    16200: afghanistan, aft, irdt
    18000: aqtt, azst, e, ekaterinburg, mawt, mvt, orat, pkt, tft, tjt, tmt, uzt, west asia, yekt, zp5
    19800: india, ist
    20700: nepal, npt
    21600: almt, btt, central asia, f, iot, kgt, n. central asia, omst, qyzt, sri lanka, vost, yekst, zp6
    23400: cct, mmt, myanmar
    25200: cxt, davt, g, hovt, ict, krat, north asia, novst, novt, omsst, se asia, wib
    28800: awst, bnt, cast, china, chot, h, hkt, hovst, irkt, krast, malay peninsula, myt, north asia east, pht, sgt,
      taipei, ulat, w. australia, wadt, wita
    31500: acwst
    32400: awdt, chost, i, irkst, jst, korea, kst, pwt, tlt, tokyo, ulast, wit, yakt, yakutsk
    34200: acst, aus central, cen. australia
    36000: aest, aus eastern, chst, chut, ddut, e. australia, gst, k, pgt, tasmania, vladivostok, vlat, west pacific,
      yakst, yapt
    37800: acdt, lhst
    39600: aedt, central pacific, eadt, kost, l, lhdt, magt, nct, nft, pont, sakt, sbt, sret, vlast, vut
    43200: anast, anat, fiji, fjt, gilt, idle, m, magst, mht, new zealand, nfdt, nrt, nzst, nzt, petst, pett, tvt, wakt,
      wft
    45900: chast
    46800: fjst, nzdt, phot, tkt, tonga, tot
    49500: chadt
    50400: lint, tost
  LIST
    offset, names = line.split(": ")
    names.split(/,\s+/).map { |name| [name, offset.to_i] }
  }.to_h.freeze
  private_constant :ZONES

  extend self

  # The offset of a time zone in seconds, or nil if the text names none.
  def offset(zone)
    name = zone
    if name =~ /\s+(standard|daylight)\s+time\z/i
      name, summer = $`, $1.casecmp?("daylight")
    elsif name =~ /\s+dst\z/i
      name, summer = $`, true
    end
    if (offset = ZONES[name.gsub(/\s+/, " ").rstrip.downcase(:ascii)])
      return summer ? offset + 3600 : offset
    end

    name = name[3..] if name.length > 3 && name.match?(/\A(?:gmt|utc)/i)
    return unless name.start_with?("-", "+")
    sign = name.start_with?("-") ? -1 : 1
    digits = name[1..]
    case digits
    when /\A(#{SIGNED}):(#{SIGNED})(?::(#{SIGNED}))?/o
      hour, min, sec = $1.to_i, $2.to_i, $3.to_i
      return unless hour.between?(0, 23) && min.between?(0, 59) && sec.between?(0, 59)
      sign * (hour * 3600 + min * 60 + sec)
    when /\A(#{SIGNED})[,.](\d{0,7})(\d?)/o
      hour, fraction, rest = $1.to_i, $2, $3
      return unless hour.between?(0, 23)
      parts = fraction.to_i
      parts += 1 if rest >= (parts.odd? ? "5" : "6") # the rest is one digit or nothing
      offset = sign * (hour * 3600 + Rational(parts * 3600, 10**fraction.length))
      offset.denominator == 1 ? offset.numerator : offset
    else
      number = lambda { |from, length| digits[from, length][/\A\d*/].to_i }
      return sign * digits[/\A#{SIGNED}/o].to_i * 3600 if digits.length <= 2
      hour = 2 - digits.length % 2 # its length
      sign * (number[0, hour] * 3600 + number[hour, 2] * 60 + (digits.length > 4 ? number[hour + 2, 2] : 0))
    end
  end

  # The time zone that text begins with, and its offset.
  def leading_zone(text)
    text =~ /\A(
      (?:gmt|utc?)?[-+]\d+(?:[,.:]\d+(?::\d+)?)?
      |(?-i:[[:alpha:].\s]+)(?:standard|daylight)\s+time\b
      |(?-i:[[:alpha:]]+)(?:\s+dst)?\b
    )/ix && [$1, offset($1)]
  end

  # Looks for one kind of notation after the other. What was found is replaced by a space.
  def parse(text, complete)
    text = text.gsub(%r{[^-+',./:@[:alnum:]\[\]]+}, " ")
    found = {}
    take(text, /\b(#{ABBR_DAYS})[^-\/\d\s]*/io) { |m| found[:wday] = day(m[1]) } if letters?(text)
    time(text, found) if digits?(text)
    parts = date(text, found)
    complete = parts if parts == false
    before_christ = found.delete(:_bc)
    before_christ = true if letters?(text) && take(text, /\b(bc\b|bce\b|b\.c\.|b\.c\.e\.)/i) { }
    if before_christ
      [:cwyear, :year].each { |key| found[key] = 1 - found[key] if found[key] }
    end
    take(text, /\A\s*(\d{1,2})\s*\z/) { |m| lone_number(m[1].to_i, found) } if digits?(text)
    if complete
      [:cwyear, :year].each { |key| found[key] = full_year(found[key], 69) if found[key]&.between?(0, 99) }
    end
    found[:offset] = offset(found[:zone]) if found[:zone] && !found[:offset]
    found
  end

  def iso8601(text)
    case text
    when /\A\s*
        (?:([-+]?\d{2,}|-)-(\d{2})?(?:-(\d{2}))?|([-+]?\d{2,})?-(\d{3})|(\d{4}|\d{2})?-w(\d{2})-(\d)|-w-(\d))
        (?:t(\d{2}):(\d{2})(?::(\d{2})(?:[,.](\d+))?)?(z|[-+]\d{2}(?::?\d{2})?)?)?\s*\z/ix
      m = $~
      found =
        if m[1]
          found = numbers(mday: m[3])
          found[:year] = year(m[1]) unless m[1] == "-"
          return found if !m[2] && m[1] != "-"
          found[:mon] = m[2].to_i if m[2]
          found
        elsif m[5]
          {yday: m[5].to_i, year: m[4] && year(m[4])}.compact
        elsif m[8]
          {cweek: m[7].to_i, cwday: m[8].to_i, cwyear: m[6] && year(m[6])}.compact
        else
          {cwday: m[9].to_i}
        end
      with_time(found, *m.values_at(10, 11, 12, 13, 14))
    when /\A\s*
        (?:([-+]?(?:\d{4}|\d{2})|--)(\d{2}|-)(\d{2})|([-+]?(?:\d{4}|\d{2}))(\d{3})|-(\d{3})|
          (\d{4}|\d{2})w(\d{2})(\d)|-w(\d{2})(\d)|-w-(\d))
        (?:t?(\d{2})(\d{2})(?:(\d{2})(?:[,.](\d+))?)?(z|[-+]\d{2}(?:\d{2})?)?)?\s*\z/ix
      m = $~
      found =
        if m[3]
          found = {mday: m[3].to_i}
          found[:year] = year(m[1]) unless m[1] == "--"
          return found if m[2] == "-" && m[1] != "--"
          found[:mon] = m[2].to_i unless m[2] == "-"
          found
        elsif m[5] then {yday: m[5].to_i, year: year(m[4])}
        elsif m[6] then {yday: m[6].to_i}
        elsif m[9] then {cweek: m[8].to_i, cwday: m[9].to_i, cwyear: year(m[7])}
        elsif m[11] then {cweek: m[10].to_i, cwday: m[11].to_i}
        else {cwday: m[12].to_i}
        end
      with_time(found, *m.values_at(13, 14, 15, 16, 17))
    when /\A\s*(\d{2}):(\d{2})(?::(\d{2})(?:[,.](\d+))?(z|[-+]\d{2}(:?\d{2})?)?)?\s*\z/i,
        /\A\s*(\d{2})(\d{2})(?:(\d{2})(?:[,.](\d+))?(z|[-+]\d{2}(\d{2})?)?)?\s*\z/i
      with_time({}, $1, $2, $3, $4, $5)
    else
      {}
    end
  end

  def rfc3339(text)
    text =~ /\A\s*(-?\d{4})-(\d{2})-(\d{2})(?:t|\s)(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?(z|[-+]\d{2}:\d{2})\s*\z/i or return {}
    fraction = $7
    found = with_time(numbers(year: $1, mon: $2, mday: $3), $4, $5, $6, nil, $8)
    found[:sec_fraction] = fraction(fraction) if fraction
    found
  end

  def xmlschema(text)
    case text
    when /\A\s*(-?\d{4,})(?:-(\d{2})(?:-(\d{2}))?)?(?:t(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?)?(z|[-+]\d{2}:\d{2})?\s*\z/i
      with_time(numbers(year: $1, mon: $2, mday: $3), $4, $5, $6, $7, $8)
    when /\A\s*(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?(z|[-+]\d{2}:\d{2})?\s*\z/i
      with_time({}, $1, $2, $3, $4, $5)
    when /\A\s*(?:--(\d{2})(?:-(\d{2}))?|---(\d{2}))(z|[-+]\d{2}:\d{2})?\s*\z/i
      with_time(numbers(mon: $1, mday: $2 || $3), nil, nil, nil, nil, $4)
    else
      {}
    end
  end

  def rfc2822(text)
    text =~ /\A\s*(?:(#{ABBR_DAYS})\s*,\s+)?(\d{1,2})\s+(#{ABBR_MONTHS})\s+(-?\d{2,})\s+(\d{2}):(\d{2})(?::(\d{2}))?\s*
      ([-+]\d{4}|ut|gmt|e[sd]t|c[sd]t|m[sd]t|p[sd]t|[a-ik-z])\s*\z/iox or return {}
    m = $~
    found = {}
    found[:wday] = day(m[1]) if m[1]
    found[:mday] = m[2].to_i
    found[:mon] = month(m[3])
    found[:year] = m[4].length < 4 ? full_year(m[4].to_i, 50) : m[4].to_i
    with_time(found, m[5], m[6], m[7], nil, m[8])
  end

  def httpdate(text)
    case text
    when /\A\s*(#{ABBR_DAYS})\s*,\s+(\d{2})\s+(#{ABBR_MONTHS})\s+(-?\d{4})\s+(\d{2}):(\d{2}):(\d{2})\s+(gmt)\s*\z/io
      m = $~
      with_time({wday: day(m[1]), mday: m[2].to_i, mon: month(m[3]), year: m[4].to_i}, *m.values_at(5, 6, 7), nil, m[8])
    when /\A\s*(#{DAYS})\s*,\s+(\d{2})\s*-\s*(#{ABBR_MONTHS})\s*-\s*(\d{2})\s+(\d{2}):(\d{2}):(\d{2})\s+(gmt)\s*\z/io
      m = $~
      with_time({wday: day(m[1]), mday: m[2].to_i, mon: month(m[3]), year: full_year(m[4].to_i, 69)}, *m.values_at(5, 6, 7), nil, m[8])
    when /\A\s*(#{ABBR_DAYS})\s+(#{ABBR_MONTHS})\s+(\d{1,2})\s+(\d{2}):(\d{2}):(\d{2})\s+(\d{4})\s*\z/io
      m = $~
      with_time({wday: day(m[1]), mon: month(m[2]), mday: m[3].to_i}, *m.values_at(4, 5, 6)).merge!(year: m[7].to_i)
    else
      {}
    end
  end

  def jisx0301(text)
    text =~ /\A\s*([mtshr])?(\d{2})\.(\d{2})\.(\d{2})
      (?:t(?:(\d{2}):(\d{2})(?::(\d{2})(?:[,.](\d*))?)?(z|[-+]\d{2}(?::?\d{2})?)?)?)?\s*\z/ix or return iso8601(text)
    m = $~
    found = {year: m[2].to_i + JAPANESE_ERAS[(m[1] || "h").downcase], mon: m[3].to_i, mday: m[4].to_i}
    with_time(found, *m.values_at(5, 6, 7, 8, 9))
  end

  private

  def letters?(text) = text.match?(/[a-z]/i)
  def digits?(text) = text.match?(/\d/)

  def day(name) = ABBR_DAYS.index(name[0, 3].downcase) / 4
  def month(name) = ABBR_MONTHS.index(name[0, 3].downcase) / 4 + 1

  def full_year(year, first_of_1900s) = year + (year >= first_of_1900s ? 1900 : 2000)
  def year(digits) = digits.length < 4 ? full_year(digits.to_i, 69) : digits.to_i

  def fraction(digits) = Rational(digits.to_i, 10**digits.length)

  def numbers(**texts) = texts.compact.transform_values!(&:to_i)

  def with_time(found, hour, min = nil, sec = nil, fraction = nil, zone = nil)
    found[:hour] = hour.to_i if hour
    found[:min] = min.to_i if min
    found[:sec] = sec.to_i if sec
    found[:sec_fraction] = fraction(fraction) if fraction
    if zone
      found[:zone] = zone
      found[:offset] = offset(zone)
    end
    found
  end

  # Gives the block the match and takes it out of the text. Returns nil without one.
  def take(text, pattern)
    m = pattern.match(text) or return
    text[m.begin(0)...m.end(0)] = " "
    yield m
    m
  end

  def time(text, found)
    pattern = /(
        #{NUMBER}+\s*
        (?:(?::\s*\d+(?:\s*:\s*\d+(?:[,.]\d*)?)?|h(?:\s*\d+m?(?:\s*\d+s?)?)?)(?:\s*[ap](?:m\b|\.m\.))?|[ap](?:m\b|\.m\.))
      )
      (?:\s*(
        (?:gmt|utc?)?[-+]\d+(?:[,.:]\d+(?::\d+)?)?
        |(?-i:[[:alpha:].\s]+)(?:standard|daylight)\stime\b
        |(?-i:[[:alpha:]]+)(?:\sdst)?\b
      ))?/iox
    take(text, pattern) do |m|
      found[:zone] = m[2] if m[2]
      m[1] =~ /\A(\d+)h?(?:\s*:?\s*(\d+)m?(?:\s*:?\s*(\d+)(?:[,.](\d+))?s?)?)?(?:\s*([ap])(?:m\b|\.m\.))?/i or next
      half = $5
      with_time(found, $1, $2, $3, $4)
      found[:hour] = found[:hour] % 12 + (half.casecmp?("p") ? 12 : 0) if half
    end
  end

  # Returns false if the year is written in full, even if it is below 100.
  def date(text, found)
    full = nil
    order = lambda { |year, month, day, bc = nil| full = year_month_day(found, year, month, day, bc&.match?(/\Ab/i)) }
    if letters?(text) && digits?(text)
      take(text, /('?#{NUMBER}+)[^-\d\s]*\s*(#{ABBR_MONTHS})[^-\d\s']*
          (?:\s*(?:\b(#{ERA})(?!(?<!\.)[a-z]))?\s*('?-?\d+(?:(?:st|nd|rd|th)\b)?))?/iox) { |m|
        order.(m[4], month(m[2]).to_s, m[1], m[3])
      } and return full
      take(text, /\b(#{ABBR_MONTHS})[^-\d\s']*\s*('?\d+)[^-\d\s']*(?:\s*+,?\s*+(#{ERA})?\s*('?-?\d+))?/io) { |m|
        order.(m[4], month(m[1]).to_s, m[2], m[3])
      } and return full
    end
    if digits?(text)
      if text.include?("-")
        take(text, /('?[-+]?#{NUMBER}+)-(\d+)-('?-?\d+)/o) { |m| order.(m[1], m[2], m[3]) } and return full
      end
      if text.include?(".")
        take(text, /\b([mtshr])(\d+)\.(\d+)\.(\d+)/i) { |m|
          found.update(year: m[2].to_i + JAPANESE_ERAS[m[1].downcase], mon: m[3].to_i, mday: m[4].to_i)
        } and return
      end
      if letters?(text) && text.include?("-")
        take(text, /('?-?#{NUMBER}+)-(#{ABBR_MONTHS})[^-\/.]*-('?-?\d+)/io) { |m|
          order.(m[3], month(m[2]).to_s, m[1])
        } and return full
        take(text, /\b(#{ABBR_MONTHS})[^-\/.]*-('?-?\d+)(?:-('?-?\d+))?/io) { |m|
          order.(m[3], month(m[1]).to_s, m[2])
        } and return full
      end
      if text.include?("/")
        take(text, %r{('?-?#{NUMBER}+)/\s*('?\d+)(?:\D\s*('?-?\d+))?}o) { |m| order.(m[1], m[2], m[3]) } and return full
      end
      if text.include?(".")
        take(text, /('?-?#{NUMBER}+)\.\s*('?\d+)\.\s*('?-?\d+)/o) { |m| order.(m[1], m[2], m[3]) } and return full
      end
      iso_date(text, found) and return
      take(text, /'(\d+)\b/) { |m| found[:year] = m[1].to_i } and return
    end
    if letters?(text)
      take(text, /\b(#{ABBR_MONTHS})\S*/io) { |m| found[:mon] = month(m[1]) } and return
    end
    if digits?(text)
      take(text, /(#{NUMBER}+)(st|nd|rd|th)\b/io) { |m| found[:mday] = m[1].to_i } and return
      take(text, /([-+]?)(#{NUMBER}{2,14})(?:\s*t?\s*(\d{2,6})?(?:[,.](\d*))?)?
          (?:\s*(z\b|[-+]\d{1,4}\b|\[[-+]?\d[^\]]*\]))?/iox) { |m| full = digits_only(m, found) }
    end
    full
  end

  def iso_date(text, found)
    take(text, /\b(\d{2}|\d{4})?-?w(\d{2})(?:-?(\d))?\b/i) { |m| found.update(numbers(cwyear: m[1], cweek: m[2], cwday: m[3])) } ||
      take(text, /-w-(\d)\b/i) { |m| found[:cwday] = m[1].to_i } ||
      take(text, /--(\d{2})?-(\d{2})\b/) { |m| found.update(numbers(mon: m[1], mday: m[2])) } ||
      take(text, /--(\d{2})(\d{2})?\b/) { |m| found.update(numbers(mon: m[1], mday: m[2])) } ||
      !text.match?(/[,.](\d{2}|\d{4})-\d{3}\b/) &&
        take(text, /\b(\d{2}|\d{4})-(\d{3})\b/) { |m| found.update(numbers(year: m[1], yday: m[2])) } ||
      !text.match?(/\d-\d{3}\b/) && take(text, /\b-(\d{3})\b/) { |m| found[:yday] = m[1].to_i }
  end

  # Finds out which of the three texts is the year, by an apostrophe or more than two digits.
  def year_month_day(found, year, month, day, bc)
    year, month, day = day, year, month if year && month && !day
    unless year
      year, day = day, nil if day && (day.length > 2 || day.start_with?("'"))
    end
    if year&.match(/[-+]?\d*/, year.index(/[-+\d]/) || year.length) && !$~[0].empty? && !$~.post_match.empty?
      year, day = day, $~[0]
    end
    year, month, day = month, day, year if month && (month.start_with?("'") || month.length > 2)
    year, day = day, year if day && (day.start_with?("'") || day.length > 2)
    if year&.match(/([-+]?)(\d*)/, year.index(/[-+\d]/) || year.length) && !$~[0].empty?
      full = false if !$1.empty? || $2.length > 2
      found[:year] = $~[0].to_i
    end
    found[:_bc] = true if bc
    found[:mon] = month[/\d+/].to_i if month&.match?(/\d/)
    found[:mday] = day[/\d+/].to_i if day&.match?(/\d/)
    full
  end

  # Digits without separators, such as 20260102T030405.
  def digits_only(m, found)
    sign, digits, time, fraction, zone = m.captures
    full = nil
    from_end = !time && fraction # then the last digits are seconds
    names, widths =
      if from_end
        case digits.length
        when 2, 4, 6, 8, 10, 12 then [[:year, :mon, :mday, :hour, :min, :sec].last(digits.length / 2), [2] * (digits.length / 2)]
        when 14 then [[:year, :mon, :mday, :hour, :min, :sec], [4, 2, 2, 2, 2, 2]]
        when 3 then [[:min, :sec], [1, 2]]
        when 5 then [[:hour, :min, :sec], [1, 2, 2]]
        when 7 then [[:mday, :hour, :min, :sec], [1, 2, 2, 2]]
        end
      else
        case digits.length
        when 2 then [[:mday], [2]]
        when 4 then [[:mon, :mday], [2, 2]]
        when 6 then [[:year, :mon, :mday], [2, 2, 2]]
        when 8, 10, 12, 14 then [[:year, :mon, :mday, :hour, :min, :sec].first(digits.length / 2 - 1), [4, 2, 2, 2, 2, 2]]
        when 3 then [[:yday], [3]]
        when 5 then [[:year, :yday], [2, 3]]
        when 7 then [[:year, :yday], [4, 3]]
        end
      end
    if names
      full = false if digits.length == 14 || !from_end && digits.length >= 8 && digits.length.even?
      at = 0
      names.zip(widths) do |name, width|
        found[name] = digits[at, width].to_i
        at += width
      end
      found[:year] = -found[:year] if sign == "-" && names.first == :year
    end
    if time && time.length.even?
      parts = time.scan(/../).map(&:to_i)
      names = [:hour, :min, :sec]
      (fraction ? names.last(parts.length) : names).zip(parts) { |name, part| found[name] = part if part }
    end
    found[:sec_fraction] = fraction(fraction) if fraction
    if zone
      found[:zone] = zone
      if zone.start_with?("[") # [-9] or [9:JST], where the name comes after the offset
        zone = zone[1...-1]
        zone, name = $1, $2 if zone =~ /\A(.*?:)(.*)\z/m
        found[:zone] = name || zone
        zone = "+#{zone}" if !name && zone.match?(/\A\d/)
        found[:offset] = offset(zone)
      end
    end
    full
  end

  # A number that is left may be the day if there is a time, or the hour if there is a day.
  def lone_number(number, found)
    found[:mday] = number if found[:hour] && !found[:mday] && number.between?(1, 31)
    found[:hour] = number if found[:mday] && !found[:hour] && number <= 24
  end

  # What Date and DateTime call. In CRuby it is written in C, which leaves the $~ of the caller alone.
  singleton_class.prepend(Module.new do
    %i[offset leading_zone parse iso8601 rfc3339 xmlschema rfc2822 httpdate jisx0301].each do |name|
      define_method(name) do |*arguments|
        match = $~
        super(*arguments)
      ensure
        Primitive.set_last_match(match)
      end
    end
  end)
end
