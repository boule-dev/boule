# Talking to the terminal: its size, single keys, passwords and colours. Run it in a terminal.
require "io/console"

terminal = IO.console
unless terminal
  puts "This program has no terminal, for example because it runs in a pipeline."
  exit
end

rows, columns = terminal.winsize
terminal.puts "The terminal has #{rows} rows and #{columns} columns.", "=" * columns

password = terminal.getpass("A password, which does not appear: ")
terminal.puts "It has #{password.to_s.size} characters."

# A menu: getch returns each key at once, and those with arrows send several characters
choices = ["Ruby", "Corundum", "Spinel"]
chosen = 0
terminal.puts "Choose with the arrow keys and Enter:"
loop do
  choices.each_with_index do |name, i|
    terminal.erase_line(2)
    terminal.puts(i == chosen ? "\e[7m #{name} \e[m" : " #{name} ")
  end
  key = terminal.getch
  key << terminal.getch << terminal.getch if key == "\e"
  case key
  when "\e[A" then chosen = (chosen - 1) % choices.size
  when "\e[B" then chosen = (chosen + 1) % choices.size
  when "\r", "\n" then break
  when "\u0003", "\u0004", nil then exit 1 # Ctrl+C is a key here, not a signal
  end
  terminal.cursor_up(choices.size)
end
terminal.puts "You chose #{choices[chosen]}."

terminal.print "Press any key within three seconds: "
key = terminal.getch(min: 0, time: 3)
terminal.puts key ? "that was #{key.inspect}." : "too late."
