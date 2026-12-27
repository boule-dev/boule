# What Kernel has only with the options -n and -p: methods that change $_.
module Kernel
  Primitive.for_caller self, def sub(...) = $_ = Boule::LastLine.check($_).sub(...)
  Primitive.for_caller self, def gsub(...) = $_ = Boule::LastLine.check($_).gsub(...)
  Primitive.for_caller self, def chop = $_ = Boule::LastLine.check($_).chop
  Primitive.for_caller self, def chomp(...) = $_ = Boule::LastLine.check($_).chomp(...)
  module_function :sub, :gsub, :chop, :chomp
end

module Boule
  module LastLine # :nodoc:
    def self.check(line)
      return line if String === line
      raise TypeError, "$_ value need to be String (#{line.nil? ? "nil" : line.class} given)"
    end
  end
end
