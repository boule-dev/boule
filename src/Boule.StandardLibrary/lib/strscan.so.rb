# StringScanner is in StringScanner.cs, except for scan_integer.
class StringScanner
  # that of the gem in use, if there is one. A newer one than 3.1.8 changes what the C# does
  gem = Gem.loaded_specs["strscan"] if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  Version = (gem ? gem.version.to_s : "3.1.6").freeze
end
Primitive.load_library "StringScanner"
require "strscan/strscan"
