# A Ruby program that reads another one. `ripper` gives its tokens, or its syntax tree as arrays.
require "ripper"

SOURCE = <<~RUBY
  # Says hello
  def greet(name, polite: false)
    greeting = polite ? "Good day" : "Hello"
    puts "\#{greeting}, \#{name}!"
  end

  greet("Matz", polite: true)
RUBY

# The tokens, and a program that writes the keywords in capitals
p Ripper.lex("greet name # hi").map { |_, event, token,| [event, token] }

class Capitals < Ripper::Filter
  def on_kw(token, output) = output << token.upcase
  def on_default(event, token, output) = output << token
end
puts Capitals.new(SOURCE).parse(+"").lines.first(3)

p Ripper.sexp("1 + a")
