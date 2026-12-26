# Uses everything that the generated classes call. See save.py.
require_relative "words"

module Members
  #: (String) -> String
  def self.greet(name) = "#{Words.hello}, #{name}"

  #: (String) -> String?
  def self.nick(name) = name.size > 3 ? name[0, 3] : nil

  #: (Integer) -> void
  def self.add(n) = @sum = (@sum || 0) + n

  #: () -> Integer
  def self.sum = @sum

  #: (Symbol) -> Symbol
  def self.flip(side) = side == :left ? :right : :left

  # @rbs hour: Integer
  # @rbs return: bool
  def self.open?(hour = 12) = (9...17).cover?(hour)
end
