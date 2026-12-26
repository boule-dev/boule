require_relative "lib/tax"
require_relative "lib/tax.rb"

DateTime = DotNet::System::DateTime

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

  Generic = DotNet::System::Collections::Generic
  Int32 = DotNet::System::Int32

  #: (DateTime, ?DotNet::System::DayOfWeek) -> DateTime
  def self.next_day(date, day = date.day_of_week)
    date = date.add_days(1)
    date = date.add_days(1) until date.day_of_week == day
    date
  end

  #: (DateTime?) -> DateTime?
  def self.year_later(date) = date&.add_years(1)

  #: (Int32) -> Int32
  def self.square(x) = x * x

  #: (DotNet::System::Text::StringBuilder, DotNet::System::String) -> DotNet::System::Text::StringBuilder
  def self.append(builder, text) = builder.append(text)

  #: (Generic::List[Int32], Generic::IReadOnlyDictionary[String, DateTime?]) -> Generic::List[Int32]
  def self.add_count(list, dates) = list << dates.size

  #: (Array[DateTime]) -> Array[DateTime]
  def self.sorted(dates) = dates.sort_by(&:ticks)

  #: (DotNet::System::Array[DotNet::System::Byte]) -> DotNet::System::Array[DotNet::System::Byte]
  def self.reversed(bytes) = bytes.reverse

  #: (Int32) -> DotNet::System::Func[Int32, Int32]
  def self.adder(n) = ->(x) { x + n }

  #: (?Generic::KeyValuePair[String, String?]?) -> DotNet::System::Collections::IEnumerable
  def self.pair(x = nil) = [x&.Key, x&.Value]

  #: () -> DateTime
  def self.wrong_date = "2026-12-26"

  #: () -> Array[Integer]
  def self.wrong_items = ["text"]
end
