# A calculator: StringScanner takes the text apart, and each method below reads one level of the grammar.
require "strscan"

class Calculator
  Error = Class.new(StandardError)

  def initialize(text)
    @text = StringScanner.new(text)
  end

  def result
    value = sum
    @text.skip(/\s+/)
    @text.eos? ? value : wrong
  end

  private

  def take(pattern)
    @text.skip(/\s+/)
    @text.scan(pattern)
  end

  def sum
    value = product
    while (sign = take(/[-+]/))
      value = value.public_send(sign, product)
    end
    value
  end

  def product
    value = factor
    while (sign = take(%r{[*/]}))
      value = value.public_send(sign, factor)
    end
    value
  end

  def factor
    if take(/(?<whole>\d+)(\.(?<rest>\d+))?/)
      @text[:rest] ? @text.matched.to_f : @text[:whole].to_i
    elsif take("(")
      value = sum
      take(")") ? value : wrong
    elsif take("-")
      -factor
    else
      wrong
    end
  end

  def wrong
    raise Error, "unexpected #{@text.eos? ? "end" : @text.peek(1).inspect} at #{@text.charpos}"
  end
end

["1 + 2 * 3", "(1 + 2) * -3", "10 / 4.0 - 1", "2 * (3 + 4", "7 & 1"].each do |text|
  puts "#{text} = #{Calculator.new(text).result}"
rescue Calculator::Error => e
  puts "#{text}: #{e.message}"
end
