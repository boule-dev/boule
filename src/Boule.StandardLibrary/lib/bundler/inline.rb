# A Gemfile inside of a program may have to install gems, so this needs CRuby's Bundler.
require "boule/original_bundler"
require File.join(RbConfig::CONFIG["rubylibprefix"], "lib", "bundler", "inline.rb")
