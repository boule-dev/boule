# A Ruby program that reads another one. `prism` gives its syntax tree.
require "prism"

SOURCE = <<~RUBY
  # Says hello
  def greet(name, polite: false)
    greeting = polite ? "Good day" : "Hello"
    puts "\#{greeting}, \#{name}!"
  end

  greet("Matz", polite: true)
RUBY

# Which methods does it define and call?
class Methods < Prism::Visitor
  def visit_def_node(node)
    puts "defines #{node.name} in line #{node.location.start_line}"
    super # goes on with what is inside
  end

  def visit_call_node(node)
    puts "calls #{node.name} in line #{node.location.start_line}"
    super
  end
end

result = Prism.parse(SOURCE)
result.value.accept(Methods.new)
puts "comment: #{result.comments.first.slice}"

# What is wrong with a program?
Prism.parse("greet(").errors.each { |error| puts "error: #{error.message} (line #{error.location.start_line})" }
