module Tiny
  VERSION = "1.2.3"
  autoload :Later, "tiny/later"

  def self.words = File.read("#{__dir__}/tiny/words.txt").split
end
