module Boule
  # Boule has no Ractor. The libraries that keep their settings in the current one get this.
  module OnlyRactor
    @settings = {}

    def self.current = @settings

    def self.make_shareable(object) = object.freeze
  end
end
