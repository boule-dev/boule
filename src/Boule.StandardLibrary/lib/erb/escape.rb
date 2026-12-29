# What CRuby has in ext/erb/escape. The rest is in Escapes.cs.
class ERB
  module Escape
    Primitive.load_library "Escapes"

    # unlike CGI.escapeHTML, this takes any object and returns the same String if nothing has to be escaped
    def html_escape(object)
      object = Primitive.convert(object, "to_s", String) unless String === object
      Primitive::Escapes.html_or_same(object) || CGI.escapeHTML(object)
    end
    module_function :html_escape
  end
end
