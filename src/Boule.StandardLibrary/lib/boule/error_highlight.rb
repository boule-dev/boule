require "boule/only_ractor"

# error_highlight/base asks RubyVM for the place of an error, and searches the syntax tree of Prism. Boule has no RubyVM, and the library `prism`
# takes longer to load than all the rest of an error message. So this library, and only this one, gets the part of both that it uses, made of
# Boule::Syntax.
module ErrorHighlight
  module RubyVM
    module AbstractSyntaxTree
      # Nothing is one, all come from Prism.
      class Node; end

      def self.of(location, keep_script_lines: false)
        path = location.absolute_path
        id = Primitive.node_id(location)
        return unless path && id

        Boule::ErrorNode.find(id, File.binread(path))
      end
    end
  end

  module Prism
    module ConstantPathNode; end
    module ConstantReadNode; end

    # What a program gives to ErrorHighlight.spot is from the library.
    module Node
      def self.===(node)
        return false unless defined?(::Prism::Node) && ::Prism::Node === node

        ::Prism::ConstantPathNode.include(ConstantPathNode)
        ::Prism::ConstantReadNode.include(ConstantReadNode)
        true
      end
    end
  end

  Ractor = Boule::OnlyRactor
  private_constant :RubyVM, :Prism, :Ractor
end

module Boule
  # The nodes that ErrorHighlight::Spotter takes, for the library itself and for Boule.error_place.
  module ErrorNode
    def self.find(id, code)
      require "boule/syntax"
      kinds = ErrorHighlight.const_get(:Prism)
      Syntax::ConstantPathNode.include(kinds::ConstantPathNode)
      Syntax::ConstantReadNode.include(kinds::ConstantReadNode)
      Syntax.find(id, code)
    end
  end
end
