require "boule/only_ractor"

module DidYouMean
  Ractor = Boule::OnlyRactor
  private_constant :Ractor
end
