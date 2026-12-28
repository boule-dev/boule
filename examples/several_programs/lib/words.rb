module Words
  def self.count(text)
    n = text.split.size
    n == 1 ? "1 word" : "#{n} words"
  end
end
