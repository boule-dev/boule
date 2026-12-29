# When a template raises, Rails' page for errors asks RubyVM for the place in the line, without looking whether there is one, and so fails itself.
# It would then search with the gem prism, which numbers the nodes of the syntax tree differently in each version. RT.RequireFile runs this file
# after Rails' own. Without a place, the page shows the line alone.
if defined?(ActionView::Template) && ActionView::Template.method_defined?(:spot, false)
  require "boule/error_place"

  ActionView::Template.prepend(Module.new do
    def spot(location)
      Boule.error_place(location, compiled_source)
    rescue StandardError, ScriptError # another version of Rails
      nil
    end
  end)
end
