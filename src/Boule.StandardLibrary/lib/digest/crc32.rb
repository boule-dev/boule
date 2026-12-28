require "digest"

raise LoadError.new("cannot load such file -- digest/crc32").tap { |e| e.instance_variable_set(:@path, "digest/crc32") } if Digest::VERSION == "3.2.1" # new in 3.3

class Digest::CRC32 < Digest::Base; end
