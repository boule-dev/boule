# Replaces ruby-bench's harness and the bm method of bench/*.rb: repeats the work for VM_SECONDS and prints a summary as one line of JSON.
def __vm_clock = Process.clock_gettime(Process::CLOCK_MONOTONIC)
def __vm_median(a)
  s = a.sort
  s[s.size / 2]
end
def __vm_measure
  limit = (ENV["VM_SECONDS"] || "5").to_f
  most = limit * 4
  times = []
  start = __vm_clock
  now = start
  while true
    t = now
    $vm_result = yield
    now = __vm_clock
    times << now - t
    elapsed = now - start
    break if times.size >= 3 && elapsed >= limit
    break if elapsed >= most
  end
  total = now - start
  # steady: median of the rounds in the last 40% of the time
  sum = 0.0
  steady = []
  times.each do |d|
    sum += d
    steady << d if sum >= total * 0.6
  end
  med = __vm_median(steady)
  # warm: seconds until the first round that is within 10% of steady
  sum = 0.0
  warm = nil
  times.each do |d|
    sum += d
    if d <= med * 1.1
      warm = sum
      break
    end
  end
  best = times.min
  $stdout.flush
  puts "\nVM_RESULT {\"rounds\":#{times.size},\"first\":#{times[0] * 1000},\"best\":#{best * 1000},\"steady\":#{med * 1000},\"warm\":#{warm || total},\"total\":#{total}}"
  $stdout.flush
end
def bm(name, *, &block) = (__vm_measure(&block) if name == ENV["VM_BENCH"])
def run_benchmark(_n = nil, **, &block) = __vm_measure(&block)
def use_gemfile(**) = nil # the gems are on RUBYLIB
def make_shareable(obj, copy: false) = obj
def setup_cmds(*) = nil
Random.srand(1337)
