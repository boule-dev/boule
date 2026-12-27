# Pathname, which is there without a require. These two are C in CRuby; the rest is CRuby's.
class Pathname
  def <=>(other)
    return unless Pathname === other
    @path.b.tr("/", "\0") <=> other.path.b.tr("/", "\0")
  end
  Primitive.for_caller self, def sub(...) = self.class.new(@path.sub(...))
end
require_relative "../pathname_builtin"
