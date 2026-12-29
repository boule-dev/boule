# The gem rbs comes with Boule: it reads types in the RBS language, and knows those of Ruby's own classes. So do the programs that need it:
# `boule -S rbs method String upcase`, and `boule -S typeprof app.rb`, which finds out the types of a program.
require "rbs"

environment = RBS::Environment.from_loader(RBS::EnvironmentLoader.new).resolve_type_names
builder = RBS::DefinitionBuilder.new(env: environment)
string = builder.build_instance(RBS::TypeName.parse("::String"))
puts "String#center: #{string.methods[:center].method_types.join(" | ")}"
puts "String#tally: #{string.methods[:tally].inspect}, String#clamp comes from #{string.methods[:clamp].implemented_in}"

_, _, declarations = RBS::Parser.parse_signature(<<~RBS)
  class Stone
    attr_reader carat: Float
    def price: (Integer per_carat) -> Integer
  end
RBS
declarations.first.members.each { |member| puts "#{member.name}: #{member.is_a?(RBS::AST::Members::MethodDefinition) ? member.overloads.first.method_type : member.type}" }

begin
  RBS::Parser.parse_type("Array[")
rescue RBS::ParsingError => e
  puts e.message
end
