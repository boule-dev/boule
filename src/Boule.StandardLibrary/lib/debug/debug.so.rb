# In place of the C extension of the gem debug, which asks CRuby's own data for the frames.
require "boule/debug_gem"
Boule.__define_debug_extension(caller_locations.map(&:absolute_path).find { |x| x&.end_with?("/debug/frame_info.rb") })
