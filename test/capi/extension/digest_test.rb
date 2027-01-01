# Uses digest_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "digest"
require "#{ARGV[0]}/digest_test"

def t(name)
  puts "#{name}: #{yield.inspect}"
rescue Exception => e
  puts "#{name}: #{e.class}: #{e.message}"
end

[Digest::Sum, Digest::Other, Digest::Cast].each do |c|
  t("abc") { c.hexdigest("abc") }
  t("empty") { c.hexdigest("") }
  t("long") { c.hexdigest("\xFF\0b" * 30_000) }
  t("parts") { d = c.new; d << "a"; d.update("bc"); [d.hexdigest, d.hexdigest!, d.hexdigest] }
  t("lengths") { d = c.new; [d.digest_length, d.block_length, d.size, d.digest.encoding] }
  t("copy") { d = c.new; d << "a"; e = d.dup; d << "b"; e << "c"; [d, e, d == c.new.update("ab"), d == e] }
  t("reset") { d = c.new; d << "a"; d.reset; d.to_s }
  t("no String") { c.new << 5 }
  t("other copy") { c.new.send(:initialize_copy, Digest::MD5.new) }
  t("copy to another") { Digest::MD5.new.send(:initialize_copy, c.new) }
  t("frozen") { c.new.freeze.send(:initialize_copy, c.new) }
  t("child") { Class.new(c).hexdigest("abc") }
  t("variables") { c.instance_variables }
  t("threads") { Array.new(4) { |i| Thread.new { Array.new(50) { |j| c.hexdigest("#{i} #{j}") }.join.sum } }.map(&:value) }
end
t("another kind") { Digest::Sum.new.send(:initialize_copy, Digest::Other.new) }
t("old") { Digest::Old.new }
t("wrong") { Digest::Wrong.new }
class Child < Digest::Wrong; end
t("child of wrong") { Child.new }
t("none") { Class.new(Digest::Base).new }
t("file") { Digest::Sum.file(__FILE__).digest.bytesize }
d = Digest::Sum.new << "a"
DigestTest.fails(true)
t("init fails") { Digest::Sum.new }
t("reset fails") { d.reset }
DigestTest.fails(false)
GC.start
t("at the end") { Digest::Sum.hexdigest("abc") }
