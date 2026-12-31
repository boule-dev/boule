# See reuse_templates.rb. An app may add directories to this list, whose templates are read again for each page as in CRuby.
if defined?(ActionDispatch::DebugView::RESCUES_TEMPLATE_PATHS) && defined?(ActionView::FileSystemResolver)
  require "boule/rails/reuse_templates"

  Boule.reuse_templates(ActionDispatch::DebugView, ActionDispatch::DebugView::RESCUES_TEMPLATE_PATHS[0])
end
