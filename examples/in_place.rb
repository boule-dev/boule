# -i changes the files on the command line: whatever the program prints replaces them, as with CRuby's `ruby`:
#   boule -i.bak -pe 'gsub("colour", "color")' *.txt
# -p prints each line after the code, and .bak is what the names of the originals get. With only -i they are gone.
require "rbconfig"
require "tmpdir"

def show(name) = puts("#{name}:", File.read(name).gsub(/^/, "  "))

Dir.mktmpdir do |directory|
  Dir.chdir(directory) do
    File.write("one.txt", "colour\nred\n")
    File.write("two.txt", "red\n# old\nblue\n")

    system(RbConfig.ruby, "-i.bak", "-pe", 'gsub("colour", "color")', "one.txt", "two.txt")
    show "one.txt"
    show "one.txt.bak"

    # without -p, only what the code prints is left
    system(RbConfig.ruby, "-i", "-ne", 'print unless /^#/', "two.txt")
    show "two.txt"

    # a program can do the same with ARGF
    ARGV.replace(["two.txt"])
    ARGF.inplace_mode = ""
    screen = $stdout
    ARGF.each_line(chomp: true) { |line| puts "#{ARGF.lineno} #{line}" }
    $stdout.close # it is the new file until then
    $stdout = screen
    show "two.txt"
  end
end
