# The Dockerfile of each new Rails app runs `bootsnap precompile`, which fills the cache of the gem bootsnap. The gem uses that cache only in CRuby and
# TruffleRuby (see bootsnap/bootsnap.so.rb), but its command does not look at the engine and ends with a NameError elsewhere. Here it does nothing.
# RT.RequireFile runs this file after the gem's bootsnap/cli.rb.
if defined?(Bootsnap::CLI) && Bootsnap::CLI.method_defined?(:precompile_command)
  class Bootsnap::CLI
    # The exit code
    def precompile_command(*) = 0
  end
end
