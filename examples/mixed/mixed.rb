# Compiled before the C# code: C# sees the types here, Ruby finds C# classes when it runs.
module Discount
  #: (Integer) -> String
  def self.for(cents)
    percent = cents > 10_000 ? 10 : 0
    "#{percent} % off: #{DotNet::Money.Format(cents * (100 - percent) / 100)}"
  end
end
