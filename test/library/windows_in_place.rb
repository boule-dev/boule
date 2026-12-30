# -i on Windows, where the name of a file that is deleted while it is open can stay taken. packages_smoke.py runs this.
require "rbconfig"
require "tmpdir"

Dir.mktmpdir do |directory|
  Dir.chdir(directory) do
    bad = 200.times.reject do |i|
      File.binwrite("a", "one\ntwo\n#{i}\n")
      File.binwrite("b", "three\n")
      suffix = i.odd? ? ".bak" : ""
      ARGV.replace(%w[a b])
      ARGF.inplace_mode = suffix
      screen = $stdout
      ARGF.each_line { |line| print line.upcase }
      $stdout.close
      $stdout = screen
      left = Dir.children(".").sort
      wanted = suffix == "" ? %w[a b] : %w[a a.bak b b.bak]
      good = left == wanted && File.read("a") == "ONE\nTWO\n#{i}\n" && File.read("b") == "THREE\n" && (suffix == "" || File.read("a.bak") == "one\ntwo\n#{i}\n")
      Dir.each_child(".") { |name| File.delete(name) }
      good
    end
    File.write("c", "colour\n")
    ran = system(RbConfig.ruby, "-i", "-pe", 'gsub("colour", "color")', "c")
    puts bad.empty? && ran && File.read("c") == "color\n" && Dir.children(".") == ["c"] ? "ok" : "FAIL #{bad} #{ran} #{Dir.children(".")}"
  end
end
