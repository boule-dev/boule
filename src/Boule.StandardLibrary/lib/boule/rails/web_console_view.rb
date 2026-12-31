# See reuse_templates.rb. The gem web-console also makes a new class for each template that it renders, only to have one without compiled templates.
if defined?(WebConsole::View) && WebConsole::View.respond_to?(:with_empty_template_cache) && WebConsole::View.method_defined?(:render_javascript, false)
  require "boule/rails/reuse_templates"

  WebConsole::View.singleton_class.prepend(Module.new do
    def with_empty_template_cache = equal?(WebConsole::View) ? @boule_view ||= super : super
  end)
  Boule.reuse_templates(WebConsole::View, File.expand_path("../templates", WebConsole::View.instance_method(:render_javascript).source_location[0]))
end
