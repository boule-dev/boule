# frozen_string_literal: true
# :markup: markdown

# The functions that the C extension defines in CRuby. Boule has the C library
# of Prism already, for its compiler, so this calls it through C# (Prism.cs),
# which needs neither the ffi gem nor the C headers. What turns the options into
# bytes is the code of Prism 1.8.2 (lib/prism/ffi.rb, MIT license).
module Prism
  # The rest of this module is in C#: version, serialize_parse, serialize_lex,
  # serialize_parse_lex, serialize_parse_comments, parse_success and query.
  module Library # :nodoc:
    # The errors of a literal that has no end.
    OPEN_LITERALS = %i[
      heredoc_term list_i_lower_term list_i_upper_term list_w_lower_term list_w_upper_term regexp_term string_interpolated_term
      string_literal_eof string_literal_term symbol_term_dynamic symbol_term_interpolated xstring_term
    ].freeze

    OPTIONS = %i[command_line encoding filepath freeze frozen_string_literal line main_script partial_script scopes version].freeze

    # The bytes of a file. The errors name only the file, as those of the C
    # extension do.
    def self.read(path)
      raise TypeError, "wrong argument type #{path.class} (expected String)" unless path.is_a?(String)
      File.binread(path)
    rescue SystemCallError => error
      raise error.class, path
    end

    # What the parser takes from a stream: all lines up to `__END__`.
    def self.read_program(stream, source)
      while (line = stream.gets)
        source << line
        break if line.match?(/\A__END__\r?\n?\z/n)
      end
      source
    end
  end
  Primitive.load_library "Prism"
  private_constant :Library

  VERSION = Library.version.freeze

  class << self
    def dump(source, **options)
      dumped = Library.serialize_parse(source, dump_options(options))
      options.fetch(:freeze, false) ? dumped.freeze : dumped
    end

    def dump_file(filepath, **options)
      dump(Library.read(filepath), **options, filepath: filepath)
    end

    def lex(code, **options)
      load_tokens(:load_lex, code, Library.serialize_lex(code, dump_options(options)), options)
    end

    def lex_file(filepath, **options)
      lex(Library.read(filepath), **options, filepath: filepath)
    end

    def parse(code, **options)
      Serialize.load_parse(code, Library.serialize_parse(code, dump_options(options)), options.fetch(:freeze, false))
    end

    def parse_file(filepath, **options)
      parse(Library.read(filepath), **options, filepath: filepath)
    end

    def parse_stream(stream, **options)
      source = Library.read_program(stream, "".b)
      result = parse(source.dup, **options)
      # An `__END__` in a heredoc or a string does not end the program.
      while source.match?(/^__END__\r?\n?\z/n) && result.errors.any? { |error| Library::OPEN_LITERALS.include?(error.type) } && !stream.eof?
        result = parse(Library.read_program(stream, source).dup, **options)
      end
      result
    end

    def parse_comments(code, **options)
      Serialize.load_parse_comments(code, Library.serialize_parse_comments(code, dump_options(options)), options.fetch(:freeze, false))
    end

    def parse_file_comments(filepath, **options)
      parse_comments(Library.read(filepath), **options, filepath: filepath)
    end

    def parse_lex(code, **options)
      load_tokens(:load_parse_lex, code, Library.serialize_parse_lex(code, dump_options(options)), options)
    end

    def parse_lex_file(filepath, **options)
      parse_lex(Library.read(filepath), **options, filepath: filepath)
    end

    def parse_success?(code, **options)
      Library.parse_success(code, dump_options(options))
    end

    def parse_failure?(code, **options)
      !parse_success?(code, **options)
    end

    def parse_file_success?(filepath, **options)
      parse_success?(Library.read(filepath), **options, filepath: filepath)
    end

    def parse_file_failure?(filepath, **options)
      !parse_file_success?(filepath, **options)
    end

    def profile(source, **options)
      Library.serialize_parse(source, dump_options(options))
      nil
    end

    def profile_file(filepath, **options)
      profile(Library.read(filepath), **options, filepath: filepath)
    end

    private

    # The source is a copy in the encoding that the program names, as with the C
    # extension. Serialize does that only without tokens.
    def load_tokens(method, code, serialized, options)
      freeze = options.fetch(:freeze, false)
      result = Serialize.public_send(method, code.dup, serialized, freeze)
      tokens = method == :load_lex ? result.value : result.value.last
      encoding = tokens.last.first.value.encoding
      return result if encoding == code.encoding

      Serialize.public_send(method, code.dup.force_encoding(encoding), serialized, freeze)
    end

    # Return the value that should be dumped for the command_line option.
    def dump_options_command_line(options)
      command_line = options.fetch(:command_line, "")
      raise ArgumentError, "command_line must be a string" unless command_line.is_a?(String)

      command_line.each_char.inject(0) do |value, char|
        case char
        when "a" then value | 0b000001
        when "e" then value | 0b000010
        when "l" then value | 0b000100
        when "n" then value | 0b001000
        when "p" then value | 0b010000
        when "x" then value | 0b100000
        else raise ArgumentError, "invalid command_line option: #{char}"
        end
      end
    end

    # Return the value that should be dumped for the version option.
    def dump_options_version(version)
      current = version == "current"

      case current ? RUBY_VERSION : version
      when nil, "latest"
        0 # Handled in pm_parser_init
      when /\A3\.3(\.\d+)?\z/
        1
      when /\A3\.4(\.\d+)?\z/
        2
      when /\A3\.5(\.\d+)?\z/, /\A4\.0(\.\d+)?\z/
        3
      when /\A4\.1(\.\d+)?\z/
        4
      else
        if current
          raise CurrentVersionError, RUBY_VERSION
        else
          raise ArgumentError, "invalid version: #{version}"
        end
      end
    end

    # Convert the given options into a serialized options string.
    def dump_options(options)
      options.each_key do |key|
        raise TypeError, "wrong argument type #{key.class} (expected Symbol)" unless key.is_a?(Symbol)
        raise ArgumentError, "unknown keyword: #{key}" unless Library::OPTIONS.include?(key)
      end
      options = options.compact

      template = +""
      values = []

      template << "L"
      if (filepath = options[:filepath])
        values.push(filepath.bytesize, filepath.b)
        template << "A*"
      else
        values << 0
      end

      template << "l"
      values << options.fetch(:line, 1)

      template << "L"
      if (encoding = options[:encoding])
        name = encoding.is_a?(Encoding) ? encoding.name : encoding
        values.push(name.bytesize, name.b)
        template << "A*"
      else
        values << 0
      end

      template << "C"
      values << (options.fetch(:frozen_string_literal, false) ? 1 : 0)

      template << "C"
      values << dump_options_command_line(options)

      template << "C"
      values << dump_options_version(options[:version])

      template << "C"
      values << (options[:encoding] == false ? 1 : 0)

      template << "C"
      values << (options.fetch(:main_script, false) ? 1 : 0)

      template << "C"
      values << (options.fetch(:partial_script, false) ? 1 : 0)

      template << "C"
      values << (options.fetch(:freeze, false) ? 1 : 0)

      template << "L"
      if (scopes = options[:scopes])
        values << scopes.length

        scopes.each do |scope|
          locals = nil
          forwarding = 0

          case scope
          when Array
            locals = scope
          when Scope
            locals = scope.locals

            scope.forwarding.each do |forward|
              case forward
              when :*     then forwarding |= 0x1
              when :**    then forwarding |= 0x2
              when :&     then forwarding |= 0x4
              when :"..." then forwarding |= 0x8
              else raise ArgumentError, "invalid forwarding value: #{forward}"
              end
            end
          else
            raise TypeError, "wrong argument type #{scope.class.inspect} (expected Array or Prism::Scope)"
          end

          template << "L"
          values << locals.length

          template << "C"
          values << forwarding

          locals.each do |local|
            name = local.name
            template << "L"
            values << name.bytesize

            template << "A*"
            values << name.b
          end
        end
      else
        values << 0
      end

      values.pack(template)
    end
  end

  class StringQuery
    class << self
      def local?(string) = Library.query(0, string, string.encoding.name)
      def constant?(string) = Library.query(1, string, string.encoding.name)
      def method_name?(string) = Library.query(2, string, string.encoding.name)
    end
  end
end
