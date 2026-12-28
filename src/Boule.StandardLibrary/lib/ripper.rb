# frozen_string_literal: true

# CRuby's Ripper is a C extension made from CRuby's own parser. This one belongs to
# Boule: it takes the syntax tree and the tokens from the C library of Prism, which
# Boule's compiler uses, too (boule/syntax.rb), and calls the events (on_ident,
# on_call...) in the order of CRuby's (ripper/walker.rb and events.rb).
# ripper/tokens.rb turns the tokens into those of Ripper.lex. The library `prism` is not needed.
#
# core.rb, walker.rb, tokens.rb, lexer.rb, filter.rb and sexp.rb began as Prism::Translation::Ripper
# of Prism 2.3.0 (MIT license, https://github.com/ruby/prism).
require "boule/syntax"

class Ripper
  Syntax = Boule::Syntax
  private_constant :Syntax
end

require_relative "ripper/core"
require_relative "ripper/walker"
require_relative "ripper/events"
require_relative "ripper/tokens"
require_relative "ripper/lexer"
require_relative "ripper/filter"
require_relative "ripper/sexp"
require_relative "ripper/pattern"

class Ripper
  Events.remember(SexpBuilder)
  Events.remember(SexpBuilderPP)
end
