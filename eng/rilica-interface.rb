# What compiled C extensions use of Rilica's two assemblies. Boule has these, and extensions that are installed already go on using those of a newer Boule, so nothing in
# rilica-interface.txt may go away or change. Rilica itself promises nothing.
#
#   boule run eng/rilica-interface.rb <directory with the two assemblies>           says what is missing there. eng/bundled-extensions.rb calls this in every build
#   boule run eng/rilica-interface.rb <directory with the two assemblies> update    adds what is new, for the next versions
module RilicaInterface
  LIST = "#{__dir__}/rilica-interface.txt"
  FILES = %w[Rilica.Runtime.dll Rilica.LinuxSyscalls.dll]
  # In the second one, what the compiler and src/Boule.CApi name. The rest is not for others
  CALLED = %w[LibraryStart SyscallImports LinuxSyscallHost]

  def self.members(directory)
    context = DotNet::System::Runtime::Loader::AssemblyLoadContext.new("rilica-interface")
    runtime, calls = FILES.map { |f| context.load_from_assembly_path(File.expand_path(f, directory)) }
    types = runtime.get_exported_types.to_a + CALLED.map { |t| calls.get_type("Rilica.LinuxSyscalls.#{t}") }
    types.flat_map { |t| t.get_members.to_a.select { |m| m.declaring_type.equals(t) }.map { |m| "#{t.full_name}: #{m}" } }.uniq.sort
  end

  def self.missing(directory) = File.readlines(LIST, chomp: true) - members(directory)
end

if $0 == __FILE__
  directory, update = ARGV
  missing = RilicaInterface.missing(directory)
  abort("Extensions that are installed already would not find:\n#{missing.join("\n")}") if missing.any?
  File.write(RilicaInterface::LIST, RilicaInterface.members(directory).map { |m| "#{m}\n" }.join) if update
end
