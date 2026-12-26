# Classes that hide, watch and make things: boule run examples/classes.rb
class Account
  LIMIT = 1_000
  private_constant :LIMIT      # only code in this class sees it

  def initialize(balance) = @balance = balance
  def richer_than?(other) = balance > other.balance
  def limit = LIMIT

  protected attr_reader :balance # only another Account may ask
end

mine, yours = Account.new(500), Account.new(20)
puts mine.richer_than?(yours), mine.limit

[-> { mine.balance }, -> { Account::LIMIT }].each do |look|
  look.call
rescue NameError => e
  puts "#{e.class}: #{e.name}"
end

# a class hears about each method it gets
class Command
  def self.method_added(name) = (@names ||= []) << name
  def self.names = @names

  def start = "starting"
  def stop = "stopping"
  define_method(:restart) { "#{stop}, #{start}" }
end
p Command.names, Command.new.restart

# a module can decide what including it does
module Counted
  def self.append_features(target)
    puts "#{target} includes #{self}"
    super
  end

  def count = to_a.size
end

class Pair < Struct.new(:left, :right)
  include Counted
end
p Pair.new(1, 2).count

# a copy can take what the original must not share
class Playlist
  attr_reader :songs
  def initialize(*songs) = @songs = songs
  def initialize_copy(other) = @songs = other.songs.dup
end
first = Playlist.new("A", "B")
second = first.dup
second.songs << "C"
p first.songs, second.songs

# classes know their relatives, and names can be looked up
class Savings < Account; end
p Account.subclasses, Object.const_get("Process::Status"), Module.new.name
