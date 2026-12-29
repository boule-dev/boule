# The gem bindex (now named skiptrace) gives web-console, which `rails new` puts into each app, the bindings of all frames of an exception. It has them from
# C code for CRuby, Java code for JRuby, and nothing for other engines: then there is no Exception#bindings, and Rails' page for errors fails.
# RT.RequireFile runs this file after the gem's skiptrace.rb.
#
# Compiled code does not keep the variables and the self of a frame that has no `binding`. So each frame gets the same binding here, that of the main
# object without variables: the page is there, and its console can use the app's classes.
if defined?(Skiptrace::BindingLocations) && !Exception.method_defined?(:bindings) && !Skiptrace.respond_to?(:current_bindings)
  # Made out here, so that the console looks for names, and defines them, where the main program does. TOPLEVEL_BINDING would have the program's variables
  Skiptrace.const_set(:MAIN_BINDING, -> { binding })

  module Skiptrace
    private_constant :MAIN_BINDING

    def self.current_bindings(count = caller_locations.size) = [MAIN_BINDING.call] * count
  end

  class Exception
    # None if it has not been raised, as in CRuby
    def bindings = Skiptrace.current_bindings(backtrace&.size || 0)
  end
end
