# A Ruby project that becomes a program. There is no special main method: as in CRuby, the program is what this file does.
#
#   dotnet run --project examples/program -- 3
#   dotnet publish examples/program -c Release -r linux-x64 --self-contained    # runs on machines without .NET and Ruby
require "stars" # a gem, which the program brings along
require_relative "lib/table"

at_exit { puts "Done." }

# __dir__ is the directory of the program, wherever that is copied to
puts File.read(File.join(__dir__, "texts/title.txt"))

least = Integer(ARGV.fetch(0, 1))
rows = DATA.each_line.map(&:split).map { |name, count| [name, count.to_i] }
puts Table.new(rows.select { |_, count| count >= least })

# C# can also call the typed methods of a program. Then this file runs too, but not as the main program.
puts "The main program is #{File.basename($0)}." if __FILE__ == $0

exit rows.empty? ? 1 : 0
__END__
apples 5
pears 2
figs 1
