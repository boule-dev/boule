# The gem stackprof reads the stack in the handler of a signal, where .NET cannot run. With this setting, which the gem has for older versions of Ruby,
# it does so a moment later, when the program looks for interrupts.
# RT.RequireFile runs this file after the gem's stackprof.rb.
StackProf.use_postponed_job! if defined?(StackProf) && StackProf.respond_to?(:use_postponed_job!)
