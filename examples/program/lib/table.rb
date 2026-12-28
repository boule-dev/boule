class Table
  def initialize(rows) = @rows = rows

  def to_s
    width = @rows.map { |name, _| name.size }.max
    @rows.map { |name, count| "#{name.ljust(width)} #{"*" * count}" }.join("\n")
  end
end
