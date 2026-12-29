# Usage: ruby ractor_test.rb DIRECTORY, with ractor_test.so and openssl_test.so in it. Prints the same for CRuby and Boule.
Warning[:experimental] = false
$:.unshift ARGV[0]
require "openssl_test"
require "ractor_test"

A, B = OpensslTest, RactorTest

# each extension has its own
p A.keep(8), B.keep(16)
p A.keep(24), B.keep(32)
p A.keep_value("a"), B.keep_value("b")
p A.keep_value("c"), B.keep_value("d")
# and in each Ractor another one
p Ractor.new { [A.keep(40), B.keep(48), A.keep_value(1), B.keep_value(2)] }.value
p Thread.new { [A.keep(56), B.keep(64)] }.value
p A.keep(0), B.keep(0)
