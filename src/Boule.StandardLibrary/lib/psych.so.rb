# The part of psych that is written in C in CRuby. Here it is in Psych.cs, YamlScanner.cs, YamlParser.cs and YamlEmitter.cs.
module Psych
  BACKEND = "libyaml" unless VERSION.start_with?("5.3.")

  class Parser
    ANY = 0 # finds out the encoding
    UTF8 = 1
    UTF16LE = 2
    UTF16BE = 3
  end

  class Handler; end
  class Emitter < Handler; end
  class ClassLoader; end

  module Visitors
    class Visitor; end
    class YAMLTree < Visitor; end
    class ToRuby < Visitor; end
  end
end
require "psych/syntax_error"
Primitive.load_library "Psych"
