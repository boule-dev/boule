# Regular expressions beyond the basics: boule run examples/regexes.rb

# Named groups become variables
if /(?<year>\d+)-(?<month>\d+)/ =~ "Released 2026-12-25"
  puts "#{month}/#{year}"
end

# Scripts, emoji and what a reader sees as one character
text = "Ruby 寶石 🇹🇼 👨‍👩‍👧 é"
p text.scan(/\p{Han}+/), text.scan(/\p{Regional_Indicator}{2}|\p{Emoji_Presentation}/)
p text.scan(/\X/).last(5)

# \w is ASCII only, unless (?u) says otherwise
p "naïve"[/\w+/], "naïve"[/(?u)\w+/]

# A pattern that calls itself: balanced parentheses, and palindromes, where \k<c+0> is the letter of the same level
p "f(a(b)c)(d"[/(?<pair>\((?:[^()]|\g<pair>)*\))/]
palindrome = /\A(?<p>|.|(?:(?<c>.)\g<p>\k<c+0>))\z/
p %w[reviver rubies racecar].grep(palindrome)

# Sets can be cut out of each other
p "programming language".scan(/[a-z&&[^aeiou]]+/).first(3)

# Text in other encodings
old = "寶石 Ruby".encode("Big5")
word = Regexp.new("寶石".encode("Big5"))
p old =~ word, old.match(/Ruby/).begin(0), word.encoding
begin
  old =~ /寶石/
rescue Encoding::CompatibilityError => e
  puts e.message
end

# Mistakes are found when the program is loaded, here in a string
begin
  eval('/[z-a]/')
rescue SyntaxError => e
  puts e.message[/[^:]+: \/.*/].strip
end
