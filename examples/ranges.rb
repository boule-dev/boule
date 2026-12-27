# Ranges, and steps through numbers: Range#step, %, bsearch, overlap?, and the
# Enumerator::ArithmeticSequence that Range#step and Numeric#step give.
# Run it with: boule run examples/ranges.rb

require "date"

# A sequence knows its size and its last element without going through it.
quarters = 0.step(1_000_000_000, 250_000_000)
puts "#{quarters.inspect} has #{quarters.size} elements, the last is #{quarters.last}"
puts "Every third hour: #{(0...24).step(3).to_a.join(" ")}"
puts "Tenths, without rounding errors that add up: #{1.0.step(by: 0.1, to: 1.5).to_a.join(" ")}"
puts "Counting down: #{10.step(1, -3).to_a.join(" ")}"

# An endless one gives as many elements as are asked for.
puts "Odd numbers: #{1.step(by: 2).lazy.select { |n| n % 3 == 0 }.first(4).join(" ")}"

# It also takes elements out of an Array.
letters = ("a".."j").to_a
puts "Every other letter: #{letters[(0..) % 2].join}, from the end: #{letters[(..0) % -3].join}"

# step adds, so it works for everything that has a +.
start = Date.new(2026, 1, 31)
puts "Fortnights: #{(start..start + 45).step(14).map { |d| d.strftime("%-d %b") }.join(", ")}"

# bsearch finds the first element for which the block is true, also between Floats.
puts "The first square over 2 million is that of #{(1..).bsearch { |n| n * n > 2_000_000 }}"
puts "The square root of 2 is #{(0.0..2.0).bsearch { |x| x * x >= 2 }}"

# Ranges of objects of your own need only <=> and succ.
class Version
  include Comparable
  attr_reader :major, :minor

  def initialize(major, minor)
    @major = major
    @minor = minor
  end

  def <=>(other) = other.is_a?(Version) ? [major, minor] <=> [other.major, other.minor] : nil
  def succ = minor == 9 ? Version.new(major + 1, 0) : Version.new(major, minor + 1)
  def to_s = "#{major}.#{minor}"
end

supported = Version.new(3, 8)..Version.new(4, 1)
puts "Supported: #{supported.to_a.join(", ")}, the newest is #{supported.max}"
puts "Is 4.2 supported? #{supported.cover?(Version.new(4, 2))}"

meeting = 9.0...10.5
[8.0...9.0, 10.0..11.0].each { |other| puts "#{other} overlaps #{meeting}: #{meeting.overlap?(other)}" }

case 42
when ..0 then puts "not positive"
when 1..99 then puts "42 has at most two digits"
end
