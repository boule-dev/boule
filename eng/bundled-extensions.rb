# Compiles the C extensions of the gems that Boule comes with to IL, as `boule gem install` does, which works on every system. The build runs this with
# the Boule that it has just made. Without clang or on another system than Linux it says so, and these gems cannot be used.
#
# Every extension needs two assemblies of Rilica. They come from the C compiler, too, and go next to Boule first, or each extension would get its own.
#
# usage: boule run eng/bundled-extensions.rb <cache of the gems> <output>
require "fileutils"
require "json"
require "tmpdir"
cache, output = ARGV
list = "#{__dir__}/gems/gems.json"
FileUtils.rm_rf("#{output}/gems") # also those of other versions
FileUtils.rm_rf("#{output}/rilica")
FileUtils.mkdir_p("#{output}/rilica")
require "boule/c_compiler"
require_relative "rilica-interface"
# Downloads it. If that fails, no gem is compiled below, although a second try might work: Boule would not have the two then, and nobody would notice
problem = Boule::CCompiler.problem("il")
unless problem
  from = "#{Boule::CCompiler.directory}/rilica"
  difference = RilicaInterface.difference(from)
  abort("#{RilicaInterface::LIST} : error BOULERILICA: #{difference}") if difference
  RilicaInterface::FILES.product([File.dirname(Boule::CCompiler::OWN), "#{output}/rilica"]) do |f, to|
    FileUtils.rm_f("#{to}/#{f}") # not written over, as another Boule may be running with it
    FileUtils.cp("#{from}/#{f}", to)
  end
end
complete = JSON.load_file(list).select { |gem| gem["extension"] }.map do |gem|
  name = "#{gem["name"]}-#{gem["version"]}"
  said, made = problem, []
  Dir.mktmpdir do |directory|
    next if problem
    install = [RbConfig.ruby, "gem", "install", "--local", "--ignore-dependencies", "--no-document", "--install-dir", directory, "#{cache}/#{name}.gem"]
    # machine code would only work on this system
    said = IO.popen({ "BOULE_C_EXTENSIONS" => "il", "GEM_HOME" => nil, "GEM_PATH" => nil, "RUBYOPT" => nil }, install, err: [:child, :out], &:read)
    made = Dir["lib/**/*.so.dll", base: "#{directory}/gems/#{name}"]
    if made.empty?
      Dir["#{directory}/extensions/**/gem_make.out"].each { |log| puts File.read(log) }
      said = said[/without its C extension: (.*)/, 1] || said
    end
    made.each do |file|
      to = "#{output}/gems/#{name}/#{file}"
      FileUtils.mkdir_p(File.dirname(to))
      FileUtils.cp("#{directory}/gems/#{name}/#{file}", to)
    end
  end
  # the form that MSBuild knows
  puts "#{list} : warning BOULEGEMS: #{name} cannot be used, because its C files are not compiled: #{said}" if made.empty?
  made.any?
end
# without it the next build tries again, as there may be a clang by then
complete.all? ? FileUtils.touch("#{output}/stamp") : FileUtils.rm_f("#{output}/stamp")
