# File objects, reading line by line, and gets.
path = File.join(ENV.fetch("TMPDIR", "/tmp"), "boule-example-#{rand(1 << 60)}.txt")

begin
  # the block form closes the file, also after an exception
  File.open(path, "w") do |file|
    file.puts "tea 3", "milk 2"
    file << "bread " << 1 << "\n"
    file.printf("%s %d\n", "crème", 4)
  end

  File.open(path) do |file|
    while line = file.gets(chomp: true)
      name, count = line.split
      puts "#{file.lineno}: #{count} x #{name}"
    end
    p file.eof?, file.gets
  end

  # jump to a place, and change what is there
  File.open(path, "r+") do |file|
    file.seek(4)
    file.write("5")
    file.rewind
    p file.readline, file.pos
  end

  # append, then read without loading the whole file
  File.open(path, "a") { |file| file.puts "tea 1" }
  p File.foreach(path).grep(/tea/).sum { |line| line.split.last.to_i }

  # another encoding in the file than in the program
  File.open(path, "w:iso-8859-1") { |file| file.puts "crème brûlée" }
  p File.size(path)
  File.open(path, "r:iso-8859-1:utf-8") { |file| puts file.gets }

  begin
    File.open(path) { |file| file.puts "no" }
  rescue IOError => e
    puts "#{e.class}: #{e.message}"
  end

  # without files in ARGV, gets would read standard input
  File.write(path, "Anna\nBen\n")
  ARGV.replace([path])
  while name = gets
    puts "Hello #{name.chomp}!"
  end
ensure
  File.delete(path)
end
