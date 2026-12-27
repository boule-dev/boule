# Calendar dates, and reading dates and times from text.
require "date"
require "time"
ENV["TZ"] = "Asia/Taipei"

release = Date.new(2026, 12, 25)
puts release, release.strftime("%A, %-d %B %Y"), "week #{release.cweek}, day #{release.yday} of the year"

# whole days and months are the units of arithmetic
puts release + 10, release >> 2, Date.new(2027, 1, 31) >> 1
puts "#{(Date.new(2027, 3, 1) - release).to_i} days"

# dates in ranges and patterns
puts (release..release + 7).reject { |day| day.saturday? || day.sunday? }.map { |day| day.strftime("%a %-d") }.join(", ")
case release
in {month: 12, day: 24..26} then puts "Christmas"
end

# text in many notations
puts Date.parse("27 Dec 2026"), Date.parse("December 27th, 2026"), Date.strptime("27/12/26", "%d/%m/%y")
begin
  Date.parse("2026-02-30")
rescue Date::Error => e
  puts e.message
end
puts Time.parse("2026-12-27 10:20:30 EST"), Time.iso8601("2026-12-27T10:20:30Z").localtime
puts Time.at(1_800_000_000).httpdate, Time.at(1_800_000_000).utc.iso8601

# an offset stays with a DateTime
meeting = DateTime.new(2026, 12, 27, 10, 30, 0, "+08:00")
puts meeting, meeting.new_offset("-05:00"), meeting.to_time.utc
