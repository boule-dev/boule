# StringIO is in StringIO.cs. Here is what takes a block, so that a Fiber can yield from it.
Primitive.load_library "StringIO"
class StringIO
  def self.new(*args, **options)
    Primitive.warn "#{self}::new() does not take block; use #{self}::open() instead" if block_given?
    super(*args, **options)
  end
  def self.open(*args, **options)
    io = new(*args, **options)
    return io unless block_given?
    begin
      yield io
    ensure
      io.__forget
    end
  end
  def each_line(*args, chomp: false)
    return to_enum(:each_line, *args, chomp: chomp) unless block_given?
    separator, limit = __line_rule(*args)
    while line = __gets(separator, limit, chomp: chomp)
      yield line
    end
    self
  end
  def each_byte
    return to_enum(:each_byte) unless block_given?
    while byte = getbyte
      yield byte
    end
    self
  end
  def each_char
    return to_enum(:each_char) unless block_given?
    while char = getc
      yield char
    end
    self
  end
  def each_codepoint
    return to_enum(:each_codepoint) unless block_given?
    each_char { |char| yield char.ord }
  end
  alias each each_line
end
