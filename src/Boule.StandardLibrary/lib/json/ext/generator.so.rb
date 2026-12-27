# JSON::Ext::Generator, which is generator.so in CRuby, is in JsonGenerator.cs.
require "json/common"

module JSON
  module Ext
    module Generator
      class State; end
      module GeneratorMethods
        module Object; end
        module Hash; end
        module Array; end
        module Integer; end
        module Float; end
        module String; end
        module TrueClass; end
        module FalseClass; end
        module NilClass; end
      end
    end
  end
end
Primitive.load_library "JsonGenerator"
require "json/ext/generator/state"
