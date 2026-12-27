# Methods with an RBS type check it: the arguments, and what they return.
# To CRuby the types are comments, so there this prints other things. boule run --no-rbs-checks does the same.

class Account
  attr_reader :balance

  #: (?Integer) -> void
  def initialize(balance = 0)
    @balance = balance
  end

  #: (Integer, ?note: String?) -> self
  def deposit(amount, note: nil)
    @balance += amount
    self
  end

  #: (:daily | :monthly, *Integer) -> Array[Integer]
  def plan(rhythm, *amounts) = amounts.map { |a| rhythm == :daily ? a * 30 : a }

  # @rbs name: String
  # @rbs return: Integer
  def find(name)
    { "rent" => 900 }[name] # nil for all others, which is a mistake
  end
end

def try
  p yield
rescue TypeError => e
  puts "TypeError: #{e.message}"
end

account = Account.new(100)
try { account.deposit(20, note: "gift").balance }
try { account.deposit("20") }
try { account.deposit(nil) }
try { account.deposit(1, note: :gift) }
try { account.plan(:daily, 1, 2) }
try { account.plan(:weekly, 1) }
try { account.plan(:monthly, 1, 2.5) }
try { account.find("rent") }
try { account.find("food") }
puts account.balance
