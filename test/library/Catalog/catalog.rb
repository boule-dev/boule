require_relative "lib/tax"
require_relative "lib/tax.rb"

module Catalog
  # A comment that is not a type.
  #: (String name) -> String
  def self.describe(n) = "<#{n}>"

  # @rbs price: Integer -- in cents
  # @rbs count: Integer
  # @rbs return: Integer
  def self.total(price, count = price + 1) = price * count

  #: (Integer) -> Integer
  #: (Float) -> Float
  def self.twice(x) = x * 2

  # @rbs (String?) -> String?
  #    | (bool) -> bool
  def self.same(x) = x

  def self.empty? = true #: bool

  def self.half(x) #: Float
    x / 2.0
  end

  #: () -> void
  def self.fail! = raise(ArgumentError, "no")

  #: () -> Integer
  def self.wrong = "text"

  #: (untyped) -> untyped
  def self.keep(x) = x

  #: () -> Integer
  def self.tax_loads = $tax_loads

  #: () -> String
  def self.file = __FILE__

  # eval needs the source: this file is compiled when it loads
  #: (String) -> untyped
  def self.calculate(code) = eval(code)

  #: (Integer) -> Integer
  def self.catalog(event) = event

  def self.untyped_method = 1

  # @rbs skip
  def self.skipped = 1 #: Integer

  #: () -> Integer
  def self.hidden = 1
  private_class_method :hidden

  #: (Array[String]) -> Array[String]
  def self.add_word(words) = words << "added"

  #: (Hash[String, Integer]) -> Hash[String, Integer]
  def self.count_up(counts) = counts.transform_values!(&:succ)

  #: () -> Array[Hash[String, Array[Integer?]]]
  def self.nested = @nested ||= [{ "a" => [1, nil] }]

  #: (?Hash[untyped, untyped]?, ?Array[String?]) -> Array[untyped]?
  def self.loose(h = nil, a = []) = h && [*h.keys, *a]

  #: (String, String) -> void
  def self.log(buffer, line)
    raise "not frozen" if buffer.frozen? && !line.frozen?
    buffer << line << "\n"
  end

  #: (RubyString, ?String) -> RubyString
  def self.add_line(buffer, line = "-") = buffer << (line.frozen? ? "frozen " : "") << line

  # @rbs return: Array[RubyString]
  def self.lines = @lines ||= [+"a", +"b"]

  #: (Symbol, ?Symbol?) -> Symbol
  def self.color(name, other = :none) = { red: :"#f00", none: :none }.fetch(name) && (other || :nil)

  #: (Integer, Symbol) -> String
  #: (Float, String) -> String
  def self.number(x, y) = x.class.name

  #: (untyped) -> bool
  #: (String) -> bool
  def self.frozen_any?(x) = x.frozen?

  # @rbs text: String
  # @rbs times: Integer
  # @rbs return: bool
  def self.frozen_text?(text, times = 1) = text.frozen?

  #: () -> Array[Integer]
  def self.wrong_items = ["text"]
end
