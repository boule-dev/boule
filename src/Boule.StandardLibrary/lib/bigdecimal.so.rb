# The part of the bigdecimal gem that is written in C in CRuby. Here it is in BigDecimal.cs and Decimal.cs.
class BigDecimal < Numeric
  # A newer gem may use this file, too. Its Ruby files do not know their version.
  gem = Gem.loaded_specs["bigdecimal"] if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  VERSION = gem ? gem.version.to_s : "4.0.1"

  class << self
    undef_method :new

    def save_exception_mode
      raise LocalJumpError, "no block given" unless block_given?
      before = __settings[0]
      begin
        yield
      ensure
        __exceptions_were(before)
      end
    end

    def save_rounding_mode
      raise LocalJumpError, "no block given" unless block_given?
      before = __settings[1]
      begin
        yield
      ensure
        __rounding_was(before)
      end
    end

    def save_limit
      raise LocalJumpError, "no block given" unless block_given?
      before = __settings[2]
      begin
        yield
      ensure
        __limit_was(before)
      end
    end
  end
end
Primitive.load_library "BigDecimal"
