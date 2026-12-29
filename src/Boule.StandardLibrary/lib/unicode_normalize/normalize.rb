# CRuby's String#unicode_normalize is written in Ruby, here, with large tables. Boule's is in C# and always there, so this only gives it the other name.
module UnicodeNormalize
  def self.normalize(string, form = :nfc) = string.unicode_normalize(form)
  def self.normalized?(string, form = :nfc) = string.unicode_normalized?(form)
end
