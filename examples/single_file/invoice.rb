# Published as a single file, which has the standard library and the data files inside. The program reads them as if they were next to it.
require "erb"
require "yaml"

prices = YAML.load_file(File.join(__dir__, "data/prices.yml"))
order = { "apples" => 3, "pears" => 2 }

puts ERB.new(File.read(File.join(__dir__, "data/invoice.erb")), trim_mode: "-").result_with_hash(prices:, order:)
puts "Made with #{Dir.children(File.join(__dir__, "data")).sort.join(" and ")}."
