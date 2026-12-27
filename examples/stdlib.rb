# The standard library: what CRuby writes in Ruby is here unchanged.
#
#   boule run examples/stdlib.rb --copies 2 ada

require "delegate"
require "erb"
require "forwardable"
require "optparse"
require "securerandom"
require "singleton"
require "uri"

options = { copies: 1 }
names = OptionParser.new do |o|
  o.banner = "usage: stdlib.rb [options] [name ...]"
  o.on("-c", "--copies N", Integer, "how many") { |n| options[:copies] = n }
end.parse(ARGV)
names = ["ada", "bob <b@example.com>"] if names.empty?

# a list that only passes on what it wants to
class Guests
  include Singleton
  extend Forwardable
  def_delegators :@names, :<<, :size, :each
  def initialize = @names = []
end

# an object that adds to another one
class Shown < SimpleDelegator
  def link = "https://example.com/?#{URI.encode_www_form(name: self)}"
end

names.each { |name| Guests.instance << Shown.new(name) }
puts "#{Guests.instance.size} guests"

template = ERB.new(<<~HTML, trim_mode: "-")
  <ul>
  <%- Guests.instance.each do |guest| -%>
    <li><a href="<%= guest.link %>"><%= ERB::Util.h(guest.capitalize) %></a></li>
  <%- end -%>
  </ul>
HTML
options[:copies].times { puts template.result }

p URI("https://example.com:8080/a/b?c=1#d").then { |u| [u.host, u.port, u.path, u.query] }
p SecureRandom.hex(8).size

# Pathname is there without a require
path = Pathname("/srv/app") / "views" / "../public/logo.svg"
puts path.cleanpath, path.extname
