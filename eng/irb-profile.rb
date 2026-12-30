# Uses irb in a terminal as a person would, and notes which methods .NET compiles for that. Those get native code when Boule is published: see docs/architecture.md, "Native code for irb".
# usage: irb-profile.rb <StartProfile.dll> <list to write> <command that starts boule>...
require "pty"
require "io/console"
require "tmpdir"

hook, list, *boule = ARGV
abort "usage: irb-profile.rb <StartProfile.dll> <list> <command>..." if boule.empty?

# the form that MSBuild knows
def fail_with(problem) = abort("eng/irb-profile.rb : warning IRBPROFILE: irb gets no native code: #{problem}")

class Session
  def initialize(output, input)
    @output, @input, @seen, @line = output, input, +"", 1
    wait_for_prompt
  end

  # Everything that irb writes until the text comes
  def wait(text, seconds: 60)
    limit = Process.clock_gettime(Process::CLOCK_MONOTONIC) + seconds
    until @seen.include?(text)
      left = limit - Process.clock_gettime(Process::CLOCK_MONOTONIC)
      left > 0 && @output.wait_readable(left) or fail_with "#{text.inspect} did not come. irb wrote:\n#{@seen}"
      part = @output.readpartial(10_000).force_encoding("UTF-8").scrub
      @seen << part
      part.scan("\e[6n") { @input << "\e[1;1R" } # it asks where the cursor is
    end
    @seen = @seen[(@seen.index(text) + text.size)..]
  rescue EOFError, Errno::EIO
    fail_with "irb ended before #{text.inspect} came. It wrote:\n#{@seen}"
  end

  def type(text, wait_for = nil)
    text.each_char { |c| @input << c; sleep 0.02 }
    wait(wait_for) if wait_for
  end

  # Types whole lines. What is typed before the next prompt can get lost, on macOS always
  def run(code)
    type(code)
    @line += code.count("\n")
    wait_for_prompt
  end

  def wait_for_prompt = wait(format("%03d>", @line))

  # The dialogs with names and documentation come a little later
  def pause = sleep(1.5)
end

Dir.mktmpdir do |home|
  environment = ENV.keys.grep(/\A(GEM_|BUNDLE|RUBY|IRB|XDG_|BOULE_)/).to_h { [it, nil] }
  environment.update("HOME" => home, "TERM" => "xterm-256color", "LANG" => "C.UTF-8", "PAGER" => "cat", "BOULE_CACHE" => "off",
    "DOTNET_STARTUP_HOOKS" => File.expand_path(hook), "START_PROFILE" => File.expand_path(list))
  PTY.spawn(environment, *boule, "irb", chdir: home) do |output, input, pid|
    Thread.new { sleep 300; Process.kill(:KILL, pid) } # the build is not to wait forever, whatever irb does
    input.winsize = [40, 120]
    irb = Session.new(output, input)
    irb.type("'abc'.upc", "upcase")
    irb.type("\t")
    irb.pause
    irb.type("\t")
    irb.pause
    irb.type("\C-u[1, 2].sele", "select")
    irb.run("\t { |x| x > 1 }\n")
    irb.run("def twice(x)\nx * 2\nend\n")
    irb.run("twice 21\n")
    irb.run("{a: 1, 'b' => [nil, 2.5]}\n")
    irb.run("unknown_name\n")
    irb.run("1 +\n2\n")
    irb.run("puts 'text'\n")
    irb.type("\e[A\e[A\e[B\C-u")
    irb.run("ls 'abc'\n")
    irb.run("require 'json'\n")
    irb.type("exit\n")
    begin
      output.readpartial(10_000) while true
    rescue EOFError, Errno::EIO
    end
    Process.wait(pid)
    $?.success? or fail_with "irb ended with #{$?}"
  end
end
puts "irb-profile: #{File.foreach(list).count} methods"
# it needs the C extension of the gem rbs, which takes clang and Linux to compile
File.foreach(list).any?(/ReplTypeCompletor/) or puts "eng/irb-profile.rb : warning IRBPROFILE: irb completed without types, so the code for that gets no native code"
