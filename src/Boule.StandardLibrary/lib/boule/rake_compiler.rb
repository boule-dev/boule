# The gem rake-compiler, for `rake compile`: it takes for granted that an extension is x.so on Linux and Windows and x.bundle on macOS. RT.RequireFile runs
# this file right after its rake/baseextensiontask.rb.
if defined?(Rake::BaseExtensionTask)
  Rake::BaseExtensionTask.prepend(Module.new do
    private

    # For another platform, it is another Ruby that compiles
    def binary(platform = nil) = [nil, RUBY_PLATFORM].include?(platform) ? "#{@name}.#{RbConfig::CONFIG["DLEXT"]}" : super
  end)
end
