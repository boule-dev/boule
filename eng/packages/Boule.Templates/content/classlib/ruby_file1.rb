module RubyModule1
  # C#, F# and Visual Basic see the methods whose types are given:
  # this one is RubyModule1.Greet("Ada") there.

  #: (String) -> String
  def self.greet(name) = "Hello, #{name}!"
end
