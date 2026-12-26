# Splitting a program into files: require, require_relative, autoload and $LOAD_PATH.
$LOAD_PATH.unshift File.join(__dir__, "lib") # or: boule run -I examples/requiring/lib examples/requiring/main.rb

require "shapes"
p require("shapes") # false: it is loaded already

# shapes.rb has an autoload for each shape, so a file is loaded when its constant is first used
puts Shapes.autoload?(:Circle)
puts Shapes::Circle.new(2).area.round(3)
p Shapes.autoload?(:Circle)
puts Shapes::Square.new(2).area

# a library that may not be there
begin
  require "colorful_shapes"
rescue LoadError => e
  puts "Without colors: #{e.message} (#{e.path})"
end

puts $LOADED_FEATURES.grep(/shapes/).map { |path| path.delete_prefix("#{__dir__}/") }
