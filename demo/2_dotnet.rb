# .NET without leaving Ruby: no gem, no binding, no require.
Json = DotNet::System::Text::Json::Nodes

gems = Json::JsonNode.parse(<<~JSON)
  [
    { "name": "Star of India", "color": "blue",  "carats": 563 },
    { "name": "Sunrise Ruby",  "color": "red",   "carats": 25 },
    { "name": "Hope",          "color": "blue",  "carats": 45 },
    { "name": "Boule",         "color": "red",   "carats": 200 },
    { "name": "Chalk Emerald", "color": "green", "carats": 37 }
  ]
JSON

# this is .NET's JsonArray, and it is an Array
p gems.class
p gems.is_a?(Array), gems.first.is_a?(Hash)
p gems.map { it["name"].to_s }

# classes are open, those of .NET too
class Json::JsonValue
  def to_i = to_s.to_i
end
p gems.sum { it["carats"].to_i }

# LINQ's methods are C# extension methods. In Ruby that is a refinement, so: using
using DotNet::System::Linq::Enumerable

# by color from z to a, then by carats: sort_by has no "descending" for strings
gems.order_by_descending { it["color"].to_s }.then_by { it["carats"].to_i }.each do |gem|
  puts "#{gem["color"].to_s.ljust(6)} #{gem["carats"].to_s.rjust(4)}  #{gem["name"]}"
end

# they work on Ruby's own Arrays as well
p %w[ruby opal jade beryl topaz].order_by(&:size).then_by_descending { it }.to_a
