# trace_var tells a program when something assigns a global variable, for example to find out where a value comes from.
$level = 1
trace_var(:$level) { |value| puts "$level is now #{value.inspect}, set in line #{caller_locations(1, 1)[0].lineno}" }

$level = 2
$level += 5
$level, other = 0, 1

untrace_var(:$level)
$level = 100 # nobody hears about this one

# Without a block it takes anything with a method call. A trace may change the value that was assigned.
$name = "Boule"
trace_var(:$name, ->(name) { $name = name.strip })
$name = "  Ruby  "
p $name
