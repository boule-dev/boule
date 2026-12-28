class Table
  def initialize(rows) = @rows = rows

  def to_s
    width = @rows.map { |name, _| name.size }.max
    @rows.map { |name, count| "#{name.ljust(width)} #{Stars.draw(count)}" }.join("\n")
  end
end
