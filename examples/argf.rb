# ARGF reads all files named on the command line as if they were one, or standard input if there are none:
#   boule run examples/argf.rb one.txt two.txt
if ARGV.empty?
  # without files this makes two
  names = %w[tea coffee].map { |name| File.join(ENV.fetch("TMPDIR", "/tmp"), "boule-#{rand(1 << 60)}-#{name}.txt") }
  File.write(names[0], "Assam\nDarjeeling\n")
  File.write(names[1], "Arabica\nRobusta\n")
  ARGV.replace(names)
end

begin
  ARGF.each_line(chomp: true) do |line|
    name = File.basename(ARGF.filename, ".txt")[/[a-z]+\z/]
    puts "#{ARGF.lineno}, line #{ARGF.file.lineno} of #{name}: #{line}"
  end

  # Kernel#gets reads the same files
  ARGV.replace(names) if names
  puts "first: #{gets}"
  ARGF.skip # the rest of this file
  puts "next file: #{ARGF.gets}"
  puts "what is left: #{ARGF.read.inspect}"
ensure
  names&.each { |name| File.delete(name) }
end
