# Reading and writing JSON.
require "json"

order = JSON.parse(<<~TEXT, symbolize_names: true)
  {
    "id": 1027,
    "customer": "林小姐",
    "items": [
      {"name": "coffee", "price": 120, "count": 2},
      {"name": "cake", "price": 85.5, "count": 1}
    ],
    "note": null
  }
TEXT

order => {customer:, items:}
total = items.sum { |item| item[:price] * item[:count] }
puts "#{customer}: #{total}"

# objects decide how they are written
class Money
  def initialize(amount, currency) = (@amount, @currency = amount, currency)
  def to_json(*) = {amount: @amount, currency: @currency}.to_json(*)
end
puts JSON.generate(total: Money.new(total, "TWD"), paid: true)
puts JSON.pretty_generate(order.slice(:id, :customer).merge(total: Money.new(total, "TWD"), tags: []))

# errors tell where they are
begin
  JSON.parse('{"id": 1027, "items": [1, 2,]}')
rescue JSON::ParserError => e
  puts e.message
end
