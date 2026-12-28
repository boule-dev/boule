require "digest"

raise LoadError.new("cannot load such file -- digest/blake3").tap { |e| e.instance_variable_set(:@path, "digest/blake3") } if Digest::VERSION == "3.2.1" # new in 3.3

class Digest::BLAKE3 < Digest::Base
  VERSION = LIBRARY_VERSION = "1.8.5".freeze # that of the C code in digest 3.3.1
end
