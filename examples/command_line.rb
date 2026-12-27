#!/usr/bin/env boule
# Boule takes the options of CRuby's `ruby`, so a script can start with the line above, and one-liners work.
# RbConfig.ruby is the program that runs this file.

require "rbconfig"

LOG = "ok 12\nerror 7\nok 30\nerror 5\n"

def boule(*options, input: LOG)
  puts "$ boule #{options.map { it.match?(/[^\w.=-]/) ? "'#{it}'" : it }.join(" ")}"
  IO.popen([RbConfig.ruby, *options], "r+") do |program|
    program.write(input)
    program.close_write
    puts program.read
  end
end

boule "-e", "puts 6 * 7"
boule "-r", "json", "-e", "puts JSON.generate([1, nil])"
boule "-ne", "print if /error/"                              # for each line; -p also prints it
boule "-lane", "BEGIN { sum = 0 }; sum += $F[1].to_i; END { puts sum }"
boule "-s", "-", "-name=Ruby", input: "puts \"Hello, \#{$name}!\"" # "-" reads the program from standard input
boule "-c", "-e", "puts 1"

# options for every program
ENV["RUBYOPT"] = "-r set -W0"
boule "-e", "p $VERBOSE"
