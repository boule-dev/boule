module Bundler
  VERSION = "4.0.20" # of the Bundler that this Ruby comes with

  def self.bundler_major_version = 4
  def self.gem_version = Gem::Version.create(VERSION)
end
