# Code in strings: eval, instance_eval and Binding.

# A small template language. Each {{...}} is Ruby code that sees the variables of whoever gives the binding.
class Template
  def initialize(text) = @text = text

  def render(context) = @text.gsub(/\{\{(.+?)\}\}/) { context.eval($1).to_s }
end

def invoice(customer, items)
  total = items.sum { |_, price| price }
  Template.new("{{customer}} owes {{total}} for {{items.map(&:first).join(' and ')}}.").render(binding)
end

puts invoice("Ada", [["tea", 3], ["cake", 5]])

# A binding keeps the variables that its code makes, like a console
session = binding
["price = 4", "amount = price * 3", "amount + 1"].each { |line| puts "> #{line}", "=> #{session.eval(line)}" }
puts "variables: #{(session.local_variables & [:price, :amount]).sort.join(', ')}"
session.local_variable_set(:discount, 2)
puts session.eval("amount - discount")

# Strings for instance_eval and class_eval see the local variables around them
class Settings
  def initialize = @port = 80
end
wanted = 8080
settings = Settings.new
puts settings.instance_eval("@port = wanted; self.class")
%w[port host].each { |name| Settings.class_eval("def #{name} = @#{name} || 'no #{name}'", __FILE__, __LINE__) }
puts settings.port, settings.host

# Errors in the string name the file and the line it was given
begin
  eval("1 +\n nothing_here", nil, "formula.rb", 10)
rescue NameError => e
  puts "#{e.message.lines.first.chomp} at #{e.backtrace.first[/\A[^:]+:\d+/]}"
end
