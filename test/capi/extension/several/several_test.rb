# The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extensions.
require "#{ARGV[0]}/provider"
require "#{ARGV[0]}/user"

def t(name)
  puts "#{name}: #{yield.inspect}"
rescue Exception => e
  puts "#{name}: #{e.class}: #{e.message}"
end

class Runs
  def initialize(&run) = @run = run
  def run = @run.call
end

fine = Runs.new { :result }
bad = Runs.new { raise IOError, "bad" }
deep = Runs.new { User.call(bad) }
catches = Runs.new { User.call(bad) rescue :caught }

t("own functions") { [Provider.same, User.same, Provider.same] }
t("variable") { [User.number, User.number] }
t("data") { User.data(Provider.make(7)) }
t("no data") { User.data("x") }
t("call") { User.call(fine) }
t("call fails") { User.call(bad) }
t("nobody went on") { User.went }
t("call again") { User.call(fine) }
t("call fails inside") { User.call(deep) }
t("caught inside") { User.call(catches) }
t("went") { User.went }
t("yield") { User.yields(3) { |x| x * 2 } }
t("break") { User.yields(3) { |x| break [:broken, x] if x == 1 } }
t("throw") { catch(:out) { User.yields(3) { |x| throw :out, x if x == 2 } } }
t("raise") { User.yields(3) { |x| raise "in the block #{x}" } }
t("calls in the block") { User.yields(2) { |x| x == 0 ? User.call(catches) : User.yields(2) { |y| y } } }
t("no block") { User.yields(1) }
t("protect") { [User.protects(fine), User.protects(bad), User.protects(deep), User.protects(catches)] }
counts = []
t("ensure") { User.ensures(fine, counts) }
t("ensure fails") { User.ensures(bad, counts) }
t("ensure counts") { counts }
t("rescue") { [User.rescues(fine), User.rescues(Runs.new { raise "no" })] }
t("went") { User.went }
t("fiber") { f = Fiber.new { [User.protects(bad), Fiber.yield(1), User.call(catches)] }; [f.resume, User.protects(bad), f.resume(8)] }
t("threads") do
  4.times.map do |i|
    Thread.new { 200.times.count { |j| User.call(Runs.new { raise "#{i} #{j}" }) rescue $!.message == "#{i} #{j}" } }
  end.map(&:value)
end
require "#{ARGV[0]}/later"
t("loaded later") { User.later("text") }
t("own functions") { [Provider.same, User.same] }
GC.start
t("at the end") { User.call(fine) }
