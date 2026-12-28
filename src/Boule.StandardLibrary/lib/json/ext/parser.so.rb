# JSON::Ext::ParserConfig, which is parser.so in CRuby, is in JsonParser.cs.
require "json/common"

module JSON
  module Ext
    class Parser; end
    class ParserConfig; end
  end
end
Primitive.load_library "JsonParser"
