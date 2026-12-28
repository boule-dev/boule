# Which parts of a file have run, with the library `coverage`. Tools such as SimpleCov make their reports from this.
require "coverage"
require "tmpdir"

SOURCE = <<~RUBY
  def ticket(age, member: false)
    if age < 6
      0
    elsif member
      8
    else
      12
    end
  end

  def refund(price) = price / 2

  puts ticket(4), ticket(30), ticket(41)
RUBY

Dir.mktmpdir do |dir|
  file = File.join(dir, "tickets.rb")
  File.write(file, SOURCE)

  # Only files that are loaded after this are measured.
  Coverage.start(lines: true, branches: true, methods: true)
  load file
  result = Coverage.result.fetch(file)

  puts "", "How often each line has run:"
  SOURCE.lines.zip(result[:lines]) { |line, count| puts "#{count.to_s.rjust(3)} | #{line}" }

  puts "", "Branches that never ran:"
  result[:branches].each do |(kind, _, line), branches|
    branches.each { |(branch, _, at), count| puts "  #{branch} in line #{at}, of the #{kind} in line #{line}" if count.zero? }
  end

  puts "", "Methods that were never called:"
  result[:methods].each { |(owner, name, line), count| puts "  #{owner}##{name} in line #{line}" if count.zero? }
end
