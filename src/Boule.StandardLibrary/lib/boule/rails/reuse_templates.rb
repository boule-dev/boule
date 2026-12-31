# Rails keeps the templates of an app once they are compiled, but not those of its page for errors: each page reads and compiles all of them again, and so does the
# console that web-console puts on it. That takes longer than all the rest of the page, and the compiled methods of the page before stay for ever.
# RT.RequireFile runs debug_view.rb and web_console_view.rb after the files that define the two classes of views.
module Boule
  # Lets all objects of a class of views share the templates of one directory, which belongs to a gem and so does not change while the app runs.
  def self.reuse_templates(view, directory)
    # An included module comes between the class and ActionView::Base, whose `initialize` gets the places to look for templates
    view.include(Module.new do
      define_method(:initialize) do |lookup_context, *rest|
        super(Boule.with_kept_templates(lookup_context, compiled_method_container, directory), *rest)
      end
    end)
  end

  # A compiled template is a method of one class (`container`), so the templates are kept there, and go with it.
  def self.with_kept_templates(lookup_context, container, directory)
    paths = lookup_context.view_paths.map do |path|
      next path unless path.instance_of?(ActionView::FileSystemResolver) && path.to_path == directory
      container.instance_variable_get(:@boule_templates) || container.instance_variable_set(:@boule_templates, path)
    end
    ActionView::LookupContext.new(paths)
  rescue StandardError # another version of Rails
    lookup_context
  end
end
