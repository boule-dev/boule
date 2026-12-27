# A Ruby library for C#. The RBS comments become the types that C# sees.
require "kramdown" # an ordinary gem, from the Gemfile. It ends up inside the DLL

module Jewels
  # Changes the list it gets.
  #: (Array[String]) -> void
  def self.tidy!(names)
    names.reject!(&:empty?)
    names.map!(&:capitalize)
    names << "Boule"
  end

  #: (Hash[String, Integer]) -> String
  def self.catalogue(stock)
    lines = stock.sort_by { |_, carats| -carats }.map { |name, carats| "* **#{name}**, #{carats} ct" }
    Kramdown::Document.new("## Catalogue\n\n#{lines.join("\n")}").to_html
  end

  #: (String) -> bool
  def self.precious?(name) = name.match?(/\A(ruby|sapphire|emerald|diamond)\z/i)
end
