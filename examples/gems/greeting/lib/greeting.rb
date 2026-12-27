require "json"

module Greeting
  def self.for(name) = JSON.generate({ greeting: "Hello, #{name}!" })
end
