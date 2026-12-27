# The gems of the Gemfile are in the DLL, with their data files, so `require` finds them. There is no need for bundler/setup.
require "dishes"

module Menu
  #: () -> Array[String]
  def self.lines = Dishes.all.map { |name, cents| "#{name}: #{Dishes::Price.format(cents)}" }

  #: () -> String
  def self.version = Gem.loaded_specs["dishes"].version.to_s
end
