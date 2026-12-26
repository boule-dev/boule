module Journal
  # A String from C# is either a string, which is frozen, or a RubyString, which both languages can change.
  #: (String) -> String
  def self.title(text) = text.split.map(&:capitalize).join(" ")

  # This changes `page`, so it asks for a RubyString.
  #: (RubyString, String) -> void
  def self.write(page, line)
    page << "- " << line << "\n"
  end

  # Returns a String that C# can go on changing. As `String` it would be a string.
  #: (String) -> RubyString
  def self.open(name) = +"# #{title(name)}\n"

  # Without RubyString in its type, a method can be called with both. A string has to be copied before it is changed.
  #: (String) -> String
  def self.shout(text)
    text = +text if text.frozen?
    text.upcase!
    text << "!"
  end
end
