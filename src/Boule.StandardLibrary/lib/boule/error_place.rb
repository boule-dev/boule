require "error_highlight"

module Boule
  # Which part of a line an error comes from, for code that is not in a file, such as a compiled template.
  #
  # +location+ is a Thread::Backtrace::Location, and +source+ the whole code that it is in, as it was given to +eval+ or +module_eval+, whatever file and line
  # were given with it. Returns a Hash as ErrorHighlight.spot does, whose lines and columns are those in +source+, or nil if the place is not known.
  # Raises a TypeError if +location+ is something else, or +source+ is neither a String nor has +to_str+.
  #
  # Gems may use this method, so it has to stay as it is.
  def self.error_place(location, source)
    source = String.new(source) # calls to_str
    id = Primitive.node_id(location) or return
    node = ErrorNode.find(id, source) or return
    ErrorHighlight.const_get(:Spotter).new(node).spot
  rescue SyntaxError, ArgumentError # it is other code, or has an encoding that no program can have
    nil
  end
end
