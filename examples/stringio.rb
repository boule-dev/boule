# StringIO: a String that can be read and written like a file.
require "stringio"

# collect what a method prints
def printed
  before = $stdout
  $stdout = StringIO.new
  yield
  $stdout.string
ensure
  $stdout = before
end

text = printed do
  puts "tea", ["milk", "bread"]
  printf("%.2f\n", 7.5)
end
p text

# read line by line
list = StringIO.new("tea 3\nmilk 2\n\nbread 1\n")
while line = list.gets(chomp: true)
  next if line.empty?
  name, count = line.split
  puts "#{list.lineno}: #{count} x #{name}"
end

list.rewind
p list.each_line.count, list.eof?, list.gets

# write in the middle
form = StringIO.new(+"Dear ____,")
form.seek(5)
form << "Anna"
puts form.string
p StringIO.new("read only".freeze).closed_write?
