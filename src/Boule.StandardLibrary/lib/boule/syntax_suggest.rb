require "boule/syntax"
require "ripper"

module SyntaxSuggest
  # What syntax_suggest uses of the library `prism`, for it alone. Loading all of that and making the tree for each of its many tries takes too
  # long: it stops searching after a second.
  module Prism
    class Parsed
      def initialize(source)
        @source = source
      end

      def failure? = !Boule::Syntax.valid?(@source)
      def errors = Boule::Syntax.parse(@source).errors
    end

    def self.parse(source) = Parsed.new(source)
    def self.lex_compat(source, line: 1) = Ripper.const_get(:LexCompat).new(source, line).result(scanned: false)
  end
  private_constant :Prism
end
