# `boule gem` and `boule bundle` are CRuby's RubyGems and Bundler. This makes a small gem, installs it and uses it.
# Most gems come from https://rubygems.org instead: `boule gem install rake`, or `boule bundle install` with a Gemfile.
require "rbconfig"
require "tmpdir"

def boule(*arguments)
  puts "$ boule #{arguments.join(" ").sub(RbConfig.ruby, "boule")}"
  puts IO.popen([RbConfig.ruby, *arguments], err: %i[child out], &:read), ""
end

Dir.mktmpdir do |directory|
  Dir.chdir(directory)
  ENV["BUNDLE_SILENCE_ROOT_WARNING"] = "true"
  ENV["GEM_HOME"] = "#{directory}/gems" # without this, gems go to the user's directory

  Dir.mkdir("lib")
  File.write("lib/greeter.rb", "module Greeter\n  def self.greet(name) = \"Hello, \#{name}!\"\nend\n")
  File.write("greeter.gemspec", <<~RUBY)
    Gem::Specification.new do |s|
      s.name, s.version, s.authors = "greeter", "1.0.0", ["me"]
      s.summary, s.license, s.homepage = "Says hello", "MIT", "https://example.com"
      s.required_ruby_version = ">= 3.0"
      s.files = ["lib/greeter.rb"]
    end
  RUBY
  boule "gem", "build", "greeter.gemspec"
  boule "gem", "install", "--local", "greeter-1.0.0.gem"

  File.write("app.rb", "require \"greeter\"\nputs Greeter.greet(\"gem\")\n")
  boule "app.rb"

  # with Bundler, a Gemfile says what a program needs, and Gemfile.lock keeps the versions
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"greeter\", \"~> 1.0\"\n")
  boule "bundle", "install", "--local"
  boule "bundle", "exec", RbConfig.ruby, "app.rb"
  File.write("app.rb", "require \"bundler/setup\"\nrequire \"greeter\"\nputs Greeter.greet(\"Bundler\")\n")
  boule "app.rb"
end
