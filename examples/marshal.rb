# Marshal turns objects into bytes and back. Ruby and Boule read each other's data.
#
#   boule run examples/marshal.rb

Point = Struct.new(:x, :y)

class Player
  attr_reader :name, :at, :friends

  def initialize(name, at)
    @name = name
    @at = at
    @friends = Set[]
  end
end

ann = Player.new("Ann", Point.new(1, 2.5))
bob = Player.new("Bob", ann.at)
ann.friends << bob
bob.friends << ann

# a copy of everything that belongs to the object. What was shared or refers to each other still does
copy = Marshal.load(Marshal.dump(ann))
friend = copy.friends.first
puts "#{copy.name} knows #{friend.name}, who knows #{friend.friends.first.name}"
puts "same place: #{friend.at.equal?(copy.at)}, same as before: #{copy.at.equal?(ann.at)}"

# a class can say what is written
class Account
  attr_reader :owner, :session

  def initialize(owner)
    @owner = owner
    @session = Thread.new { }
  end

  def marshal_dump = {owner: @owner}
  def marshal_load(data) = initialize(data[:owner])
end

data = Marshal.dump(Account.new("Ann"))
puts "#{data.bytesize} bytes, owner #{Marshal.load(data).owner}"

# several objects in one file
File.open("marshal-example.bin", "w+b") do |file|
  [Time.utc(2025, 12, 25), 2**100, 1..3].each { |object| Marshal.dump(object, file) }
  file.rewind
  p Marshal.load(file) until file.eof?
end
File.delete("marshal-example.bin")

# the objects can be frozen, or changed on the way
config = Marshal.load(Marshal.dump({"path" => ["a", "b"]}), freeze: true)
puts "frozen: #{config["path"].first.frozen?}"
p Marshal.load(Marshal.dump([1, [2, 3]]), ->(object) { object.is_a?(Integer) ? object * 10 : object })

# not everything can be written, and damaged data is an error. Never load data from somebody you do not trust.
[-> { Marshal.dump(-> { 1 }) }, -> { Marshal.load(data[0, 20]) }].each do |bad|
  bad.call
rescue TypeError, ArgumentError => error
  puts "#{error.class}: #{error.message}"
end
