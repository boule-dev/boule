# Libraries that CRuby installs as gems come with Boule, too: csv, matrix, prime, rexml, drb, minitest and others. `boule irb` starts irb.
require "csv"
require "matrix"
require "prime"
require "rexml/document"

stones = CSV.parse(<<~DATA, headers: true, converters: :numeric)
  name,carat,price
  Ruby,1.5,1200
  Sapphire,2.0,900
DATA
stones.each { |row| puts "#{row["name"]}: #{(row["price"] / row["carat"]).round} per carat" }

list = REXML::Document.new("<stones/>")
stones.each { |row| list.root.add_element("stone", "carat" => row["carat"].to_s).text = row["name"] }
puts list

puts Matrix[[2, 1], [1, 3]].determinant, Prime.each(20).to_a.inspect

# As in CRuby, a program under Bundler only finds those that its Gemfile names, and a newer version that is installed goes first
puts Gem.loaded_specs["csv"].full_name
