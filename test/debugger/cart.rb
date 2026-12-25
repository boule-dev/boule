class Cart
  def initialize
    @items = []
  end

  def add(name, price)
    total = price * 2
    @items << [name, total]
    total
  end

  def fail_with(message)
    raise ArgumentError, message
  end
end
