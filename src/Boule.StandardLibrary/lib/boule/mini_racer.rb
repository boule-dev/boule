# The gem mini_racer has a second C extension that loads the first one itself, with other flags for dlopen than CRuby's. Such a file only works if Boule
# loads it. So `require "mini_racer_loader"` finds that it is there already.
# RT.RequireFile runs this file after the gem's mini_racer/version.rb.
if defined?(MiniRacer::VERSION) && !defined?(MiniRacer::Loader)
  module MiniRacer
    module Loader
      def self.load(file) = require(file)
    end
  end
  $LOADED_FEATURES << "mini_racer_loader.rb"
end
