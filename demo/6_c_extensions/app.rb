# Gems written in C. `bundle install` compiled their C files, and those of libxml2, to .NET code.
require "bundler/setup"
require "nokogiri"
require "bcrypt"

# broken HTML, repaired by libxml2
page = Nokogiri::HTML4(<<~HTML)
  <h1>Rubies</h1>
  <ul>
    <li data-carats=25>Sunrise Ruby
    <li data-carats=200><b>Boule
  </ul>
HTML

page.css("li").each { puts "#{it.text.strip}: #{it["data-carats"]} ct" }
puts page.at_xpath("//li[@data-carats > 100]").to_html
puts "libxml2 #{Nokogiri::LIBXML_LOADED_VERSION}"

password = BCrypt::Password.create("verneuil")
puts "#{password[0, 7]}... #{password == "verneuil"} #{password == "corundum"}"

# where the C code is
puts $LOADED_FEATURES.grep(/(nokogiri|bcrypt_ext)\.so/).map { File.basename(it) }
