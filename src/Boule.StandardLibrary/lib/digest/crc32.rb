# New in digest 3.3: require finds this file only with such a version (IsOfNewerDigest in Features.cs)
require "digest"

class Digest::CRC32 < Digest::Base; end
