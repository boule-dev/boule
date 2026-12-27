require "yaml"

module Dishes
  autoload :Price, "dishes/price"

  FILE = File.expand_path("../data/dishes.yml", __dir__)

  def self.all = YAML.load_file(FILE)
end
