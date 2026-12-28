# How much memory objects need, what they refer to, and what the garbage collector does.
#
#   boule run examples/object_sizes.rb

require "json"
require "objspace"

class Track
  def initialize(title, seconds)
    @title = title
    @seconds = seconds
  end
end

# The bytes that the object and its own data take in .NET, without other objects. CRuby has other numbers
def compare(a, b) = ObjectSpace.memsize_of(a) > ObjectSpace.memsize_of(b) ? "more" : "not more"
puts "10,000 characters need #{compare("a" * 10_000, "a" * 100)} memory than 100"
puts "an array of 1000 Strings needs #{compare(["a" * 10_000] * 1000, [1] * 1000)} than one of 1000 numbers"
puts "a number needs #{ObjectSpace.memsize_of(12)} bytes of its own"

# what an object keeps alive
track = Track.new("Blue in Green", 337)
p ObjectSpace.reachable_objects_from(track)

# a line of JSON about an object
p JSON.parse(ObjectSpace.dump("Blue")).slice("type", "value", "encoding")

# the classes of the program
class Song < Track; end
class Single < Song; end
p ObjectSpace.each_object(Track.singleton_class).sort_by(&:name)

# all objects of a class, wherever the program keeps them
class Playlist
  def initialize(name) = @name = name
  attr_reader :name
end
lists = [Playlist.new("Evening"), { morning: Playlist.new("Morning") }]
puts "#{ObjectSpace.each_object(Playlist).map(&:name).sort.join(", ")} (#{lists.size} places)"

# a WeakMap does not keep its objects
notes = ObjectSpace::WeakMap.new
notes[track] = "played"
notes.each { |key, value| puts "#{key.class}: #{value}" }

# what the collector has done
GC::Profiler.enable
GC.start
puts "collections: #{GC::Profiler.raw_data.size.positive?}, time: #{GC::Profiler.total_time.class}"
GC::Profiler.disable

# .NET does not tell everything. That is an error and never a wrong number
begin
  ObjectSpace.count_objects
rescue NotImplementedError => e
  puts e.message
end
puts "count_objects: #{ObjectSpace.respond_to?(:count_objects)}"
