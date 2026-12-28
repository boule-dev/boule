module Stars
  STAR = File.read(File.expand_path("../data/star.txt", __dir__)).chomp

  def self.draw(count) = STAR * count
end
