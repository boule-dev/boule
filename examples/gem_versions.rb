# Some gems come with Boule, as they do with CRuby. This shows which version a program gets if its Gemfile.lock names another one.
require "rbconfig"
require "tmpdir"

def boule(*arguments)
  puts "$ boule #{arguments.join(" ")}"
  puts IO.popen([RbConfig.ruby, *arguments], err: %i[child out], &:read), ""
end

Dir.mktmpdir do |directory|
  Dir.chdir(directory)
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"prism\"\n")
  File.write("Gemfile.lock", <<~LOCK)
    GEM
      remote: https://rubygems.org/
      specs:
        prism (2.3.0)

    PLATFORMS
      ruby

    DEPENDENCIES
      prism
  LOCK
  File.write("app.rb", "require \"bundler/setup\"\nrequire \"prism\"\nputs Prism::VERSION\n")

  # What Boule has in place of the C part of prism fits one version only. So there is a warning, and the program goes on with that one.
  # Most gems, and psych, bigdecimal, strscan and zlib in spite of their C parts, can be newer: `boule bundle update psych` is enough. So can json,
  # date, stringio and openssl, whose C files are then compiled, as c_extension.rb shows. Without clang, Boule uses its own, which are mostly faster, too.
  boule "app.rb"

  # `-W0` hides all warnings. With the same version in the Gemfile, there is none.
  boule "-W0", "app.rb"
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"prism\", \"1.8.2\"\n")
  File.write("Gemfile.lock", File.read("Gemfile.lock").sub("2.3.0", "1.8.2").sub(/prism\n\z/, "prism (= 1.8.2)\n"))
  boule "app.rb"
end
