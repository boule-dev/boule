# .NET classes in Ruby: boule run examples/dotnet.rb
builder = DotNet::System::Text::StringBuilder.new
builder.append("Hello").append(", ").append(".NET")
builder.length -= 5                          # properties, under their .NET or their Ruby name
puts builder.to_s, builder.Length

date = DotNet::System::DateTime.new(2026, 12, 25)
puts date.add_days(7).to_string("yyyy-MM-dd")
puts date.day_of_week == DotNet::System::DayOfWeek::Friday

puts DotNet::System::IO::Path.combine("a", "b.txt")

# .NET collections are Enumerable
p DotNet::System::Text::Encoding.UTF8.get_bytes("Ruby").map { |byte| byte.to_s(16) }

# lists also have the usual Array methods
list = DotNet::System::Collections::ArrayList.new
list << "one" << "two"
puts list[-1], list.size

# short names for a whole namespace
include DotNet::System::Text
puts StringBuilder.new("short").to_s

# .NET exceptions can be rescued by their class
begin
  DotNet::System::Int32.parse("ruby")
rescue DotNet::System::FormatException => e
  puts "#{e.class}: #{e.message}"
end
