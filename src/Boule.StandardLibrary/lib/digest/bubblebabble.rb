require "digest"

# Digests as words that people can pronounce, as ssh-keygen -B shows them
module Digest
  VOWELS = "aeiouy"
  CONSONANTS = "bcdfghklmnprstvzx"
  private_constant :VOWELS, :CONSONANTS

  def self.bubblebabble(string)
    bytes = Primitive.str(string).bytes
    result = "x".b
    seed = 1
    bytes.each_slice(2) do |a, b|
      result << VOWELS[((a >> 6) + seed) % 6] << CONSONANTS[a >> 2 & 15] << VOWELS[((a & 3) + seed / 6) % 6]
      return result << "x" unless b
      result << CONSONANTS[b >> 4] << "-" << CONSONANTS[b & 15]
      seed = (seed * 5 + a * 7 + b) % 36
    end
    result << VOWELS[seed % 6] << "x" << VOWELS[seed / 6] << "x"
  end

  class Class
    def self.bubblebabble(...) = Digest.bubblebabble(digest(...))
  end

  module Instance
    def bubblebabble = Digest.bubblebabble(digest)
  end
end
