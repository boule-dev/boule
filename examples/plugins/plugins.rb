# A program that finds its Ruby files by their names, as Rails does with zeitwerk. They are compiled into the DLL and not on the disk,
# but Dir and File see them there.
#
#   dotnet run --project examples/plugins
COMMANDS = {}

Dir[File.join(__dir__, "commands/*.rb")].sort.each { |file| require file }

COMMANDS.each { |name, command| puts "#{name}: #{command.call("Ruby")}" }

greet = File.join(__dir__, "commands/greet.rb")
puts "greet.rb is there: #{File.file?(greet)}, and has #{File.readlines(greet).size} line"
