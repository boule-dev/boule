# A library with a gem, and with the types of Boule and .NET that C# sees. See save.py.
require "tiny"

module Shelf
  class Broken < StandardError; end

  #: (RubyString) -> RubyString
  def self.extend(text) = text << "b"

  #: (untyped) -> untyped
  def self.anything(value) = value

  #: (Array[Integer]) -> Integer
  def self.total(numbers) = (numbers << 5).sum

  #: () -> Array[String]
  def self.labels = Tiny.words

  #: () -> Hash[String, Integer]
  def self.counts = {"a" => 1, "b" => 2}

  #: () -> String
  def self.load = Tiny::Later.name

  #: () -> String
  def self.data = Dir.children(__dir__).sort.join(" ")

  #: () -> void
  def self.fail = raise(Broken, "on purpose")

  module Inner
    #: () -> String
    def self.where = "#{__FILE__} #{Tiny::VERSION} #{caller_locations(0, 1)[0].lineno}"
  end
end
