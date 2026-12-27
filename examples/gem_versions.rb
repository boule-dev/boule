# Some gems come with Boule, as they do with CRuby. This shows which version a program gets if its Gemfile.lock names another one.
require "rbconfig"
require "tmpdir"

def boule(*arguments)
  puts "$ boule #{arguments.join(" ")}"
  puts IO.popen([RbConfig.ruby, *arguments], err: %i[child out], &:read), ""
end

Dir.mktmpdir do |directory|
  Dir.chdir(directory)
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"json\"\n")
  File.write("Gemfile.lock", <<~LOCK)
    GEM
      remote: https://rubygems.org/
      specs:
        json (3.3.2)

    PLATFORMS
      ruby

    DEPENDENCIES
      json
  LOCK
  File.write("app.rb", "require \"bundler/setup\"\nrequire \"json\"\nputs JSON.generate(version: JSON::VERSION)\n")

  # Boule has the C part of json in C#, and it fits one version only. So there is a warning, and the program goes on with that one.
  # Most gems, and psych, bigdecimal and fiddle in spite of their C parts, can be newer: `boule bundle update psych` is enough.
  boule "app.rb"

  # `-W0` hides all warnings. With the same version in the Gemfile, there is none.
  boule "-W0", "app.rb"
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"json\", \"2.18.3\"\n")
  File.write("Gemfile.lock", File.read("Gemfile.lock").sub("3.3.2", "2.18.3").sub(/json\n\z/, "json (= 2.18.3)\n"))
  boule "app.rb"
end
