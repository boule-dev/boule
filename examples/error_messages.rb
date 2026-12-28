# Error messages show which part of the line failed and what could have been meant, with the libraries error_highlight,
# did_you_mean and syntax_suggest of CRuby. `boule --disable=error_highlight,did_you_mean,syntax_suggest program.rb` is without them.
class Recipe
  attr_reader :title, :ingredients

  def initialize(title, ingredients = nil) = (@title, @ingredients = title, ingredients)
end

def try
  yield
rescue NameError, KeyError, TypeError, ArgumentError => e
  puts e.detailed_message(highlight: false), ""
end

soup = Recipe.new("Soup")
portions = 4

# Which of the calls was it?
try { puts soup.title.upcase + soup.ingredients.first.upcase }
try { portions + soup.ingredients }

# Did you mean ...?
try { soup.titel }
try { portoins * 2 }
try { Recipie.new("Salad") }
try { { sugar: 1, salt: 2 }.fetch(:suger) }

# The suggestions are there for a program's own use, too.
command = "instal"
words = DidYouMean::SpellChecker.new(dictionary: %w[install list remove update]).correct(command)
puts "Unknown command #{command}. Did you mean #{words.join(" or ")}?"

# So is the place of an error.
begin
  soup.title.sise
rescue NoMethodError => e
  spot = ErrorHighlight.spot(e)
  puts "line #{spot[:first_lineno]}, columns #{spot[:first_column]} to #{spot[:last_column]}: #{spot[:snippet].strip}"
end

# When a file has a syntax error, syntax_suggest finds the part that is wrong. In a long file most of it is left out.
require "tempfile"

Tempfile.create(["cooking", ".rb"]) do |file|
  file.write <<~RUBY
    class Cook
      def chop
        puts "chopping"

      def boil
        puts "boiling"
      end
    end
  RUBY
  file.flush
  load file.path
rescue SyntaxError => e
  puts "", e.detailed_message(highlight: false).split(file.path).first(2).join("cooking.rb")
end
