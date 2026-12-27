# Copies the specifications of the gems of CRuby that Boule has, too, so that RubyGems and Bundler do not install them. Only an installed CRuby
# has these files. Run it after eng/update-stdlib.sh, with the version that is named there, and commit the result.
#
# usage: ruby eng/default-gems.rb
require "rubygems"
require "fileutils"
library = File.expand_path("../src/Boule.StandardLibrary", __dir__)
module Boule; end
load "#{library}/lib/boule/own_gems.rb"
to = "#{library}/rubygems/specifications/default"
FileUtils.rm_rf(to)
FileUtils.mkdir_p(to)
wanted = Boule::OWN_GEMS.to_h { |name, (version, _)| [name, version] }
wanted["bundler"] = Dir.children("#{library}/rubygems/gems").first.delete_prefix("bundler-")
wanted.each do |name, version|
  # some come with CRuby as ordinary gems
  file = [Gem.default_specifications_dir, File.dirname(Gem.default_specifications_dir)].map { |d| "#{d}/#{name}-#{version}.gemspec" }.find { |f| File.exist?(f) }
  file ? FileUtils.cp(file, to) : puts("#{name} #{version} does not come with this Ruby")
end
