# JSON::Ext::ParserConfig, which is parser.so in CRuby, is in JsonParser.cs.
module JSON
  module Ext
    class ParserConfig; end
  end
end
Primitive.load_library "JsonParser"
