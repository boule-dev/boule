# What CRuby has in digest.c. The hash functions are in Digest.cs.
module Digest
  module Instance
    def update(string) = raise("#{self.class} does not implement update()")
    alias << update
    def reset = raise("#{self.class} does not implement reset()")
    def block_length = raise("#{self.class} does not implement block_length()")
    private def finish = raise("#{self.class} does not implement finish()")

    def new = clone.tap(&:reset)

    # Of the string, or if there is none, of what was given to update.
    def digest(string = (none = true; nil)) = __digest(none, string)
    def digest! = __finish
    def hexdigest(string = (none = true; nil)) = Digest.hexencode(__digest(none, string))
    def hexdigest! = Digest.hexencode(__finish)
    def to_s = hexdigest
    def inspect = "#<#{self.class}: #{Digest.hexencode(__digest(true, nil))}>"
    def digest_length = Primitive.str(__digest(true, nil)).bytesize
    def length = digest_length
    alias size length

    def ==(other)
      return Primitive.str(__digest(true, nil)) == Primitive.str(other.__send__(:__digest, true, nil)) if Instance === other
      other = String.try_convert(other)
      !other.nil? && Primitive.str(to_s) == other
    end

    # The methods above do not call each other, so that a class can define some of them anew.
    private def __digest(none, string)
      return clone.__send__(:finish) if none
      reset
      update(string)
      __finish
    end

    private def __finish
      value = finish
      reset
      value
    end
  end

  class Class
    include Instance

    def initialize = self

    def self.digest(string = (none = true; nil), *arguments)
      raise ArgumentError, "no data given" if none
      new(*arguments).digest(Primitive.str(string))
    end

    def self.hexdigest(...) = Digest.hexencode(digest(...))
  end

  class Base < Class; end
end

Primitive.load_library "Digest"
