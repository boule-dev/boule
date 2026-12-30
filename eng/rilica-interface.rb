# What compiled C extensions use of Rilica's two assemblies. Boule has these, and extensions that are installed already go on using those of a newer Boule, so nothing in
# rilica-interface.txt may go away or change. Rilica itself promises nothing.
#
#   boule run eng/rilica-interface.rb <directory with the two assemblies>           compares them with the list, as eng/bundled-extensions.rb does in every build
#   boule run eng/rilica-interface.rb <directory with the two assemblies> update    adds what is new, so that it has to stay from now on
module RilicaInterface
  LIST = "#{__dir__}/rilica-interface.txt"
  FILES = %w[Rilica.Runtime.dll Rilica.LinuxSyscalls.dll]
  # In the second one, what the compiler and src/Boule.CApi name. The rest is not for others
  CALLED = %w[LibraryStart SyscallImports LinuxSyscallHost]

  module_function

  def members(directory)
    context = DotNet::System::Runtime::Loader::AssemblyLoadContext.new("rilica-interface")
    runtime, calls = FILES.map { |f| context.load_from_assembly_path(File.expand_path(f, directory)) }
    types = runtime.get_exported_types.to_a + CALLED.map { |t| calls.get_type("Rilica.LinuxSyscalls.#{t}") }
    types.flat_map { |t| t.get_members.to_a.select { |m| m.declaring_type.equals(t) }.map { |m| "#{t.full_name}: #{describe(m)}" } }.uniq.sort
  end

  # Constants with their values, as the compiler copies these into extensions
  def describe(member)
    case member
    when DotNet::System::Reflection::FieldInfo
      member.is_literal ? "const #{member} = #{member.get_raw_constant_value}" : "#{"static " if member.is_static}#{member}"
    when DotNet::System::Reflection::MethodBase then "#{"static " if member.is_static}#{member}"
    else member.to_s
    end
  end

  def recorded = File.readlines(LIST, chomp: true)

  # What is wrong with these assemblies, or nil
  def difference(directory, only_missing: false)
    now = members(directory)
    missing, new = recorded - now, now - recorded
    return "extensions that are installed already would not find #{missing.join(", ")}" if missing.any?
    "`boule run eng/rilica-interface.rb #{directory} update` has to add #{new.join(", ")}" if new.any? && !only_missing
  end
end

if $0 == __FILE__
  directory, update = ARGV
  difference = RilicaInterface.difference(directory, only_missing: update) and abort(difference)
  File.write(RilicaInterface::LIST, RilicaInterface.members(directory).map { |m| "#{m}\n" }.join) if update
end
