# Some gems come with Boule, as they do with CRuby. This shows which version a program gets if its Gemfile.lock names another one.
require "rbconfig"
require "tmpdir"

def boule(*arguments)
  puts "$ boule #{arguments.join(" ")}"
  puts IO.popen([RbConfig.ruby, *arguments], err: %i[child out], &:read), ""
end

Dir.mktmpdir do |directory|
  Dir.chdir(directory)
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"strscan\"\n")
  File.write("Gemfile.lock", <<~LOCK)
    GEM
      remote: https://rubygems.org/
      specs:
        strscan (3.2.1)

    PLATFORMS
      ruby

    DEPENDENCIES
      strscan
  LOCK
  File.write("app.rb", "require \"bundler/setup\"\nrequire \"strscan\"\nputs StringScanner::Version\n")

  # Boule has strscan, whose gem is all C, in C#, and it fits one version only. So there is a warning, and the program goes on with that one.
  # Most gems, and psych, bigdecimal, digest and zlib in spite of their C parts, can be newer: `boule bundle update psych` is enough. So can json,
  # date and stringio, whose C files are then compiled, as c_extension.rb shows. Without clang, Boule uses its own, which are also the faster ones.
  boule "app.rb"

  # `-W0` hides all warnings. With the same version in the Gemfile, there is none.
  boule "-W0", "app.rb"
  File.write("Gemfile", "source \"https://rubygems.org\"\ngem \"strscan\", \"3.1.6\"\n")
  File.write("Gemfile.lock", File.read("Gemfile.lock").sub("3.2.1", "3.1.6").sub(/strscan\n\z/, "strscan (= 3.1.6)\n"))
  boule "app.rb"
end
