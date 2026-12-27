# A Ruby library for C#. The RBS comments become the types that C# sees.
module Gems
  #: (Hash[String, Integer]) -> Array[String]
  def self.heaviest(stock)
    stock.sort_by { |_, carats| -carats }.first(2).map { |name, carats| "#{name}: #{carats} ct" }
  end

  # Changes the list it gets.
  #: (Array[String]) -> void
  def self.tidy!(names)
    names.reject!(&:empty?)
    names.map!(&:capitalize)
    names << "Boule"
  end

  #: (String) -> bool
  def self.precious?(name) = name.match?(/\A(ruby|sapphire|emerald|diamond)\z/i)
end
