# Files, directories and environment variables.
root = File.join(ENV.fetch("TMPDIR", "/tmp"), "boule-example-#{rand(1 << 60)}")
Dir.mkdir(root)

begin
  Dir.chdir(root) do
    Dir.mkdir("notes")
    File.write("notes/monday.md", "# Monday\nBuy tea\n")
    File.write("notes/friday.md", "# Friday\n")
    File.write("todo.txt", "nothing\n")

    p Dir.glob("**/*.{md,txt}")
    p Dir.children("notes").sort
    Dir.glob("*.md", base: "notes") do |name|
      puts "#{File.basename(name, ".md")}: #{File.size(File.join("notes", name))} bytes"
    end
    puts File.read("notes/monday.md").lines.last

    # an error of the system is a class of its own under Errno
    begin
      File.read("notes/sunday.md")
    rescue Errno::ENOENT => e
      puts "#{e.class}, number #{e.errno}: #{e.message}"
    end
    begin
      Dir.rmdir("notes")
    rescue SystemCallError => e
      puts e.message
    end
    Dir.each_child("notes") { |name| File.delete("notes/#{name}") }
    Dir.rmdir("notes")
    p Dir.exist?("notes")
  end
ensure
  Dir.each_child(root) { |name| File.delete(File.join(root, name)) }
  Dir.rmdir(root)
end

ENV["BOULE_EXAMPLE"] = "tea"
puts ENV["BOULE_EXAMPLE"]
puts ENV.fetch("BOULE_NOT_SET") { |name| "#{name} has no value" }
p ENV.to_h.slice("BOULE_EXAMPLE")
ENV.delete("BOULE_EXAMPLE")
p ENV.key?("BOULE_EXAMPLE")
