require "yaml"

module Convert
  module Units
    # The file is next to the program after `boule build`, too
    def self.all = @all ||= YAML.load_file(File.expand_path("../../data/units.yml", __dir__))

    #: (Float, String, String) -> Float
    def self.convert(number, from, to)
      units = all.values.find { it.key?(from) } or raise ArgumentError, "unknown unit #{from}"
      factor = units[to] or raise ArgumentError, "#{from} cannot be converted to #{to}"
      number * units[from] / factor
    end
  end
end
