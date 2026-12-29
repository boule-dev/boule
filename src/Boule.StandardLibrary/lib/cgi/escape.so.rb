# The fast variants of CGI's methods. Escapes.cs has what they do.
class CGI
  module Escape; end

  module EscapeExt
    Primitive.load_library "Escapes"
    Native = Primitive::Escapes
    private_constant :Native

    def escapeHTML(string)
      string = Primitive.str(string)
      Native.html(string) || super
    end

    def unescapeHTML(string)
      string = Primitive.str(string)
      Native.from_html(string) || super
    end

    def escape(string)
      string = Primitive.str(string)
      Native.url(string, true) || super
    end

    def unescape(string, encoding = (default = true))
      string = Primitive.str(string)
      return default ? super(string) : super unless string.encoding.ascii_compatible?
      Native.from_url(string, default ? __accept_charset : encoding, true)
    end

    def escapeURIComponent(string)
      string = Primitive.str(string)
      Native.url(string, false) || super
    end
    alias escape_uri_component escapeURIComponent

    def unescapeURIComponent(string, encoding = (default = true))
      string = Primitive.str(string)
      return default ? super(string) : super unless string.encoding.ascii_compatible?
      Native.from_url(string, default ? __accept_charset : encoding, false)
    end
    alias unescape_uri_component unescapeURIComponent

    private def __accept_charset = (Module === self ? singleton_class : self.class).class_variable_get(:@@accept_charset)
  end

  Escape.prepend EscapeExt
  extend EscapeExt
end
