# New in digest 3.3: require finds this file only with such a version (IsOfNewerDigest in Features.cs)
require "digest"

class Digest::BLAKE3 < Digest::Base
  VERSION = LIBRARY_VERSION = "1.8.5".freeze # that of the C code in digest 3.3.1
end
