# The same amount of work for each thread: with real parallelism the time stays the same as with one.
def fib(n) = n < 2 ? n : fib(n - 1) + fib(n - 2)
def work_fib = fib(27)
def work_hash
  h = {}
  60_000.times { |i| h["k#{i}"] = [i, i.to_s] }
  h.size
end
[1, 2, 4, 8].each do |n|
  bm("fib_threads_#{n}") { Array.new(n) { Thread.new { work_fib } }.each(&:join) }
  bm("alloc_threads_#{n}") { Array.new(n) { Thread.new { work_hash } }.each(&:join) }
end
