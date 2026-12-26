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

  #: () -> Array[Integer]
  def self.wrong_items = ["text"]
end
