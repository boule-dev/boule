# frozen_string_literal: true

class Ripper
  # Calls the handlers of a Ripper in the order of CRuby's parser: the tokens as they come in the program, and each parser event as soon as
  # the parser can know that its part of the program is complete.
  class Events # :nodoc:
    # `first` and `last` are offsets of bytes, `rank` is the place in the order.
    Token = Struct.new(:event, :text, :state, :line, :column, :first, :last, :rank, :newline, :value)

    attr_reader :code, :filename, :first_line, :lineno, :column, :state, :token

    def initialize(handler, code, filename, line)
      @handler = handler
      @code = code
      @filename = filename
      @first_line = line
      @debug_output = $stdout
      @failed = false
      @end_seen = false
    end

    SCANNER = SCANNER_EVENTS.to_h { |event| [:"on_#{event}", event] }.freeze

    # With these errors, the parser goes on.
    MISPLACED = %i[
      argument_no_forwarding_ampersand argument_no_forwarding_star argument_no_forwarding_star_star
      invalid_block_exit invalid_retry_after_else invalid_retry_after_ensure invalid_retry_without_rescue invalid_yield
    ].freeze

    attr_accessor :yydebug, :debug_output

    def result = @result ||= Syntax.parse(@code, @first_line)

    # A Ripper knows nothing about its program before it parses it.
    def error? = @failed
    def encoding = @started ? result.source.encoding : @code.encoding
    def end_seen? = @end_seen

    def run
      return if @started

      @started = true
      return run_unordered if unordered?

      @done = 0
      @end_line = @first_line
      @end_column = 0
      read_tokens
      collect_messages
      unless result.errors.any? { |message| !MISPLACED.include?(message.type) }
        walker = Walker.new(result.source.code, result.comments)
        last = walker.visit(result.value)
        walker.reductions.each { |reduction| reduce(reduction) }
      end
      dispatch_until(@order.size)
      @messages_before[nil]&.each { |message| warn(message) }
      @messages_after[nil]&.each { |message| report(message) }
      last&.value
    ensure
      @lineno = @column = @state = @token = nil
    end

    private

    # The result of SexpBuilder does not depend on the order, and it needs none of the tokens that the walker does not name. Without the lexer, it
    # comes several times as fast.
    def unordered?
      BUILT_IN[@handler.class]&.all? { |name, method| @handler.method(name).unbind == method } && result.errors.empty?
    end

    # The methods of SexpBuilder and SexpBuilderPP, to notice when a program replaces one, also in a module or for a single object.
    BUILT_IN = {}
    private_constant :BUILT_IN

    def self.remember(builder)
      names = builder.ancestors.take_while { |c| c != Ripper.superclass }.flat_map { |c| c.instance_methods(false) + c.private_instance_methods(false) }
      BUILT_IN[builder] = names.uniq.to_h { |name| [name, builder.instance_method(name)] }.freeze
    end

    def run_unordered
      @by_offset = {}
      @positions = LineAndColumnCache.new(result.source)
      @bom = bom
      @end_seen = !!result.data_loc
      walker = Walker.new(result.source.code, result.comments, ordered: false)
      last = walker.visit(result.value)
      walker.reductions.each { |reduction| reduction.value = call(reduction.event, *values(reduction.arguments)) }
      last&.value
    end

    # The bytes of a byte order mark, which do not count as columns.
    def bom = result.source.code.byteslice(0, 3).b == "\xEF\xBB\xBF".b ? 3 : 0

    def call(event, *arguments) = @handler.__send__(:"on_#{event}", *arguments)

    def reduce(reduction)
      token = @by_offset[reduction.shift.offset]
      count = token ? token.rank + 1 : 0
      count = after_next(count, reduction) if reduction.ahead
      dispatch_until(count)
      @lineno, @column = @end_line, @end_column
      @token = ""
      @state = EXPR_END if reduction.event == :symbol
      reduction.value = call(reduction.event, *values(reduction.arguments))
    end

    # The count of tokens with the next one that the parser gets. It gets neither spaces nor comments.
    def after_next(count, reduction)
      return @order.size if reduction.ahead == :end

      terminators = { statements: Float::INFINITY, terminator: 1 }.fetch(reduction.ahead, 0)
      while (token = @order[count])
        count += 1
        case token.event
        when :sp, :embdoc_beg, :embdoc, :embdoc_end, :words_sep then next
        when :ignored_nl
          next unless reduction.ahead == :newline
        when :comment
          next unless token.newline
          count = after_comments(count)
        when :nl, :semicolon # nothing
        when :comma
          break unless reduction.ahead == :pairs

          next
        else
          break
        end
        break if terminators == 0

        terminators -= 1
      end
      count
    end

    # The place after the comments in the lines that follow a newline directly. The lexer reads them with it, because the line could still go on
    # with a `.` after them.
    def after_comments(index)
      loop do
        comment = @order[index]&.event == :sp ? index + 1 : index
        return index unless @order[comment]&.event == :comment

        index = comment + 1
      end
    end

    CONTINUED = %w[. &. && || and or].freeze

    # Puts each newline after those comments, and marks the comments that end a statement, because the lexer has no token for their newline.
    def order_newlines
      previous = nil
      index = 0
      while (token = @order[index])
        index += 1
        case token.event
        when :sp, :embdoc_beg, :embdoc, :embdoc_end then next
        when :nl, :ignored_nl
          next unless token.event == :nl || (expression_ended?(token.state.to_i))

          last = after_comments(index)
          @order.insert(last - 1, @order.delete_at(index - 1)) if last > index
          index = last
        when :comment
          last = after_comments(index)
          if previous && expression_ended?(token.state.to_i)
            following = @order[last]
            following = @order[last + 1] if following&.event == :sp
            token.newline = following.nil? || !CONTINUED.include?(following.text.lstrip)
            previous = nil if token.newline
          end
          index = last
        else
          previous = token
        end
      end
    end

    # Whether a newline means something in this state
    def expression_ended?(state)
      state.nobits?(EXPR_BEG | EXPR_CLASS | EXPR_FNAME | EXPR_DOT) || state.anybits?(EXPR_LABELED)
    end

    def values(arguments)
      arguments.map do |argument|
        case argument
        when Walker::Reduction then argument.value
        when Walker::Shift then value_of(argument)
        when Array then values(argument)
        else argument
        end
      end
    end

    def value_of(shift)
      if (token = @by_offset[shift.offset])
        dispatch_until(token.rank + 1)
        token.value
      else
        shift.value ||= begin
          if @positions
            @lineno, @column = @positions.line_and_column(shift.offset)
            @column -= @bom if @lineno == @first_line
          end
          call(shift.event, shift.text)
        end
      end
    end

    def dispatch_until(count)
      while @done < count
        token = @order[@done]
        @done += 1
        @lineno = token.line
        @column = token.column
        @state = token.state.to_i
        @token = token.text
        @messages_before[token.first]&.each { |message| warn(message) }
        @magic_comments[token.first]&.each { |comment| call(:magic_comment, comment.key.slice, comment.value.slice) }
        @end_seen = true if token.event == :__end__
        token.value = call(token.event, token.text.dup)
        finish(token)
        @messages_after[token.first]&.each { |message| report(message) }
      end
    end

    # CRuby's Ripper says nothing about these.
    SILENT = %i[unused_local_variable void_statement].freeze

    # The lexer warns before it gives the token. The parser finds an error with the token. These are by where the token starts.
    def collect_messages
      warnings = result.warnings.reject { |message| SILENT.include?(message.type) }
      @messages_before = warnings.group_by { |message| token_at(message.location.start_offset) }
      @messages_after = result.errors.group_by { |message| token_at(message.location.start_offset) }
      @magic_comments = result.magic_comments.group_by { |comment| token_at(comment.key.start_offset) }
    end

    def token_at(offset)
      token = @tokens.bsearch { |candidate| candidate.last > offset }
      token.first if token && token.first <= offset
    end

    def warn(message)
      text = message.message
      event, *arguments =
        case message.type
        when :ambiguous_first_argument_plus then [:on_arg_ambiguous, "+"]
        when :ambiguous_first_argument_minus then [:on_arg_ambiguous, "-"]
        when :ambiguous_slash then [:on_arg_ambiguous, "/"]
        when :ambiguous_prefix_ampersand, :ambiguous_prefix_star, :ambiguous_prefix_star_star
          [:warning, "'#{message.location.slice}' interpreted as argument prefix"]
        when :ambiguous_binary_operator
          operator = message.location.slice
          meaning =
            case operator
            when "+", "-" then "unary operator"
            when "*", "**", "&" then "argument prefix"
            when "/" then "regexp literal"
            when "%" then "string literal"
            when "<<" then "here document"
            end
          meaning ? [:on_operator_ambiguous, operator.to_sym, meaning] : [:warn, text]
        else [message.level == 0 ? :warn : :warning, text]
        end
      @handler.__send__(event, *arguments)
    end

    def report(message)
      @failed = true
      name = message.location.slice
      case message.type
      when :alias_argument, :alias_argument_numbered_reference then call(:alias_error, "can't make alias for the number variables", name)
      when :argument_formal_class then call(:param_error, "formal argument cannot be a class variable", name)
      when :argument_formal_constant then call(:param_error, "formal argument cannot be a constant", name)
      when :argument_formal_global then call(:param_error, "formal argument cannot be a global variable", name)
      when :argument_formal_ivar then call(:param_error, "formal argument cannot be an instance variable", name)
      when :class_name, :module_name then call(:class_name_error, "class/module name must be CONSTANT", name)
      when :def_endless_setter then call(:parse_error, "setter method cannot be defined in an endless method definition")
      when :write_target_in_method then call(:assign_error, message.message, name)
      else call(:parse_error, message.message)
      end
    end

    # Where the parser is after a token, and the state that only shows there
    def finish(token)
      case token.event
      when :regexp_end then @state = EXPR_END
      when :comment then @state = EXPR_BEG if token.newline
      when :nl then return if token.line < @end_line # after the comments of the next lines
      end

      # The line of a newline goes on after it.
      text = token.text.chomp
      lines = text.count("\n")
      @end_line = token.line + lines
      @end_column = lines == 0 ? token.column + token.text.bytesize : token.text.bytesize - text.byterindex("\n") - 1
    end

    def read_tokens
      source = result.source
      bom = self.bom
      @tokens = []
      LexCompat.new(@code, @first_line).result.value.each do |(line, column), event, text, state|
        event = SCANNER[event] or next # on_eof
        first = source.offsets[line - @first_line] + column + (line == @first_line ? bom : 0)
        previous = @tokens.last
        if previous&.event == :ignored_sp
          previous.event = :tstring_content
          if event == :tstring_content && previous.last == first
            previous.text += text
            previous.last += text.bytesize
            next
          end
        end
        @tokens << Token.new(event, text, state, line, column, first, first + text.bytesize)
      end
      @by_offset = @tokens.to_h { |token| [token.first, token] }
      order_tokens
    end

    # The lexer reads a heredoc as soon as it has seen its beginning, before the rest of that line.
    def order_tokens
      @order = []
      waiting = [[]] # for each open heredoc, those that begin in it
      body = [@order]
      @tokens.each do |token|
        while (beginning, list = waiting.last.first) && token.line > beginning.line
          waiting.last.shift
          body << list
          waiting << []
          break
        end
        body.last << token
        case token.event
        when :heredoc_beg
          waiting.last << [token, list = []]
          body.last << list
        when :heredoc_end
          body.pop
          waiting.pop
        end
      end
      @order.flatten!
      order_newlines
      @order.each_with_index { |token, index| token.rank = index }
    end
  end
  private_constant :Events
end
