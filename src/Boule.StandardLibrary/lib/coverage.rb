require "coverage.so"

module Coverage
  # That of CRuby asks RubyVM::InstructionSequence.
  def self.line_stub(file)
    lines = File.foreach(file).map { nil }
    __statements(file).each { |number| lines[number - 1] = 0 }
    lines
  end
end
