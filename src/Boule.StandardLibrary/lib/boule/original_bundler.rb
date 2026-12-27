# CRuby's Bundler, for the command bundle
require "boule/original_rubygems"
require "bundler"

module Bundler::SharedHelpers
  prepend(Module.new do
    private

    # Programs that `bundle exec` starts get the small Bundler that they have without it, too. It starts faster.
    def set_rubyopt
      options = ENV["RUBYOPT"].to_s
      Bundler::SharedHelpers.set_env("RUBYOPT", "-rbundler/setup #{options}".strip) unless options.include?("-rbundler/setup")
    end

    def set_rubylib = nil
  end)
end

class Bundler::RubygemsIntegration
  prepend(Module.new do
    def mark_loaded(spec)
      Primitive.gem_in_use(spec.name, spec.full_gem_path)
      super
    end
  end)
end
