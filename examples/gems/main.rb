# Gems with Bundler. `bundle install` of CRuby writes Gemfile.lock and installs the gems; Boule finds them where it put them.
# The gem here is a directory next to this file, so that there is nothing to install.

# only needed because this may run in another directory
ENV["BUNDLE_GEMFILE"] ||= File.expand_path("Gemfile", __dir__)
require "bundler/setup"
Bundler.require

puts Greeting.for("gems")

gem = Gem.loaded_specs["greeting"]
puts "#{gem.name} #{gem.version}: #{gem.summary}"
puts gem.version >= Gem::Version.new("1.10") ? "new" : "old"

# only the gems of the Gemfile and what they need can be used
begin
  gem "rails"
rescue LoadError => e
  puts e.message
end
