# Reading and writing YAML.
require "yaml"

settings = YAML.load(<<~TEXT, symbolize_names: true, aliases: true)
  # comments are fine
  name: 早午餐店
  hours: &usual {open: "08:00", close: "15:00"}
  weekend:
    <<: *usual
    close: "17:00"
  menu:
    - {dish: 蛋餅, price: 45}
    - {dish: coffee, price: 60.5}
  note: >
    Closed on
    Mondays.
TEXT

settings => {name:, weekend:, menu:}
puts "#{name}, weekend #{weekend[:open]} to #{weekend[:close]}"
puts menu.map { |item| "#{item[:dish]} #{item[:price]}" }.join(", ")
puts settings[:note]

puts({"name" => name, "tags" => ["yes", "1.5", 1.5, nil], "text" => "two\nlines\n", "none" => []}.to_yaml)

# Only plain data is read, unless the program names more classes
Point = Struct.new(:x, :y)
text = Point.new(3, 4).to_yaml
puts text
begin
  YAML.load(text)
rescue Psych::DisallowedClass => e
  puts e.message
end
p YAML.load(text, permitted_classes: [Point, Symbol])

# errors tell where they are
begin
  YAML.load("menu:\n  - [coffee, 60\n", filename: "menu.yml")
rescue Psych::SyntaxError => e
  puts e.message
end
