# Times, time zones and strftime.
ENV["TZ"] = "Asia/Taipei"

start = Time.new(2026, 12, 25, 9, 30)
puts start, start.zone, start.utc_offset
puts start.strftime("%A, %-d %B %Y, %-I:%M %p")
puts start.getutc.iso8601

# seconds are the unit of arithmetic
finish = start + 90 * 60 + 0.25
p finish, finish - start
puts "over" if Time.now > finish || finish > start

# the same moment elsewhere, also where clocks change
puts Time.new("2026-03-08 09:59:59 UTC").getlocal("+09:00")
ENV["TZ"] = "America/New_York"
before = Time.utc(2026, 3, 8, 6, 59, 59).getlocal
puts before.strftime("%T %Z"), (before + 1).strftime("%T %Z")

# fractions are exact
third = Time.at(1r / 3).utc
p third, third.round(3)

case start
in { year: 2026, month: 12, day: }
  puts "December #{day}"
end
