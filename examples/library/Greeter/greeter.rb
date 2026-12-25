require_relative "phrases"

module Greeter
  #: (String) -> String
  def self.greet(name) = "#{Phrases.hello}, #{name}"

  # @rbs hour: Integer
  # @rbs return: bool
  def self.open?(hour = 12) = (9...17).cover?(hour)
end
