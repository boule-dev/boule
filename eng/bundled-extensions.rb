# Compiles the C extensions of the gems that Boule comes with to IL, as `boule gem install` does, which works on every system. The build runs this with
# the Boule that it has just made. Without clang or on another system than Linux it says so, and these gems cannot be used.
#
# usage: boule run eng/bundled-extensions.rb <cache of the gems> <output>
require "fileutils"
require "json"
require "tmpdir"
cache, output = ARGV
list = "#{__dir__}/gems/gems.json"
FileUtils.rm_rf("#{output}/gems") # also those of other versions
FileUtils.mkdir_p(output)
complete = JSON.load_file(list).select { |gem| gem["extension"] }.map do |gem|
  name = "#{gem["name"]}-#{gem["version"]}"
  Dir.mktmpdir do |directory|
    install = [RbConfig.ruby, "gem", "install", "--local", "--ignore-dependencies", "--no-document", "--install-dir", directory, "#{cache}/#{name}.gem"]
    # machine code would only work on this system
    said = IO.popen({ "BOULE_C_EXTENSIONS" => "il", "GEM_HOME" => nil, "GEM_PATH" => nil, "RUBYOPT" => nil }, install, err: [:child, :out], &:read)
    made = Dir["lib/**/*.so.dll", base: "#{directory}/gems/#{name}"]
    if made.empty?
      reason = said[/without its C extension: (.*)/, 1] || said
      Dir["#{directory}/extensions/**/gem_make.out"].each { |log| puts File.read(log) }
      puts "#{list} : warning BOULEGEMS: #{name} cannot be used, because its C files are not compiled: #{reason}" # the form that MSBuild knows
    end
    made.each do |file|
      to = "#{output}/gems/#{name}/#{file}"
      FileUtils.mkdir_p(File.dirname(to))
      FileUtils.cp("#{directory}/gems/#{name}/#{file}", to)
    end
    made.any?
  end
end
# without it the next build tries again, as there may be a clang by then
complete.all? ? FileUtils.touch("#{output}/stamp") : FileUtils.rm_f("#{output}/stamp")
