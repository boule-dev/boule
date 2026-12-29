# Uses the program that `boule build` has made: boule try.rb [directory of the program]
require "tmpdir"

program = File.expand_path("reminder", ARGV[0] || "#{__dir__}/out")
Dir.mktmpdir do |home|
  [%w[list], %w[start], %w[start], %w[add water the plants], %w[add tea], %w[list], %w[stop], %w[list]].each do |arguments|
    puts "$ reminder #{arguments.join(" ")}"
    # `read` ends only when nobody can write to the pipe any more: the daemon does not keep it open
    puts IO.popen([{ "REMINDER_HOME" => home }, program, *arguments, err: %i[child out]], &:read)
    puts "(status #{$?.exitstatus})" unless $?.success?
    sleep 0.05 until File.size?("#{home}/reminder.pid") if arguments == ["start"]
  end
end
