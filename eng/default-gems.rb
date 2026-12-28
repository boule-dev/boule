# Copies the specifications of the gems of CRuby that Boule has, too, so that RubyGems and Bundler do not install them. Only an installed CRuby
# has these files. Run it after changing eng/gems/gems.json or running eng/update-stdlib.sh, with the version that is named there, and commit the result.
#
# usage: ruby eng/default-gems.rb
require "rubygems"
require "fileutils"
require "json"
library = File.expand_path("../src/Boule.StandardLibrary", __dir__)
to = "#{library}/rubygems/specifications/default"
FileUtils.rm_rf(to)
FileUtils.mkdir_p(to)
# RubyGems and Bundler have the same version
wanted = JSON.load_file("#{__dir__}/gems/gems.json").to_h { |gem| [gem["name"].sub("rubygems-update", "bundler"), gem["version"]] }
wanted.each do |name, version|
  # some come with CRuby as ordinary gems
  file = [Gem.default_specifications_dir, File.dirname(Gem.default_specifications_dir)].map { |d| "#{d}/#{name}-#{version}.gemspec" }.find { |f| File.exist?(f) }
  file ? FileUtils.cp(file, to) : puts("#{name} #{version} does not come with this Ruby")
end
