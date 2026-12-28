# A Ruby project with several programs. Each RubyEntry in Programs.rbproj gets a launcher of its own, named like the file.
#
#   dotnet run --project examples/several_programs
#   dotnet run --project examples/several_programs -p:RubyEntry=bin/greet -- Matz
#   dotnet publish examples/several_programs -c Release -o out && out/bin/greet Matz
require_relative "lib/words"

puts "This is #{File.basename($0)}, with #{Words.count("two words")}."
$stdout.flush

# the others are real programs, with their own arguments and exit status
system(File.join(__dir__, "bin/greet"), "Ruby", ".NET")
system(File.join(__dir__, "bin/count"), "one two three")
system(File.join(__dir__, "bin/count"))
puts "bin/count needs something to count: exit status #{$?.exitstatus}"
