# Nothing here knows about .NET. CRuby 4.0 prints exactly the same.
Jewel = Struct.new(:name, :carats, :color)

JEWELS = [
  Jewel.new("Star of India", 563, :blue),
  Jewel.new("Sunrise Ruby", 25, :red),
  Jewel.new("Boule", 200, :red),
]

# pattern matching
def describe(jewel)
  case jewel
  in { name: /ruby/i => name }               then "#{name} says so itself"
  in { color: :red, carats: 100.. => carats } then "#{carats} carats, surely synthetic"
  in { color: }                              then "just #{color}"
  end
end

# refinements
module Shouting
  refine(String) { def shout = "#{upcase}!" }
end
using Shouting

# method_missing and instance_eval: a small HTML builder
class Html
  def self.build(&) = new.tap { it.instance_eval(&) }.to_s
  def initialize = (@out, @depth = [], 0)
  def to_s = @out.join("\n")

  def method_missing(tag, text = nil, **attributes, &block)
    open = [tag, *attributes.map { |name, value| %(#{name}="#{value}") }].join(" ")
    return line("<#{open}>#{text}</#{tag}>") unless block

    line("<#{open}>")
    @depth += 1
    instance_eval(&block)
    @depth -= 1
    line("</#{tag}>")
  end

  def respond_to_missing?(...) = true

  private def line(text) = @out << "  " * @depth + text
end

puts Html.build {
  ul class: "gems" do
    JEWELS.sort_by(&:carats).each { li describe(it), title: it.name.shout }
  end
}

# an endless Enumerator, read lazily
fibonacci = Enumerator.new do |out|
  a, b = 0, 1
  loop { out << a; a, b = b, a + b }
end
p fibonacci.lazy.select(&:even?).map { it * 10 }.first(8)
