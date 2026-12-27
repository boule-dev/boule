# frozen_string_literal: true
# :markup: markdown

class Ripper
  # Walks the syntax tree and makes the list of parser events for one program, in the order of CRuby's. What an `on_` method here returns stands for
  # what the handler will return: Events (events.rb) calls the handlers later, with the tokens in between.
  class Walker # :nodoc:
    # A token, by where it starts. The handler of it is called once.
    Shift = Struct.new(:event, :text, :offset, :value)
    # A parser event, which comes after the token `shift`. If `ahead`, the parser has to see one more token to know that the event is due,
    # with :statements the one after every newline and semicolon, with :terminator the one after the first of them, with :pairs the one
    # after a comma, with :newline a
    # newline even where it is ignored elsewhere, with :end all tokens.
    Reduction = Struct.new(:event, :arguments, :shift, :ahead, :value)

    # The parser makes an empty list only when it has read the first element.
    LISTS = %i[args_new mlhs_new mrhs_new stmts_new word_new].freeze
    AFTER_NEW_LIST = %i[bare_assoc_hash void_stmt].freeze

    AHEAD = %i[
      aref aref_field args_add args_add_block args_add_star args_new assign assoc_new assoc_splat binary
      break command command_call const_path_field const_path_ref const_ref dot2 dot3 excessed_comma field heredoc_dedent if_mod ifop
      massign mlhs_add mlhs_add_post mlhs_add_star mlhs_new mlhs_paren mrhs_add mrhs_add_star mrhs_new mrhs_new_from_args next opassign
      qsymbols_add qsymbols_new qwords_add qwords_new rescue_mod return return0 stmts_add stmts_new super symbols_add symbols_new top_const_field
      top_const_ref unary undef unless_mod until_mod var_field var_ref vcall while_mod words_add words_new yield yield0
    ].to_h { |event| [event, true] }.freeze
    # Those for which it depends, see ahead?
    DEPENDS = %i[
      aryptn bare_assoc_hash assoclist_from_args blockarg bodystmt call ensure fcall fndptn hshptn kwrest_param params program
      rescue rest_param string_content super yield zsuper
    ].to_h { |event| [event, true] }.freeze

    attr_reader :source, :reductions

    # Unless `ordered`, only the arguments of the events matter.
    def initialize(source, comments, ordered: true)
      @source = source
      @comments = comments
      @ordered = ordered
      @reductions = []
      @from = 0
    end

    PARSER_EVENTS.each do |event|
      is_list = LISTS.include?(event)
      ahead = AHEAD[event]
      depends = DEPENDS[event]
      define_method(:"on_#{event}") do |*arguments|
        if @ordered
          first, second = arguments
          list_before(event, first, second) if first.is_a?(Reduction) && !first.shift
          list_before(event, second, nil) if second.is_a?(Reduction) && !second.shift
        end
        next Reduction.new(event, arguments) if is_list && @ordered

        reduction = Reduction.new(event, arguments, @shift || NOTHING)
        if @ordered
          reduction.ahead = depends ? ahead?(event, arguments) : ahead
        end
        @reductions << reduction
        reduction
      end
    end

    # The event for the empty `list`, before the first event that uses it
    def list_before(event, list, item)
      list.shift = @shift || NOTHING
      list.ahead = event != :method_add_arg && event != :paren && list.event != :word_new
      if item.is_a?(Reduction) && AFTER_NEW_LIST.include?(item.event) && @reductions.last.equal?(item)
        list.ahead = :pairs if item.event == :bare_assoc_hash
        @reductions.insert(-2, list)
      else
        @reductions << list
      end
    end

    NOTHING = Shift.new(nil, "", -1)

    def ahead?(event, arguments)
      last = @shift&.event
      case event
      when :call then last != :rparen
      when :fcall then last != :rparen && last != :rbrace && @shift.text != "end"
      when :zsuper then @shift.text == "super"
      when :super, :yield, :aryptn, :hshptn, :fndptn then last != :rparen && last != :rbrace && last != :rbracket
      when :string_content then last == :symbeg
      when :rest_param, :kwrest_param, :blockarg then last == :op
      when :params then !arguments.last && @shift&.text != "..."
      when :bodystmt, :ensure, :rescue then :statements
      when :bare_assoc_hash, :assoclist_from_args then :pairs
      when :program then :end
      end
    end

    # For an event of which the parser knows without the next token that it is due, or the opposite
    def settled(reduction, ahead = false)
      reduction.ahead = ahead if reduction
      reduction
    end

    # A block in braces after arguments without parentheses is part of the command, so its events come first.
    def visit_brace_block(node) = (visit(node) if node.is_a?(Syntax::BlockNode) && node.opening == "{")

    # A `break` or `next` without a value as an operand cannot have arguments, so the parser does not look for them.
    def visit_operand(node)
      first = @reductions.size
      result = visit(node)
      if (node.is_a?(Syntax::BreakNode) || node.is_a?(Syntax::NextNode)) && node.arguments.nil?
        @reductions[first..].each { |reduction| settled(reduction) }
      end
      result
    end

    # Where nothing can be assigned, a variable is complete without the next token, but not an identifier or a constant.
    def settle_variable(reduction)
      settled(reduction) if reduction.is_a?(Reduction) && reduction.event == :var_ref && %i[ident const].none?(reduction.shift.event)
      reduction
    end

    SCANNER_EVENTS.each do |event|
      define_method(:"on_#{event}") { |text| @shift = Shift.new(event, text, @from) }
    end

    # Where the next token is
    def bounds(location) = @from = location.start_offset

    def visit(node) = (__send__(node.event, node) if node)
    def visit_all(nodes) = nodes.map { |node| visit(node) }

    # alias foo bar
    # ^^^^^^^^^^^^^
    def visit_alias_method_node(node)
      bounds(node.keyword_loc)
      on_kw("alias")

      new_name = visit(node.new_name)
      old_name = visit(node.old_name)

      bounds(node.location)
      on_alias(new_name, old_name)
    end

    # alias $foo $bar
    # ^^^^^^^^^^^^^^^
    def visit_alias_global_variable_node(node)
      bounds(node.keyword_loc)
      on_kw("alias")

      new_name = visit_alias_global_variable_node_value(node.new_name)
      old_name = visit_alias_global_variable_node_value(node.old_name)

      bounds(node.location)
      on_var_alias(new_name, old_name)
    end

    # Visit one side of an alias global variable node.
    def visit_alias_global_variable_node_value(node)
      bounds(node.location)

      case node
      when Syntax::BackReferenceReadNode
        on_backref(node.slice)
      when Syntax::GlobalVariableReadNode
        on_gvar(node.name.to_s)
      else
        raise
      end
    end

    # foo => bar | baz
    #        ^^^^^^^^^
    def visit_alternation_pattern_node(node)
      left = visit_pattern_node(node.left)

      bounds(node.operator_loc)
      on_op("|")

      right = visit_pattern_node(node.right)

      bounds(node.location)
      settled(on_binary(left, :|, right), %i[rbracket rbrace rparen].none?(@shift.event))
    end

    # Visit a pattern within a pattern match. This is used to bypass the
    # parenthesis node that can be used to wrap patterns.
    def visit_pattern_node(node)
      if node.is_a?(Syntax::ParenthesesNode)
        bounds(node.opening_loc)
        on_lparen("(")
        result = visit_pattern_node(node.body)
        bounds(node.closing_loc)
        on_rparen(")")

        result
      else
        first = @reductions.size
        result = visit(node)
        settled(result) if node.is_a?(Syntax::LocalVariableTargetNode) || (result.is_a?(Reduction) && result.event == :var_ref) || (node.is_a?(Syntax::RangeNode) && node.right)
        @reductions[first..].each { |reduction| settled(reduction) if reduction.event == :unary }
        @reductions[first..].each { |reduction| settled(reduction) } if node.is_a?(Syntax::ConstantPathNode)
        result
      end
    end

    # a and b
    # ^^^^^^^
    def visit_and_node(node)
      left = visit(node.left)

      bounds(node.operator_loc)
      if node.operator == "and"
        on_kw("and")
      else
        on_op("&&")
      end

      right = node.operator == "and" ? visit(node.right) : visit_operand(node.right)

      bounds(node.location)
      on_binary(left, node.operator.to_sym, right)
    end

    # []
    # ^^
    def visit_array_node(node)
      case (opening = node.opening)
      when /^%w/
        opening_loc = node.opening_loc
        bounds(opening_loc)
        on_qwords_beg(opening)

        elements = on_qwords_new
        previous = nil

        node.elements.each do |element|
          visit_words_sep(opening_loc, previous, element)

          bounds(element.location)
          elements = on_qwords_add(elements, on_tstring_content(element.content))

          previous = element
        end

        visit_words_sep(opening_loc, node.elements.last, node.closing_loc)

        bounds(node.closing_loc)
        on_tstring_end(node.closing)
      when /^%i/
        opening_loc = node.opening_loc
        bounds(opening_loc)
        on_qsymbols_beg(opening)

        elements = on_qsymbols_new
        previous = nil

        node.elements.each do |element|
          visit_words_sep(opening_loc, previous, element)

          bounds(element.location)
          elements = on_qsymbols_add(elements, on_tstring_content(element.value))

          previous = element
        end

        visit_words_sep(opening_loc, node.elements.last, node.closing_loc)

        bounds(node.closing_loc)
        on_tstring_end(node.closing)
      when /^%W/
        opening_loc = node.opening_loc
        bounds(opening_loc)
        on_words_beg(opening)

        elements = on_words_new
        previous = nil

        node.elements.each do |element|
          visit_words_sep(opening_loc, previous, element)

          bounds(element.location)
          elements =
            on_words_add(
              elements,
              if element.is_a?(Syntax::StringNode)
                add_string_part(on_word_new, element) { |word, part| on_word_add(word, part) }
              else
                add_string_parts(on_word_new, element.parts) { |word, part| on_word_add(word, part) }
              end
            )

          previous = element
        end

        visit_words_sep(opening_loc, node.elements.last, node.closing_loc)

        bounds(node.closing_loc)
        on_tstring_end(node.closing)
      when /^%I/
        opening_loc = node.opening_loc
        bounds(opening_loc)
        on_symbols_beg(opening)

        elements = on_symbols_new
        previous = nil

        node.elements.each do |element|
          visit_words_sep(opening_loc, previous, element)

          bounds(element.location)
          elements =
            on_symbols_add(
              elements,
              if element.is_a?(Syntax::SymbolNode)
                add_tstring_content(on_word_new, element.value_loc) { |word, part| on_word_add(word, part) }
              else
                add_string_parts(on_word_new, element.parts) { |word, part| on_word_add(word, part) }
              end
            )

          previous = element
        end

        visit_words_sep(opening_loc, node.elements.last, node.closing_loc)

        bounds(node.closing_loc)
        on_tstring_end(node.closing)
      else
        bounds(node.opening_loc)
        on_lbracket(opening)

        elements = visit_arguments(node.elements) unless node.elements.empty?

        bounds(node.closing_loc)
        on_rbracket(node.closing)
      end

      bounds(node.location)
      on_array(elements)
    end

    # Dispatch words_sep events that contains the whitespace between the elements
    # of list literals.
    def visit_words_sep(opening_loc, previous, current)
      start_offset = (previous.nil? ? opening_loc : previous.location).end_offset
      end_offset = current.start_offset
      length = end_offset - start_offset

      if length > 0
        whitespace = source.byteslice(start_offset, length)
        current_offset = start_offset
        whitespace.each_line do |part|
          bounds(opening_loc.copy(start_offset: current_offset, length: part.bytesize))
          on_words_sep(part)
          current_offset += part.bytesize
        end
      end
    end

    # Visit a list of elements, like the elements of an array or arguments.
    def visit_arguments(elements)
      bounds(elements.first.location)
      block = nil
      elements.each_with_index.inject(on_args_new) do |args, (element, index)|
        arg =
          if element.is_a?(Syntax::KeywordHashNode) && elements[index + 1].is_a?(Syntax::BlockArgumentNode)
            visit_keyword_hash_node(element) { block = visit(elements[index + 1]) }
          else
            block || visit(element)
          end
        bounds(element.location)

        case element
        when Syntax::BlockArgumentNode
          on_args_add_block(args, arg)
        when Syntax::SplatNode
          on_args_add_star(args, arg)
        else
          on_args_add(args, arg)
        end
      end
    end

    # foo => [bar]
    #        ^^^^^
    def visit_array_pattern_node(node)
      constant = visit(node.constant)
      settled(constant) if node.constant.is_a?(Syntax::ConstantReadNode)

      if node.opening_loc
        bounds(node.opening_loc)
        node.opening == "[" ? on_lbracket("[") : on_lparen("(")
      end

      requireds = node.requireds.map { |part| visit_pattern_node(part) } if node.requireds.any?
      rest =
        if (rest_node = node.rest).is_a?(Syntax::SplatNode)
          bounds(rest_node.operator_loc)
          on_op("*")

          if rest_node.expression.nil?
            bounds(rest_node.location)
            on_var_field(nil)
          else
            visit_pattern_node(rest_node.expression)
          end
        elsif rest_node
          bounds(rest_node.location)
          on_comma(",")
          nil
        end

      posts = node.posts.map { |part| visit_pattern_node(part) } if node.posts.any?

      if node.closing_loc
        bounds(node.closing_loc)
        node.closing == "]" ? on_rbracket("]") : on_rparen(")")
      end
      bounds(node.location)
      on_aryptn(constant, requireds, rest, posts)
    end

    # foo(bar)
    #     ^^^
    def visit_arguments_node(node)
      arguments, _ = visit_call_node_arguments(node, nil, false)
      arguments
    end

    # { a: 1 }
    #   ^^^^
    def visit_assoc_node(node)
      key = visit(node.key)
      # "a": b
      late = @reductions.pop if @shift.event == :label_end && key.is_a?(Reduction) && key.event == :dyna_symbol

      if node.operator_loc
        bounds(node.operator_loc)
        on_op("=>")
      end

      value = visit(node.value)
      if late
        late.shift = @shift
        late.ahead = true
        @reductions << late
      end

      bounds(node.location)
      on_assoc_new(key, value)
    end

    # def foo(**); bar(**); end
    #                  ^^
    #
    # { **foo }
    #   ^^^^^
    def visit_assoc_splat_node(node)
      bounds(node.operator_loc)
      on_op("**")

      value = visit(node.value)

      bounds(node.location)
      on_assoc_splat(value)
    end

    # $+
    # ^^
    def visit_back_reference_read_node(node)
      bounds(node.location)
      on_backref(node.slice)
    end

    # begin end
    # ^^^^^^^^^
    def visit_begin_node(node)
      if node.begin_keyword_loc
        bounds(node.begin_keyword_loc)
        on_kw("begin")
      end

      clauses = visit_begin_node_clauses(node)

      if node.end_keyword_loc
        bounds(node.end_keyword_loc)
        on_kw("end")
      end

      bounds(node.location)
      on_begin(clauses)
    end

    # Visit the clauses of a begin node to form an on_bodystmt call.
    def visit_begin_node_clauses(node, class_name_loc = nil, terminator: false)
      bounds(node.statements.location) if node.statements
      statements = visit_statements_node_body(node.statements, class_name_loc, terminator: terminator)

      rescue_clause = visit(node.rescue_clause)
      else_clause =
        unless (else_clause_node = node.else_clause).nil?
          bounds(else_clause_node.else_keyword_loc)
          on_kw("else")

          bounds(else_clause_node.location)
          visit_statements_node_body(else_clause_node.statements)
        end
      ensure_clause = visit(node.ensure_clause)

      bounds(node.location)
      on_bodystmt(statements, rescue_clause, else_clause, ensure_clause)
    end

    # Visit the body of a structure that can have either a set of statements
    # or statements wrapped in rescue/else/ensure.
    def visit_body_node(location, node, allow_newline = false, terminator: false)
      class_name_loc = location if allow_newline

      case node
      when nil
        bounds(location)
        on_bodystmt(no_statements(terminator: terminator), nil, nil, nil)
      when Syntax::StatementsNode
        stmts = visit_statements_node_body(node, class_name_loc, terminator: terminator)

        bounds(node.body.first.location)
        on_bodystmt(stmts, nil, nil, nil)
      when Syntax::BeginNode
        visit_begin_node_clauses(node, class_name_loc, terminator: terminator)
      else
        raise
      end
    end

    # foo(&bar)
    #     ^^^^
    def visit_block_argument_node(node)
      bounds(node.operator_loc)
      on_op("&")
      visit(node.expression)
    end

    # foo { |; bar| }
    #          ^^^
    def visit_block_local_variable_node(node)
      bounds(node.location)
      on_ident(node.name.to_s)
    end

    # Visit a BlockNode.
    def visit_block_node(node)
      braces = node.opening == "{"
      bounds(node.opening_loc)
      if braces
        on_lbrace("{")
      else
        on_kw("do")
      end

      parameters = visit(node.parameters)

      body =
        case node.body
        when nil
          bounds(node.location)
          stmts = no_statements

          bounds(node.location)
          braces ? stmts : on_bodystmt(stmts, nil, nil, nil)
        when Syntax::StatementsNode
          stmts = visit_statements_node_body(node.body)

          bounds(node.body.location)
          braces ? stmts : on_bodystmt(stmts, nil, nil, nil)
        when Syntax::BeginNode
          visit_body_node(node.parameters&.location || node.opening_loc, node.body)
        else
          raise
        end

      if braces
        bounds(node.closing_loc)
        on_rbrace("}")
      else
        bounds(node.closing_loc)
        on_kw("end")
      end

      if braces
        bounds(node.location)
        on_brace_block(parameters, body)
      else
        bounds(node.location)
        on_do_block(parameters, body)
      end
    end

    # def foo(&bar); end
    #         ^^^^
    def visit_block_parameter_node(node)
      bounds(node.operator_loc)
      on_op("&")

      if node.name_loc.nil?
        bounds(node.location)
        on_blockarg(nil)
      else
        bounds(node.name_loc)
        name = on_ident(node.name.to_s)

        bounds(node.location)
        on_blockarg(name)
      end
    end

    # A block's parameters.
    def visit_block_parameters_node(node)
      bounds(node.opening_loc)
      on_op("|")

      parameters =
        if node.parameters.nil?
          on_params(nil, nil, nil, nil, nil, nil, nil)
        else
          visit(node.parameters).tap { |params| (params.arguments[1].to_a + params.arguments[4].to_a).each { |_, value| settle_variable(value) } }
        end

      locals =
        if node.locals.any?
          visit_all(node.locals)
        else
          false
        end

      bounds(node.closing_loc)
      on_op("|")

      bounds(node.location)
      on_block_var(parameters, locals)
    end

    # break
    # ^^^^^
    #
    # break foo
    # ^^^^^^^^^
    def visit_break_node(node)
      bounds(node.keyword_loc)
      on_kw("break")

      if node.arguments.nil?
        bounds(node.location)
        on_break(on_args_new)
      else
        visit_jump_arguments(node) { |arguments| on_break(arguments) }
      end
    end

    # foo
    # ^^^
    #
    # foo.bar
    # ^^^^^^^
    #
    # foo.bar() {}
    # ^^^^^^^^^^^^
    def visit_call_node(node)
      if node.call_operator_loc.nil?
        case node.name
        when :[]
          receiver = visit(node.receiver)

          bounds(node.opening_loc)
          on_lbracket("[")

          arguments, block_node = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc))

          bounds(node.closing_loc)
          on_rbracket("]")

          bounds(node.location)
          call = on_aref(receiver, arguments)
          block = visit(block_node)

          if block_node
            bounds(node.location)
            on_method_add_block(call, block)
          else
            call
          end
        when :[]=
          receiver = visit(node.receiver)

          bounds(node.opening_loc)
          on_lbracket("[")

          *arguments, last_argument = node.arguments.arguments
          arguments << node.block if !node.block.nil?

          arguments =
            if arguments.any?
              args = visit_arguments(arguments)

              if node.block || (arguments.one? && command?(arguments.first)) || trailing_comma?(arguments.last.location, node.closing_loc)
                args
              else
                bounds(arguments.first.location)
                on_args_add_block(args, false)
              end
            end

          bounds(node.closing_loc)
          on_rbracket("]")
          bounds(node.closing_loc)
          call = on_aref_field(receiver, arguments)
          bounds(node.equal_loc)
          on_op("=")
          value = visit_write_value(last_argument)

          bounds(last_argument.location)
          on_assign(call, value)
        when :-@, :+@, :~
          bounds(node.message_loc)
          on_op(node.message)

          receiver = visit(node.receiver)
          bounds(node.location)
          on_unary(node.name, receiver)
        when :!
          bounds(node.message_loc)
          if node.message == "not"
            on_kw("not")

            if node.opening_loc
              bounds(node.opening_loc)
              on_lparen("(")
            end

            receiver =
              if node.receiver.is_a?(Syntax::ParenthesesNode) && node.receiver.body.nil? && node.message_loc.end_offset == node.receiver.location.start_offset
                # The parens in `not()` just emit parens and nothing else.
                bounds(node.receiver.opening_loc)
                on_lparen("(")
                bounds(node.receiver.closing_loc)
                on_rparen(")")
                nil
              else
                visit(node.receiver)
              end

            if node.closing_loc
              bounds(node.closing_loc)
              on_rparen(")")
            end
            bounds(node.location)
            settled(on_unary(:not, receiver), !node.opening_loc && !(receiver.nil? && node.receiver.is_a?(Syntax::ParenthesesNode)))
          else
            on_op("!")

            receiver = visit(node.receiver)

            bounds(node.location)
            on_unary(:!, receiver)
          end
        when BINARY_OPERATORS
          receiver = visit(node.receiver)

          bounds(node.message_loc)
          on_op(node.message)

          value = visit(node.arguments.arguments.first)

          bounds(node.location)
          on_binary(receiver, node.name, value)
        else
          bounds(node.message_loc)
          message = visit_token(node.message, false)

          if node.variable_call?
            on_vcall(message)
          else
            if node.opening_loc
              bounds(node.opening_loc)
              on_lparen("(")
            end

            arguments, block_node = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc || node.location))

            if node.closing_loc
              bounds(node.closing_loc)
              on_rparen(")")
            end

            bounds(node.location)
            call =
              if node.opening_loc.nil? && get_arguments_and_block(node.arguments, node.block).first.any?
                block = visit_brace_block(node.block)
                command = on_command(message, arguments)
                block ? settled(command) : command
              elsif !node.opening_loc.nil?
                arguments = on_arg_paren(arguments)
                on_method_add_arg(on_fcall(message), arguments)
              else
                block = visit(block_node)
                on_method_add_arg(on_fcall(message), on_args_new)
              end
            block ||= visit(block_node)

            if block_node
              bounds(node.block.location)
              on_method_add_block(call, block)
            else
              call
            end
          end
        end
      else
        receiver = visit(node.receiver)

        bounds(node.call_operator_loc)
        call_operator = visit_call_operator(node.call_operator)

        message =
          if node.message_loc.nil?
            :call
          else
            bounds(node.message_loc)
            visit_token(node.message, false)
          end

        if node.name.end_with?("=") && !node.message.end_with?("=") && !node.arguments.nil? && node.block.nil?
          bounds(node.message_loc)
          target = on_field(receiver, call_operator, message)
          if node.equal_loc
            bounds(node.equal_loc)
            on_op("=")
          end
          value = visit_write_value(node.arguments.arguments.first)

          bounds(node.location)
          on_assign(target, value)
        else
          if node.opening_loc
            bounds(node.opening_loc)
            on_lparen("(")
          end

          arguments, block_node = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc || node.location))

          if node.closing_loc
            bounds(node.closing_loc)
            on_rparen(")")
          end

          bounds(node.location)
          arguments = on_arg_paren(arguments) if node.opening_loc

          has_arguments = node.arguments || node.block.is_a?(Syntax::BlockArgumentNode)
          chained = node.message_loc && (block_node || (!node.opening_loc && has_arguments)) && block_call?(node.receiver)
          call =
            if (chained && block_node) || constant_brace_command?(node)
              block = visit_brace_block(node.block)
              command = on_command_call(receiver, call_operator, message, arguments)
              block ? settled(command) : command
            elsif node.opening_loc || (chained && has_arguments)
              on_method_add_arg(on_call(receiver, call_operator, message), arguments)
            elsif has_arguments
              block = visit_brace_block(node.block)
              command = on_command_call(receiver, call_operator, message, arguments)
              block ? settled(command) : command
            else
              on_call(receiver, call_operator, message)
            end
          block ||= visit(block_node)

          if block_node
            bounds(node.block.location)
            on_method_add_block(call, block)
          else
            call
          end
        end
      end
    end

    # Extract the arguments and block Ripper-style, which means if the block
    # is like `&b` then it's moved to arguments.
    def get_arguments_and_block(arguments_node, block_node)
      arguments = arguments_node&.arguments || []
      block = block_node

      if block.is_a?(Syntax::BlockArgumentNode)
        arguments += [block]
        block = nil
      end

      [arguments, block]
    end

    # Visit the arguments and block of a call node and return the arguments
    # and block as they should be used.
    def visit_call_node_arguments(arguments_node, block_node, trailing_comma)
      arguments, block = get_arguments_and_block(arguments_node, block_node)

      [
        if arguments.length == 1 && arguments.first.is_a?(Syntax::ForwardingArgumentsNode)
          visit(arguments.first)
        elsif arguments.any?
          args = visit_arguments(arguments)

          if block_node.is_a?(Syntax::BlockArgumentNode) || arguments.last.is_a?(Syntax::ForwardingArgumentsNode) || (arguments.one? && (command?(arguments.first) || block_call?(arguments.first))) || trailing_comma
            args
          else
            bounds(arguments.first.location)
            on_args_add_block(args, false)
          end
        end,
        block,
      ]
    end

    # A named suffix on a block_call uses the block_call productions in Ripper.
    def block_call?(node)
      while node.is_a?(Syntax::CallNode) || node.is_a?(Syntax::SuperNode)
        return true if node.block.is_a?(Syntax::BlockNode) && node.block.opening == "do" && command?(node)
        return false unless node.is_a?(Syntax::CallNode) && node.call_operator_loc
        node = node.receiver
      end

      (node.is_a?(Syntax::BreakNode) || node.is_a?(Syntax::NextNode) || node.is_a?(Syntax::ReturnNode)) && jump_block_argument(node)
    end

    def jump_block_argument(node)
      arguments = node.arguments&.arguments
      return unless arguments&.one?
      call = arguments.first
      if (call.is_a?(Syntax::CallNode) || call.is_a?(Syntax::SuperNode)) && call.block.is_a?(Syntax::BlockNode) && call.block.opening == "do" && command?(call)
        call
      end
    end

    # Prism stores the do block on the jump's argument. Ripper emits the
    # block around the return, break, or next event for `command do_block`.
    def visit_jump_arguments(node)
      if (call = jump_block_argument(node))
        args = visit_arguments([call.without_block])
        bounds(node.location)
        jump = yield args
        block = visit(call.block)
        bounds(node.location)
        on_method_add_block(jump, block)
      else
        args = visit(node.arguments)
        bounds(node.location)
        yield args
      end
    end

    def constant_brace_command?(node)
      node.block.is_a?(Syntax::BlockNode) && node.opening_loc.nil? && node.call_operator == "::" &&
        node.block.opening == "{" && node.name.match?(/\A[[:upper:]][[:word:]]*\z/)
    end

    # Returns true if the given node is a command node.
    def command?(node)
      if node.is_a?(Syntax::DefNode) && node.equal_loc
        # An endless_command keeps the command form through not and rescue.
        node = node.body.body.first
        loop do
          case node
          when Syntax::RescueModifierNode
            node = node.expression
          when Syntax::CallNode
            break unless node.call_operator_loc.nil? && node.message == "not" && node.opening_loc.nil?
            node = node.receiver
          when Syntax::ReturnNode, Syntax::BreakNode, Syntax::NextNode
            return !node.arguments.nil?
          else
            break
          end
        end
      end

      case node
      when Syntax::CallNode
        node.opening_loc.nil? && node.equal_loc.nil? &&
          (constant_brace_command?(node) || ((node.arguments || node.block.is_a?(Syntax::BlockArgumentNode)) &&
            (node.call_operator_loc || !BINARY_OPERATORS.include?(node.name))))
      when Syntax::SuperNode
        node.lparen_loc.nil?
      when Syntax::YieldNode
        node.lparen_loc.nil? && !node.arguments.nil?
      end
    end

    # foo.bar += baz
    # ^^^^^^^^^^^^^^^
    def visit_call_operator_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.call_operator_loc)
      call_operator = visit_call_operator(node.call_operator)

      bounds(node.message_loc)
      message = visit_token(node.message, false)

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_field(receiver, call_operator, message)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo.bar &&= baz
    # ^^^^^^^^^^^^^^^
    def visit_call_and_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.call_operator_loc)
      call_operator = visit_call_operator(node.call_operator)

      bounds(node.message_loc)
      message = visit_token(node.message, false)

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_field(receiver, call_operator, message)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo.bar ||= baz
    # ^^^^^^^^^^^^^^^
    def visit_call_or_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.call_operator_loc)
      call_operator = visit_call_operator(node.call_operator)

      bounds(node.message_loc)
      message = visit_token(node.message, false)

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_field(receiver, call_operator, message)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo.bar, = 1
    # ^^^^^^^
    def visit_call_target_node(node)
      visit_call_target(node, true)
    end

    # A single for target and a rescue variable use the lhs production.
    def visit_target(node)
      node.is_a?(Syntax::CallTargetNode) ? visit_call_target(node, false) : visit(node)
    end

    def visit_call_target(node, multiple)
      receiver = visit(node.receiver)

      bounds(node.call_operator_loc)
      operator = node.call_operator
      call_operator = visit_call_operator(operator)

      bounds(node.message_loc)
      message = visit_token(node.message, false)

      bounds(node.location)
      if multiple && operator == "::"
        on_const_path_field(receiver, message)
      else
        on_field(receiver, call_operator, message)
      end
    end

    # foo => bar => baz
    #        ^^^^^^^^^^
    def visit_capture_pattern_node(node)
      value = visit_pattern_node(node.value)

      bounds(node.operator_loc)
      on_op("=>")

      target = visit_pattern_node(node.target)

      bounds(node.location)
      settled(on_binary(value, :"=>", target))
    end

    # case foo; when bar; end
    # ^^^^^^^^^^^^^^^^^^^^^^^
    def visit_case_node(node)
      bounds(node.case_keyword_loc)
      on_kw("case")

      predicate = visit(node.predicate)
      visited_conditions = node.conditions.map { |condition| visit(condition) }
      visited_else_clause = visit(node.else_clause)

      if !node.else_clause
        bounds(node.end_keyword_loc)
        on_kw("end")
      end

      clauses =
        visited_conditions.reverse_each.inject(visited_else_clause) do |current, condition|
          on_when(*condition, current)
        end

      bounds(node.location)
      on_case(predicate, clauses)
    end

    # case foo; in bar; end
    # ^^^^^^^^^^^^^^^^^^^^^
    def visit_case_match_node(node)
      bounds(node.case_keyword_loc)
      on_kw("case")

      predicate = visit(node.predicate)
      visited_conditions = node.conditions.map do | condition|
        visit(condition)
      end
      visited_else_clause = visit(node.else_clause)

      if !node.else_clause
        bounds(node.end_keyword_loc)
        on_kw("end")
      end

      clauses =
        visited_conditions.reverse_each.inject(visited_else_clause) do |current, condition|
          on_in(*condition, current)
        end

      bounds(node.location)
      on_case(predicate, clauses)
    end

    # class Foo; end
    # ^^^^^^^^^^^^^^
    def visit_class_node(node)
      bounds(node.class_keyword_loc)
      on_kw("class")

      constant_path =
        if node.constant_path.is_a?(Syntax::ConstantReadNode)
          bounds(node.constant_path.location)
          on_const_ref(on_const(node.constant_path.name.to_s))
        else
          visit_constant_path_node(node.constant_path, true)
        end

      if node.inheritance_operator_loc
        bounds(node.inheritance_operator_loc)
        on_op("<")
      end

      superclass = visit(node.superclass)
      bodystmt = visit_body_node(node.superclass&.location || node.constant_path.location, node.body, node.superclass.nil?, terminator: !node.superclass.nil?)

      bounds(node.end_keyword_loc)
      on_kw("end")

      bounds(node.location)
      on_class(constant_path, superclass, bodystmt)
    end

    # @@foo
    # ^^^^^
    def visit_class_variable_read_node(node)
      bounds(node.location)
      on_var_ref(on_cvar(node.slice))
    end

    # @@foo = 1
    # ^^^^^^^^^
    def visit_class_variable_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_cvar(node.name.to_s))

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # @@foo += bar
    # ^^^^^^^^^^^^
    def visit_class_variable_operator_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_cvar(node.name.to_s))

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @@foo &&= bar
    # ^^^^^^^^^^^^^
    def visit_class_variable_and_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_cvar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @@foo ||= bar
    # ^^^^^^^^^^^^^
    def visit_class_variable_or_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_cvar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @@foo, = bar
    # ^^^^^
    def visit_class_variable_target_node(node)
      bounds(node.location)
      on_var_field(on_cvar(node.name.to_s))
    end

    # Foo
    # ^^^
    def visit_constant_read_node(node)
      bounds(node.location)
      on_var_ref(on_const(node.name.to_s))
    end

    # Foo = 1
    # ^^^^^^^
    def visit_constant_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_const(node.name.to_s))

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # Foo += bar
    # ^^^^^^^^^^^
    def visit_constant_operator_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_const(node.name.to_s))

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo &&= bar
    # ^^^^^^^^^^^^
    def visit_constant_and_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_const(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo ||= bar
    # ^^^^^^^^^^^^
    def visit_constant_or_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_const(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo, = bar
    # ^^^
    def visit_constant_target_node(node)
      bounds(node.location)
      on_var_field(on_const(node.name.to_s))
    end

    # Foo::Bar
    # ^^^^^^^^
    def visit_constant_path_node(node, definition = false)
      if node.parent.nil?
        if node.delimiter_loc
          bounds(node.delimiter_loc)
          on_op("::")
        end

        bounds(node.name_loc)
        child = on_const(node.name.to_s)

        bounds(node.location)
        on_top_const_ref(child)
      else
        parent = definition && node.parent.is_a?(Syntax::ConstantPathNode) ? visit_constant_path_node(node.parent, true) : visit(node.parent)
        settle_variable(parent) if definition

        bounds(node.delimiter_loc)
        on_op("::")

        bounds(node.name_loc)
        child = on_const(node.name.to_s)

        bounds(node.location)
        on_const_path_ref(parent, child)
      end
    end

    # Foo::Bar = 1
    # ^^^^^^^^^^^^
    def visit_constant_path_write_node(node)
      target = visit_constant_path_write_node_target(node.target)

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # Visit a constant path that is part of a write node.
    def visit_constant_path_write_node_target(node)
      if node.parent.nil?
        if node.delimiter_loc
          bounds(node.delimiter_loc)
          on_op("::")
        end

        bounds(node.name_loc)
        child = on_const(node.name.to_s)

        yield if block_given?
        bounds(node.location)
        on_top_const_field(child)
      else
        parent = visit(node.parent)

        bounds(node.delimiter_loc)
        on_op("::")

        bounds(node.name_loc)
        child = on_const(node.name.to_s)

        yield if block_given?
        bounds(node.location)
        on_const_path_field(parent, child)
      end
    end

    # Foo::Bar += baz
    # ^^^^^^^^^^^^^^^
    def visit_constant_path_operator_write_node(node)
      operator = value = nil
      target = visit_constant_path_write_node_target(node.target) do
        bounds(node.binary_operator_loc)
        operator = on_op("#{node.binary_operator}=")
        value = visit_write_value(node.value)
      end

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo::Bar &&= baz
    # ^^^^^^^^^^^^^^^^
    def visit_constant_path_and_write_node(node)
      operator = value = nil
      target = visit_constant_path_write_node_target(node.target) do
        bounds(node.operator_loc)
        operator = on_op("&&=")
        value = visit_write_value(node.value)
      end

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo::Bar ||= baz
    # ^^^^^^^^^^^^^^^^
    def visit_constant_path_or_write_node(node)
      operator = value = nil
      target = visit_constant_path_write_node_target(node.target) do
        bounds(node.operator_loc)
        operator = on_op("||=")
        value = visit_write_value(node.value)
      end

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # Foo::Bar, = baz
    # ^^^^^^^^
    def visit_constant_path_target_node(node)
      visit_constant_path_write_node_target(node)
    end

    # def foo; end
    # ^^^^^^^^^^^^
    #
    # def self.foo; end
    # ^^^^^^^^^^^^^^^^^
    def visit_def_node(node)
      bounds(node.def_keyword_loc)
      on_kw("def")

      receiver = visit(node.receiver)
      settle_variable(receiver) if node.receiver && @shift.event != :kw
      operator =
        if !node.operator_loc.nil?
          bounds(node.operator_loc)
          node.operator == "." ? on_period(".") : on_op("::")
        end

      bounds(node.name_loc)
      name = visit_token(node.name_loc.slice)

      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      parameters =
        if node.parameters.nil?
          bounds(node.location)
          on_params(nil, nil, nil, nil, nil, nil, nil)
        else
          visit(node.parameters)
        end
      parameters.ahead = :newline if !node.lparen_loc && @shift.event == :label

      if !node.lparen_loc.nil?
        bounds(node.rparen_loc)
        on_rparen(")")
        bounds(node.lparen_loc)
        parameters = on_paren(parameters)
      end

      if node.equal_loc
        bounds(node.equal_loc)
        on_op("=")
      end

      bodystmt =
        if node.equal_loc.nil?
          visit_body_node(node.rparen_loc || node.end_keyword_loc, node.body, terminator: node.lparen_loc.nil?)
        else
          body = visit(node.body.body.first)

          bounds(node.body.location)
          settled(on_bodystmt(body, nil, nil, nil), true)
        end

      if node.end_keyword_loc
        bounds(node.end_keyword_loc)
        on_kw("end")
      end

      bounds(node.location)
      if receiver
        on_defs(receiver, operator, name, parameters, bodystmt)
      else
        on_def(name, parameters, bodystmt)
      end
    end

    # defined? a
    # ^^^^^^^^^^
    #
    # defined?(a)
    # ^^^^^^^^^^^
    def visit_defined_node(node)
      bounds(node.keyword_loc)
      on_kw("defined?")

      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      expression = visit(node.value)

      if node.rparen_loc
        bounds(node.rparen_loc)
        on_rparen(")")
      end

      # Very weird circumstances here where something like:
      #
      #     defined?
      #     (1)
      #
      # gets parsed in Ruby as having only the `1` expression but in Ripper it
      # gets parsed as having a parentheses node. In this case we need to
      # synthesize that node to match Ripper's behavior.
      if node.lparen_loc && node.keyword_loc.join(node.lparen_loc).slice.include?("\n")
        bounds(node.lparen_loc.join(node.rparen_loc))
        expression = on_paren(on_stmts_add(on_stmts_new, expression))
      end

      bounds(node.location)
      settled(on_defined(expression), !node.lparen_loc)
    end

    # if foo then bar else baz end
    #                 ^^^^^^^^^^^^
    def visit_else_node(node)
      bounds(node.else_keyword_loc)
      on_kw("else")

      else_statements = visit_statements_node_body(node.statements)

      bounds(node.end_keyword_loc)
      on_kw("end")
      bounds(node.location)
      on_else(else_statements)
    end

    # "foo #{bar}"
    #      ^^^^^^
    def visit_embedded_statements_node(node)
      bounds(node.opening_loc)
      on_embexpr_beg(node.opening)

      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements
        else
          visit(node.statements)
        end

      bounds(node.closing_loc)
      on_embexpr_end(node.closing)

      bounds(node.location)
      on_string_embexpr(statements)
    end

    # "foo #@bar"
    #      ^^^^^
    def visit_embedded_variable_node(node)
      bounds(node.operator_loc)
      on_embvar(node.operator)

      variable = settle_variable(visit(node.variable))

      bounds(node.location)
      on_string_dvar(variable)
    end

    # Visit an EnsureNode node.
    def visit_ensure_node(node)
      bounds(node.ensure_keyword_loc)
      on_kw("ensure")

      statements = visit_statements_node_body(node.statements)

      bounds(node.location)
      on_ensure(statements)
    end

    # false
    # ^^^^^
    def visit_false_node(node)
      bounds(node.location)
      on_var_ref(on_kw("false"))
    end

    # foo => [*, bar, *]
    #        ^^^^^^^^^^^
    def visit_find_pattern_node(node)
      constant = visit(node.constant)
      settled(constant) if node.constant.is_a?(Syntax::ConstantReadNode)

      if node.opening_loc
        bounds(node.opening_loc)
        node.opening == "[" ? on_lbracket("[") : on_lparen("(")
      end
      bounds(node.left.operator_loc)
      on_op("*")

      left =
        if node.left.expression.nil?
          bounds(node.left.location)
          on_var_field(nil)
        else
          visit_pattern_node(node.left.expression)
        end

      requireds = node.requireds.map { |part| visit_pattern_node(part) } if node.requireds.any?

      bounds(node.right.operator_loc)
      on_op("*")

      right =
        if node.right.expression.nil?
          bounds(node.right.location)
          on_var_field(nil)
        else
          visit_pattern_node(node.right.expression)
        end

      if node.closing_loc
        bounds(node.closing_loc)
        node.closing == "]" ? on_rbracket("]") : on_rparen(")")
      end
      bounds(node.location)
      on_fndptn(constant, left, requireds, right)
    end

    # if foo .. bar; end
    #    ^^^^^^^^^^
    def visit_flip_flop_node(node)
      left = visit(node.left)

      bounds(node.operator_loc)
      on_op(node.operator)

      right = visit(node.right)

      bounds(node.location)
      if node.exclude_end?
        on_dot3(left, right)
      else
        on_dot2(left, right)
      end
    end

    # 1.0
    # ^^^
    def visit_float_node(node)
      visit_number_node(node) { |text| on_float(text) }
    end

    # for foo in bar do end
    # ^^^^^^^^^^^^^^^^^^^^^
    def visit_for_node(node)
      bounds(node.for_keyword_loc)
      on_kw("for")

      index = visit_target(node.index)
      bounds(node.in_keyword_loc)
      on_kw("in")

      collection = visit(node.collection)
      if node.do_keyword_loc
        bounds(node.do_keyword_loc)
        on_kw("do")
      end
      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements(terminator: true)
        else
          visit_statements_after_header(node.statements, node.do_keyword_loc)
        end

      bounds(node.end_keyword_loc)
      on_kw("end")

      bounds(node.location)
      on_for(index, collection, statements)
    end

    # def foo(...); bar(...); end
    #                   ^^^
    def visit_forwarding_arguments_node(node)
      bounds(node.location)
      on_op("...")
      settled(on_args_forward, true)
    end

    # def foo(...); end
    #         ^^^
    def visit_forwarding_parameter_node(node)
      bounds(node.location)
      on_op("...")
      on_args_forward
    end

    # super
    # ^^^^^
    #
    # super {}
    # ^^^^^^^^
    def visit_forwarding_super_node(node)
      bounds(node.location)
      on_kw("super")

      if node.block.nil?
        bounds(node.location)
        on_zsuper
      else
        call = on_zsuper
        on_method_add_block(call, visit(node.block))
      end
    end

    # $foo
    # ^^^^
    def visit_global_variable_read_node(node)
      bounds(node.location)
      on_var_ref(on_gvar(node.name.to_s))
    end

    # $foo = 1
    # ^^^^^^^^
    def visit_global_variable_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_gvar(node.name.to_s))

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # $foo += bar
    # ^^^^^^^^^^^
    def visit_global_variable_operator_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_gvar(node.name.to_s))

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # $foo &&= bar
    # ^^^^^^^^^^^^
    def visit_global_variable_and_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_gvar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # $foo ||= bar
    # ^^^^^^^^^^^^
    def visit_global_variable_or_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_gvar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # $foo, = bar
    # ^^^^
    def visit_global_variable_target_node(node)
      bounds(node.location)
      on_var_field(on_gvar(node.name.to_s))
    end

    # {}
    # ^^
    def visit_hash_node(node)
      bounds(node.opening_loc)
      on_lbrace("{")

      elements =
        if node.elements.any?
          args = visit_all(node.elements)

          bounds(node.elements.first.location)
          on_assoclist_from_args(args)
        end

      bounds(node.closing_loc)
      on_rbrace("}")
      bounds(node.location)
      on_hash(elements)
    end

    # foo => {}
    #        ^^
    def visit_hash_pattern_node(node)
      constant = visit(node.constant)
      settled(constant) if node.constant.is_a?(Syntax::ConstantReadNode)

      if node.constant
        bounds(node.opening_loc)
        node.opening == "[" ? on_lbracket("[") : on_lparen("(")
      elsif node.opening_loc
        bounds(node.opening_loc)
        on_lbrace("{")
      end

      elements =
        if node.elements.any? || !node.rest.nil?
          node.elements.map do |element|
            [
              if (key = element.key).opening_loc.nil?
                visit(key)
              else
                bounds(key.opening_loc)
                on_tstring_beg(key.opening)
                name = on_string_content
                if !key.value.empty?
                  name = add_tstring_content(name, key.value_loc, raw: key.opening == "'") { |content, part| on_string_add(content, part) }
                end
                close_string(key)
                name
              end,
              visit_pattern_node(element.value)
            ]
          end
        end

      rest =
        case node.rest
        when Syntax::AssocSplatNode
          bounds(node.rest.operator_loc)
          on_op("**")
          visit_pattern_node(node.rest.value)
        when Syntax::NoKeywordsParameterNode
          bounds(node.rest.operator_loc)
          on_op("**")
          bounds(node.rest.keyword_loc)
          on_kw("nil")
          settled(on_var_field(:nil))
        end

      if node.constant
        bounds(node.closing_loc)
        node.closing == "]" ? on_rbracket("]") : on_rparen(")")
      elsif node.closing_loc
        bounds(node.closing_loc)
        on_rbrace("}")
      end
      bounds(node.location)
      if node.closing_loc || (node.rest && @shift.event != :op)
        settled(on_hshptn(constant, elements, rest))
      else
        settled(on_hshptn(constant, elements, rest), @shift.event == :label ? :newline : true)
      end
    end

    # if foo then bar end
    # ^^^^^^^^^^^^^^^^^^^
    #
    # bar if foo
    # ^^^^^^^^^^
    #
    # foo ? bar : baz
    # ^^^^^^^^^^^^^^^
    def visit_if_node(node)
      if node.then_keyword == "?"
        predicate = visit(node.predicate)

        bounds(node.then_keyword_loc)
        on_op("?")

        truthy = visit_operand(node.statements.body.first)

        bounds(node.subsequent.else_keyword_loc)
        on_op(":")

        falsy = visit_operand(node.subsequent.statements.body.first)

        bounds(node.location)
        on_ifop(predicate, truthy, falsy)
      elsif node.statements.nil? || (node.predicate.location.start_offset < node.statements.location.start_offset)
        bounds(node.if_keyword_loc)
        on_kw(node.if_keyword)
        predicate = visit(node.predicate)
        if node.then_keyword_loc && node.then_keyword != "?"
          bounds(node.then_keyword_loc)
          on_kw("then")
        end
        statements =
          if node.statements.nil?
            bounds(node.location)
            no_statements(terminator: true)
          else
            visit_statements_after_header(node.statements, node.then_keyword_loc)
          end
        subsequent = visit(node.subsequent)

        if node.end_keyword_loc && !node.subsequent
          bounds(node.end_keyword_loc)
          on_kw("end")
        end

        bounds(node.location)
        if node.if_keyword == "if"
          on_if(predicate, statements, subsequent)
        else
          on_elsif(predicate, statements, subsequent)
        end
      else
        statements = visit(node.statements.body.first)
        bounds(node.if_keyword_loc)
        on_kw(node.if_keyword)
        predicate = visit(node.predicate)

        bounds(node.location)
        on_if_mod(predicate, statements)
      end
    end

    # 1i
    # ^^
    def visit_imaginary_node(node)
      visit_number_node(node) { |text| on_imaginary(text) }
    end

    # { foo: }
    #   ^^^^
    def visit_implicit_node(node)
    end

    # foo { |bar,| }
    #           ^
    def visit_implicit_rest_node(node)
      bounds(node.location)
      on_comma(",")
      on_excessed_comma
    end

    # case foo; in bar; end
    # ^^^^^^^^^^^^^^^^^^^^^
    def visit_in_node(node)
      # This is a special case where we're not going to call on_in directly
      # because we don't have access to the subsequent. Instead, we'll return
      # the component parts and let the parent node handle it.
      bounds(node.in_loc)
      on_kw("in")

      guard = node.pattern
      pattern =
        if guard.is_a?(Syntax::IfNode) || guard.is_a?(Syntax::UnlessNode)
          body = visit_pattern_node(guard.statements.body.first)
          keyword = guard.is_a?(Syntax::IfNode) ? guard.if_keyword_loc : guard.keyword_loc
          bounds(keyword)
          on_kw(keyword.slice)
          predicate = visit(guard.predicate)
          bounds(guard.location)
          guard.is_a?(Syntax::IfNode) ? on_if_mod(predicate, body) : on_unless_mod(predicate, body)
        else
          visit_pattern_node(guard)
        end

      if node.then_loc
        bounds(node.then_loc)
        on_kw("then")
      end
      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements(terminator: true)
        else
          visit_statements_after_header(node.statements, node.then_loc)
        end

      [pattern, statements]
    end

    # foo[bar] += baz
    # ^^^^^^^^^^^^^^^
    def visit_index_operator_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.opening_loc)
      on_lbracket("[")

      arguments, _ = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc))

      bounds(node.closing_loc)
      on_rbracket("]")

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_aref_field(receiver, arguments)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo[bar] &&= baz
    # ^^^^^^^^^^^^^^^^
    def visit_index_and_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.opening_loc)
      on_lbracket("[")

      arguments, _ = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc))

      bounds(node.closing_loc)
      on_rbracket("]")

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_aref_field(receiver, arguments)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo[bar] ||= baz
    # ^^^^^^^^^^^^^^^^
    def visit_index_or_write_node(node)
      receiver = visit(node.receiver)

      bounds(node.opening_loc)
      on_lbracket("[")

      arguments, _ = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc))

      bounds(node.closing_loc)
      on_rbracket("]")

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      target = on_aref_field(receiver, arguments)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo[bar], = 1
    # ^^^^^^^^
    def visit_index_target_node(node)
      receiver = visit(node.receiver)

      bounds(node.opening_loc)
      on_lbracket("[")

      arguments, _ = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.closing_loc))

      bounds(node.closing_loc)
      on_rbracket("]")

      bounds(node.location)
      on_aref_field(receiver, arguments)
    end

    # @foo
    # ^^^^
    def visit_instance_variable_read_node(node)
      bounds(node.location)
      on_var_ref(on_ivar(node.name.to_s))
    end

    # @foo = 1
    # ^^^^^^^^
    def visit_instance_variable_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ivar(node.name.to_s))

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # @foo += bar
    # ^^^^^^^^^^^
    def visit_instance_variable_operator_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ivar(node.name.to_s))

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @foo &&= bar
    # ^^^^^^^^^^^^
    def visit_instance_variable_and_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ivar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @foo ||= bar
    # ^^^^^^^^^^^^
    def visit_instance_variable_or_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ivar(node.name.to_s))

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # @foo, = bar
    # ^^^^
    def visit_instance_variable_target_node(node)
      bounds(node.location)
      on_var_field(on_ivar(node.name.to_s))
    end

    # 1
    # ^
    def visit_integer_node(node)
      visit_number_node(node) { |text| on_int(text) }
    end

    # if /foo #{bar}/ then end
    #    ^^^^^^^^^^^^
    def visit_interpolated_match_last_line_node(node)
      bounds(node.opening_loc)
      on_regexp_beg(node.opening)

      bounds(node.parts.first.location)
      parts =
        add_string_parts(on_regexp_new, node.parts) { |content, part| on_regexp_add(content, part) }

      bounds(node.closing_loc)
      closing = on_regexp_end(node.closing)

      bounds(node.location)
      on_regexp_literal(parts, closing)
    end

    # /foo #{bar}/
    # ^^^^^^^^^^^^
    def visit_interpolated_regular_expression_node(node)
      bounds(node.opening_loc)
      on_regexp_beg(node.opening)

      bounds(node.parts.first.location)
      parts =
        add_string_parts(on_regexp_new, node.parts) { |content, part| on_regexp_add(content, part) }

      bounds(node.closing_loc)
      closing = on_regexp_end(node.closing)

      bounds(node.location)
      on_regexp_literal(parts, closing)
    end

    # "foo #{bar}"
    # ^^^^^^^^^^^^
    def visit_interpolated_string_node(node)
      with_string_bounds(node) do
        if node.opening&.start_with?("<<~")
          heredoc = visit_heredoc_string_node(node)

          close_string(node)
          bounds(node.location)
          on_string_literal(heredoc)
        elsif !node.opening&.start_with?("<<") && node.parts.length > 1 && node.parts.any? { |part| (part.is_a?(Syntax::StringNode) || part.is_a?(Syntax::InterpolatedStringNode)) && !part.opening_loc.nil? }
          first, *rest = node.parts
          rest.inject(visit(first)) do |content, part|
            concat = visit(part)

            bounds(part.location)
            on_string_concat(content, concat)
          end
        else
          bounds(node.parts.first.location)
          parts =
            add_string_parts(on_string_content, node.parts, lines: node.opening&.start_with?("<<-")) { |content, part| on_string_add(content, part) }

          close_string(node)
          bounds(node.location)
          on_string_literal(parts)
        end
      end
    end

    # :"foo #{bar}"
    # ^^^^^^^^^^^^^
    def visit_interpolated_symbol_node(node)
      with_string_bounds(node) do
        bounds(node.parts.first.location)
        parts =
          add_string_parts(on_string_content, node.parts) { |content, part| on_string_add(content, part) }

        close_string(node)
        bounds(node.location)
        on_dyna_symbol(parts)
      end
    end

    # `foo #{bar}`
    # ^^^^^^^^^^^^
    def visit_interpolated_x_string_node(node)
      with_string_bounds(node) do
        if node.opening.start_with?("<<~")
          heredoc = visit_heredoc_x_string_node(node)

          close_string(node)
          bounds(node.location)
          on_xstring_literal(heredoc)
        else
          bounds(node.parts.first.location)
          parts =
            add_string_parts(on_xstring_new, node.parts, lines: node.opening.start_with?("<<-")) { |content, part| on_xstring_add(content, part) }

          close_string(node)
          bounds(node.location)
          on_xstring_literal(parts)
        end
      end
    end

    # Visit the parts of an interpolated string-like node.
    def add_string_parts(base, parts, lines: false, &)
      parts.inject(base) { |result, part| add_string_part(result, part, lines: lines, &) }
    end

    def add_string_part(base, part, lines: false, &)
      if part.is_a?(Syntax::StringNode)
        add_tstring_content(base, part.content_loc, lines: lines, &)
      else
        yield base, visit(part)
      end
    end

    # Dispatches the text at a location. CRuby starts a new token at each `#$` and
    # `#@`, also where no name of a variable follows, except in `raw` strings.
    # In a `<<-` or `<<~` heredoc (`lines`), it does so after a `\\` at the end of a
    # line, too.
    def add_tstring_content(base, location, content = location.slice, raw: false, lines: false)
      offset = location.start_offset
      pieces = lines && !raw ? LexCompat.split_continued(content) : [content]
      pieces = pieces.flat_map { |piece| LexCompat.split_content(piece) } unless raw
      pieces.inject(base) do |result, piece|
        bounds(location.copy(start_offset: offset))
        offset += piece.bytesize
        yield result, on_tstring_content(piece)
      end
    end

    # -> { it }
    #      ^^
    def visit_it_local_variable_read_node(node)
      bounds(node.location)
      on_vcall(on_ident(node.slice))
    end

    # -> { it }
    # ^^^^^^^^^
    def visit_it_parameters_node(node)
    end

    # foo(bar: baz)
    #     ^^^^^^^^
    def visit_keyword_hash_node(node)
      elements = visit_all(node.elements)
      yield if block_given?

      bounds(node.location)
      on_bare_assoc_hash(elements)
    end

    # def foo(**bar); end
    #         ^^^^^
    #
    # def foo(**); end
    #         ^^
    def visit_keyword_rest_parameter_node(node)
      bounds(node.operator_loc)
      on_op("**")

      if node.name_loc.nil?
        bounds(node.location)
        on_kwrest_param(nil)
      else
        bounds(node.name_loc)
        name = on_ident(node.name.to_s)

        bounds(node.location)
        on_kwrest_param(name)
      end
    end

    # -> {}
    def visit_lambda_node(node)
      bounds(node.operator_loc)
      on_tlambda(node.operator)

      parameters =
        if node.parameters.is_a?(Syntax::BlockParametersNode)
          if node.parameters.opening_loc
            bounds(node.parameters.opening_loc)
            on_lparen("(")
          end

          # Ripper does not track block-locals within lambdas, so we skip
          # directly to the parameters here.
          params =
            if node.parameters.parameters.nil?
              bounds(node.location)
              on_params(nil, nil, nil, nil, nil, nil, nil)
            else
              visit(node.parameters.parameters)
            end

          visit_all(node.parameters.locals)

          if node.parameters.closing_loc
            bounds(node.parameters.closing_loc)
            on_rparen(")")
          end

          if node.parameters.opening_loc.nil?
            params
          else
            bounds(node.parameters.opening_loc)
            on_paren(params)
          end
        else
          bounds(node.location)
          on_params(nil, nil, nil, nil, nil, nil, nil)
        end

      braces = node.opening == "{"
      bounds(node.opening_loc)
      if braces
        on_tlambeg(node.opening)
      else
        on_kw("do")
      end

      body =
        case node.body
        when nil
          bounds(node.location)
          stmts = no_statements

          bounds(node.location)
          braces ? stmts : on_bodystmt(stmts, nil, nil, nil)
        when Syntax::StatementsNode
          stmts = visit_statements_node_body(node.body)

          bounds(node.body.location)
          braces ? stmts : on_bodystmt(stmts, nil, nil, nil)
        when Syntax::BeginNode
          visit_body_node(node.opening_loc, node.body)
        else
          raise
        end

        bounds(node.closing_loc)
      if braces
        on_rbrace("}")
      else
        on_kw("end")
      end

      bounds(node.location)
      on_lambda(parameters, body)
    end

    # foo
    # ^^^
    def visit_local_variable_read_node(node)
      bounds(node.location)
      on_var_ref(on_ident(node.slice))
    end

    # foo = 1
    # ^^^^^^^
    def visit_local_variable_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ident(node.name_loc.slice))

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_assign(target, value)
    end

    # foo += bar
    # ^^^^^^^^^^
    def visit_local_variable_operator_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ident(node.name_loc.slice))

      bounds(node.binary_operator_loc)
      operator = on_op("#{node.binary_operator}=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo &&= bar
    # ^^^^^^^^^^^
    def visit_local_variable_and_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ident(node.name_loc.slice))

      bounds(node.operator_loc)
      operator = on_op("&&=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo ||= bar
    # ^^^^^^^^^^^
    def visit_local_variable_or_write_node(node)
      bounds(node.name_loc)
      target = on_var_field(on_ident(node.name_loc.slice))

      bounds(node.operator_loc)
      operator = on_op("||=")
      value = visit_write_value(node.value)

      bounds(node.location)
      on_opassign(target, operator, value)
    end

    # foo, = bar
    # ^^^
    def visit_local_variable_target_node(node)
      bounds(node.location)
      on_var_field(on_ident(node.name.to_s))
    end

    # if /foo/ then end
    #    ^^^^^
    def visit_match_last_line_node(node)
      bounds(node.opening_loc)
      on_regexp_beg(node.opening)

      content = add_tstring_content(on_regexp_new, node.content_loc) { |parts, part| on_regexp_add(parts, part) }

      bounds(node.closing_loc)
      closing = on_regexp_end(node.closing)

      on_regexp_literal(content, closing)
    end

    # foo in bar
    # ^^^^^^^^^^
    def visit_match_predicate_node(node)
      value = visit(node.value)
      bounds(node.operator_loc)
      on_kw("in")
      pattern = visit_pattern_node(node.pattern)
      pattern = settled(on_in(pattern, nil, nil), pattern.is_a?(Reduction) && pattern.ahead == :newline ? :newline : true)

      on_case(value, pattern)
    end

    # foo => bar
    # ^^^^^^^^^^
    def visit_match_required_node(node)
      value = visit(node.value)

      bounds(node.operator_loc)
      on_op("=>")

      pattern = visit_pattern_node(node.pattern)
      pattern = settled(on_in(pattern, nil, nil), pattern.is_a?(Reduction) && pattern.ahead == :newline ? :newline : true)

      on_case(value, pattern)
    end

    # /(?<foo>foo)/ =~ bar
    # ^^^^^^^^^^^^^^^^^^^^
    def visit_match_write_node(node)
      visit(node.call)
    end

    # A node that is missing from the syntax tree. This is only used in the
    # case of a syntax error.
    def visit_missing_node(node)
      raise "Cannot visit missing nodes directly."
    end

    # module Foo; end
    # ^^^^^^^^^^^^^^^
    def visit_module_node(node)
      bounds(node.module_keyword_loc)
      on_kw("module")

      constant_path =
        if node.constant_path.is_a?(Syntax::ConstantReadNode)
          bounds(node.constant_path.location)
          on_const_ref(on_const(node.constant_path.name.to_s))
        else
          visit_constant_path_node(node.constant_path, true)
        end

      bodystmt = visit_body_node(node.constant_path.location, node.body, true)

      bounds(node.end_keyword_loc)
      on_kw("end")

      bounds(node.location)
      on_module(constant_path, bodystmt)
    end

    # (foo, bar), bar = qux
    # ^^^^^^^^^^
    def visit_multi_target_node(node)
      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      bounds(node.location)
      targets = visit_multi_target_node_targets(node.lefts, node.rest, node.rights, true)

      if node.rparen_loc
        bounds(node.rparen_loc)
        on_rparen(")")
      end

      if node.lparen_loc.nil?
        targets
      else
        bounds(node.lparen_loc)
        on_mlhs_paren(targets)
      end
    end

    # Visit the targets of a multi-target node.
    def visit_multi_target_node_targets(lefts, rest, rights, skippable)
      if skippable && lefts.length == 1 && lefts.first.is_a?(Syntax::MultiTargetNode) && rest.nil? && rights.empty?
        return visit(lefts.first)
      end

      mlhs = on_mlhs_new

      lefts.each_with_index do |left, index|
        target = visit(left)
        settled(target) if index > 0 && left.is_a?(Syntax::MultiTargetNode)
        mlhs = on_mlhs_add(mlhs, target)
      end

      case rest
      when nil
        # do nothing
      when Syntax::ImplicitRestNode
        rest = nil
      else
        star = visit(rest)
      end

      if rights.any?
        bounds(rights.first.location)
        post = on_mlhs_new

        rights.each do |right|
          target = visit(right)
          settled(target) if right.is_a?(Syntax::MultiTargetNode)
          list = post
          post = on_mlhs_add(post, target)
          [list, post].each { |reduction| settled(reduction) } if right.is_a?(Syntax::MultiTargetNode)
        end
      end

      if rest
        bounds((rights.last || rest).location)
        mlhs = on_mlhs_add_star(mlhs, star)
      end
      mlhs = on_mlhs_add_post(mlhs, post) if post

      mlhs
    end

    # foo, bar = baz
    # ^^^^^^^^^^^^^^
    def visit_multi_write_node(node)
      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      bounds(node.location)
      targets = visit_multi_target_node_targets(node.lefts, node.rest, node.rights, true)

      if node.rparen_loc
        bounds(node.rparen_loc)
        on_rparen(")")
      end

      targets = on_mlhs_paren(targets) if node.lparen_loc

      bounds(node.operator_loc)
      on_op("=")

      value = visit_write_value(node.value)

      bounds(node.location)
      on_massign(targets, value)
    end

    # next
    # ^^^^
    #
    # next foo
    # ^^^^^^^^
    def visit_next_node(node)
      bounds(node.keyword_loc)
      on_kw("next")

      if node.arguments.nil?
        bounds(node.location)
        on_next(on_args_new)
      else
        visit_jump_arguments(node) { |arguments| on_next(arguments) }
      end
    end

    # nil
    # ^^^
    def visit_nil_node(node)
      bounds(node.location)
      on_var_ref(on_kw("nil"))
    end

    # def foo(**nil); end
    #         ^^^^^
    def visit_no_keywords_parameter_node(node)
      bounds(node.operator_loc)
      on_op("**")
      bounds(node.keyword_loc)
      on_kw("nil")
      bounds(node.location)
      on_nokw_param(nil)

      :nil
    end

    # -> { _1 + _2 }
    # ^^^^^^^^^^^^^^
    def visit_numbered_parameters_node(node)
    end

    # $1
    # ^^
    def visit_numbered_reference_read_node(node)
      bounds(node.location)
      on_backref(node.slice)
    end

    # def foo(bar: baz); end
    #         ^^^^^^^^
    def visit_optional_keyword_parameter_node(node)
      bounds(node.name_loc)
      name = on_label("#{node.name}:")
      value = visit(node.value)

      [name, value]
    end

    # def foo(bar = 1); end
    #         ^^^^^^^
    def visit_optional_parameter_node(node)
      bounds(node.name_loc)
      name = on_ident(node.name.to_s)

      bounds(node.operator_loc)
      on_op("=")

      value = visit(node.value)

      [name, value]
    end

    # a or b
    # ^^^^^^
    def visit_or_node(node)
      left = visit(node.left)

      bounds(node.operator_loc)
      if node.operator == "or"
        on_kw("or")
      else
        on_op("||")
      end

      right = node.operator == "or" ? visit(node.right) : visit_operand(node.right)

      bounds(node.location)
      on_binary(left, node.operator.to_sym, right)
    end

    # def foo(bar, *baz); end
    #         ^^^^^^^^^
    def visit_parameters_node(node)
      requireds = node.requireds.map { |required| required.is_a?(Syntax::MultiTargetNode) ? visit_destructured_parameter_node(required) : visit(required) } if node.requireds.any?
      optionals = visit_all(node.optionals) if node.optionals.any?
      rest = visit(node.rest)
      posts = node.posts.map { |post| post.is_a?(Syntax::MultiTargetNode) ? visit_destructured_parameter_node(post) : visit(post) } if node.posts.any?
      keywords = visit_all(node.keywords) if node.keywords.any?
      keyword_rest = visit(node.keyword_rest)
      block = visit(node.block)

      bounds(node.location)
      on_params(requireds, optionals, rest, posts, keywords, keyword_rest, block)
    end

    # Visit a destructured positional parameter node.
    def visit_destructured_parameter_node(node)
      first = @reductions.size
      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      bounds(node.location)
      targets = visit_multi_target_node_targets(node.lefts, node.rest, node.rights, false)

      if node.rparen_loc
        bounds(node.rparen_loc)
        on_rparen(")")
      end

      bounds(node.lparen_loc)
      targets = on_mlhs_paren(targets)
      @reductions[first..].each_cons(2) do |reduction, following|
        settled(reduction) if %i[mlhs_add_star mlhs_add_post].none? { |event| event == reduction.event || (reduction.event == :mlhs_new && event == following.event) }
      end
      settled(targets)
      targets
    end

    # ()
    # ^^
    #
    # (1)
    # ^^^
    def visit_parentheses_node(node)
      bounds(node.opening_loc)
      on_lparen("(")

      body =
        if node.body.nil?
          no_statements
        else
          visit(node.body)
        end

      bounds(node.closing_loc)
      on_rparen(")")
      bounds(node.location)
      on_paren(body)
    end

    # foo => ^(bar)
    #        ^^^^^^
    def visit_pinned_expression_node(node)
      bounds(node.operator_loc)
      on_op("^")
      bounds(node.lparen_loc)
      on_lparen("(")

      expression = visit(node.expression)

      bounds(node.rparen_loc)
      on_rparen(")")
      bounds(node.location)
      on_begin(expression)
    end

    # foo = 1 and bar => ^foo
    #                    ^^^^
    def visit_pinned_variable_node(node)
      bounds(node.operator_loc)
      on_op("^")

      visit(node.variable)
    end

    # END {}
    # ^^^^^^
    def visit_post_execution_node(node)
      bounds(node.keyword_loc)
      on_kw("END")
      bounds(node.opening_loc)
      on_lbrace("{")

      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements
        else
          visit(node.statements)
        end

      bounds(node.closing_loc)
      on_rbrace("}")
      bounds(node.location)
      on_END(statements)
    end

    # BEGIN {}
    # ^^^^^^^^
    def visit_pre_execution_node(node)
      bounds(node.keyword_loc)
      on_kw("BEGIN")
      bounds(node.opening_loc)
      on_lbrace("{")

      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements
        else
          visit(node.statements)
        end

      bounds(node.closing_loc)
      on_rbrace("}")
      bounds(node.location)
      on_BEGIN(statements)
    end

    # The top-level program node.
    def visit_program_node(node)
      statements = visit_statements_node_body(node.statements)

      bounds(node.location)
      on_program(statements)
    end

    # 0..5
    # ^^^^
    def visit_range_node(node)
      left = visit(node.left)

      bounds(node.operator_loc)
      on_op(node.operator)

      right = visit(node.right)

      bounds(node.location)
      if node.exclude_end?
        on_dot3(left, right)
      else
        on_dot2(left, right)
      end
    end

    # 1r
    # ^^
    def visit_rational_node(node)
      visit_number_node(node) { |text| on_rational(text) }
    end

    # redo
    # ^^^^
    def visit_redo_node(node)
      bounds(node.location)
      on_kw("redo")
      on_redo
    end

    # /foo/
    # ^^^^^
    def visit_regular_expression_node(node)
      bounds(node.opening_loc)
      on_regexp_beg(node.opening)

      if node.content.empty?
        content = on_regexp_new
        bounds(node.closing_loc)
        closing = on_regexp_end(node.closing)

        on_regexp_literal(content, closing)
      else
        content = add_tstring_content(on_regexp_new, node.content_loc) { |parts, part| on_regexp_add(parts, part) }

        bounds(node.closing_loc)
        closing = on_regexp_end(node.closing)

        on_regexp_literal(content, closing)
      end
    end

    # def foo(bar:); end
    #         ^^^^
    def visit_required_keyword_parameter_node(node)
      bounds(node.name_loc)
      [on_label("#{node.name}:"), false]
    end

    # def foo(bar); end
    #         ^^^
    def visit_required_parameter_node(node)
      bounds(node.location)
      on_ident(node.name.to_s)
    end

    # foo rescue bar
    # ^^^^^^^^^^^^^^
    def visit_rescue_modifier_node(node, operand = false)
      bounds(node.keyword_loc)
      on_kw("rescue")

      expression = visit_write_value(node.expression)
      rescue_expression = operand ? visit_operand(node.rescue_expression) : visit(node.rescue_expression)

      bounds(node.location)
      on_rescue_mod(expression, rescue_expression)
    end

    # begin; rescue; end
    #        ^^^^^^^
    def visit_rescue_node(node)
      bounds(node.keyword_loc)
      on_kw("rescue")

      exceptions =
        case node.exceptions.length
        when 0
          nil
        when 1
          if (exception = node.exceptions.first).is_a?(Syntax::SplatNode)
            bounds(exception.location)
            on_mrhs_add_star(on_mrhs_new, visit(exception))
          else
            [visit(node.exceptions.first)]
          end
        else
          bounds(node.location)
          length = node.exceptions.length

          node.exceptions.each_with_index.inject(on_args_new) do |mrhs, (exception, index)|
            arg = visit(exception)

            bounds(exception.location)
            mrhs = on_mrhs_new_from_args(mrhs) if index == length - 1

            if exception.is_a?(Syntax::SplatNode)
              if index == length - 1
                on_mrhs_add_star(mrhs, arg)
              else
                on_args_add_star(mrhs, arg)
              end
            else
              if index == length - 1
                on_mrhs_add(mrhs, arg)
              else
                on_args_add(mrhs, arg)
              end
            end
          end
        end

      if node.operator_loc
        bounds(node.operator_loc)
        on_op("=>")
      end

      reference = visit_target(node.reference)
      if node.then_keyword_loc
        bounds(node.then_keyword_loc)
        on_kw("then")
      end
      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements(terminator: true)
        else
          visit_statements_after_header(node.statements, node.then_keyword_loc)
        end

      subsequent = visit(node.subsequent)

      bounds(node.location)
      on_rescue(exceptions, reference, statements, subsequent)
    end

    # def foo(*bar); end
    #         ^^^^
    #
    # def foo(*); end
    #         ^
    def visit_rest_parameter_node(node)
      bounds(node.operator_loc)
      on_op("*")

      if node.name_loc.nil?
        bounds(node.location)
        on_rest_param(nil)
      else
        bounds(node.name_loc)
        on_rest_param(on_ident(node.name.to_s))
      end
    end

    # retry
    # ^^^^^
    def visit_retry_node(node)
      bounds(node.location)
      on_kw("retry")
      on_retry
    end

    # return
    # ^^^^^^
    #
    # return 1
    # ^^^^^^^^
    def visit_return_node(node)
      bounds(node.keyword_loc)
      on_kw("return")

      if node.arguments.nil?
        bounds(node.location)
        on_return0
      else
        visit_jump_arguments(node) { |arguments| on_return(arguments) }
      end
    end

    # self
    # ^^^^
    def visit_self_node(node)
      bounds(node.location)
      on_var_ref(on_kw("self"))
    end

    # A shareable constant.
    def visit_shareable_constant_node(node)
      visit(node.write)
    end

    # class << self; end
    # ^^^^^^^^^^^^^^^^^^
    def visit_singleton_class_node(node)
      bounds(node.class_keyword_loc)
      on_kw("class")
      bounds(node.operator_loc)
      on_op("<<")

      expression = visit(node.expression)
      bodystmt = visit_body_node(node.body&.location || node.end_keyword_loc, node.body, terminator: true)

      bounds(node.end_keyword_loc)
      on_kw("end")

      bounds(node.location)
      on_sclass(expression, bodystmt)
    end

    # __ENCODING__
    # ^^^^^^^^^^^^
    def visit_source_encoding_node(node)
      bounds(node.location)
      on_var_ref(on_kw("__ENCODING__"))
    end

    # __FILE__
    # ^^^^^^^^
    def visit_source_file_node(node)
      bounds(node.location)
      on_var_ref(on_kw("__FILE__"))
    end

    # __LINE__
    # ^^^^^^^^
    def visit_source_line_node(node)
      bounds(node.location)
      on_var_ref(on_kw("__LINE__"))
    end

    # foo(*bar)
    #     ^^^^
    #
    # def foo((bar, *baz)); end
    #               ^^^^
    #
    # def foo(*); bar(*); end
    #                 ^
    def visit_splat_node(node)
      bounds(node.operator_loc)
      on_op("*")
      visit(node.expression)
    end

    # A list of statements.
    def visit_statements_node(node)
      bounds(node.location)
      visit_statements_node_body(node)
    end

    # Ripper emits one void_stmt for an empty list or a leading semicolon.
    # A newline after a class or module name can also produce a void_stmt.
    def visit_statements_node_body(node, class_name_loc = nil, terminator: false)
      return no_statements(terminator: terminator) if node.nil? || node.body.empty?

      stmts = on_stmts_new
      if leading_semicolon?(node, terminator) || (class_name_loc && class_name_loc.end_line < node.location.start_line)
        stmts = no_statements(terminator: terminator)
      end

      node.body.inject(stmts) do |list, stmt|
        statement = visit(stmt)
        first = @reductions.size
        list = on_stmts_add(list, statement)
        @reductions[first..].each { |reduction| settled(reduction) } if stmt.is_a?(Syntax::PreExecutionNode)
        list
      end
    end

    # The statements of `if`, `while`, `when` and the like. Without a `then` or
    # `do`, the first newline or semicolon belongs to what is before them.
    def visit_statements_after_header(node, keyword_loc)
      bounds(node.location)
      visit_statements_node_body(node, terminator: keyword_loc.nil?)
    end

    # Prism 2 has a flag for this, which Prism 1.8 does not: look for a semicolon
    # in the spaces, newlines and comments before the first statement.
    # The events for an empty list. The parser gives up looking for a statement at the next token, or with `terminator` at the one after a newline,
    # a semicolon, `then` or `do`.
    def no_statements(terminator: false)
      first = @reductions.size
      list = on_stmts_add(on_stmts_new, on_void_stmt)
      if terminator && !(@shift&.event == :kw && %w[then do].include?(@shift.text))
        (first...@reductions.size).each { |index| @reductions[index].ahead = :terminator }
      end
      list
    end

    # +terminator+ says that the first newline or semicolon does not count.
    def leading_semicolon?(node, terminator)
      offset = node.location.start_offset
      semicolon = false
      # Whether the terminator seen last, which is the first one in the source,
      # is a semicolon, and whether there was one between it and the statement.
      after_first = false

      while offset > 0
        case source.getbyte(offset - 1)
        when 0x3b # ;
          after_first = semicolon
          semicolon = true
          offset -= 1
        when 0x0a # newline
          # The location of an inline comment ends before its newline, that of
          # an embedded document after it.
          start = offset - 1
          start -= 1 if start > 0 && source.getbyte(start - 1) == 0x0d

          if start > 0 && source.getbyte(start - 1) == 0x5c # line continuation
            offset = start - 1
          elsif (comment = comment_ending_at(start) || comment_ending_at(offset))
            after_first = semicolon
            offset = comment.location.start_offset
          else
            after_first = semicolon
            offset = start
          end
        when 0x20, 0x09, 0x0b, 0x0c, 0x0d
          offset -= 1
        else
          break
        end
      end

      terminator ? after_first : semicolon
    end

    def comment_ending_at(offset)
      comment = @comments.bsearch { |item| item.location.end_offset >= offset }
      comment if comment && comment.location.end_offset == offset
    end

    # "foo"
    # ^^^^^
    def visit_string_node(node)
      with_string_bounds(node) do
        if node.content.empty? && !node.opening&.start_with?("<<~")
          content = on_string_content
          close_string(node)
          bounds(node.location)
          on_string_literal(content)
        elsif (opening = node.opening) == "?"
          bounds(node.location)
          on_CHAR("?#{node.content}")
        elsif opening.start_with?("<<~")
          heredoc = visit_heredoc_string_node(node)

          close_string(node)
          bounds(node.location)
          on_string_literal(heredoc)
        else
          raw = opening&.match?(/\A(?:'|%q|<<-?')/)
          content = add_tstring_content(on_string_content, node.content_loc, raw: raw, lines: opening&.start_with?("<<-")) { |parts, part| on_string_add(parts, part) }

          close_string(node)
          bounds(node.location)
          on_string_literal(content)
        end
      end
    end

    # Responsible for emitting the various string-like begin/end events
    def with_string_bounds(node)
      opening = node.opening
      is_heredoc = opening&.start_with?("<<")
      if is_heredoc
        bounds(node.opening_loc)
        on_heredoc_beg(node.opening)
      elsif opening&.start_with?(":", "%s")
        bounds(node.opening_loc)
        on_symbeg(node.opening)
      elsif opening&.start_with?("`", "%x")
        bounds(node.opening_loc)
        on_backtick(node.opening)
      elsif opening && !opening.start_with?("?")
        bounds(node.opening_loc)
        on_tstring_beg(opening)
      end

      result = yield
      result
    end

    # The end of a string, which comes before the event for the whole string
    def close_string(node)
      return unless node.closing_loc

      bounds(node.closing_loc)
      if node.opening&.start_with?("<<")
        # The end is read before the last line is added, except where indentation goes.
        settled(@reductions.last, true) if !node.opening.start_with?("<<~") && %i[string_add xstring_add].include?(@reductions.last.event)
        on_heredoc_end(node.closing)
      elsif node.closing.end_with?(":") && !node.opening&.include?(":")
        on_label_end(node.closing) if node.closing != ":"
      else
        on_tstring_end(node.closing)
      end
    end

    # The indentation that CRuby gives for a heredoc without any text
    NOTHING_TO_KEEP = 2 ** 31 - 1

    # Ripper gives back the escaped string content but strips out the common
    # leading whitespace. Prism gives back the unescaped string content and
    # a location for the escaped string content. Unfortunately these don't
    # work well together, so here we need to re-derive the common leading
    # whitespace.
    def heredoc_common_whitespace(parts)
      widths = parts.grep(Syntax::Location).filter_map do |text|
        next if (text.length == 0 && parts.one?) || text.start_column != 0 || (content = text.slice).match?(/\A\s*\n\z/)

        content[/\A[ \t]*/].each_char.inject(0) do |width, char|
          char == "\t" ? ((width / 8 + 1) * 8) : (width + 1)
        end
      end

      widths.min || NOTHING_TO_KEEP
    end

    # The parts of a <<~ heredoc: a location for each text, and the other nodes.
    # Prism leaves out a text of which nothing remains: the whitespace before a
    # `#{` at the start of a line, and a line with only a `\`.
    def heredoc_parts(heredoc)
      previous = nil

      # Without a `#{`, the heredoc is a StringNode or XStringNode.
      nodes = heredoc.respond_to?(:parts) ? heredoc.parts : [heredoc.content_loc]
      nodes.flat_map do |node|
        text = !node.is_a?(Syntax::Node) || node.is_a?(Syntax::StringNode)
        location = node.is_a?(Syntax::Node) ? node.location : node
        start = previous&.end_offset || source.byteslice(0, location.start_offset).b[/(?:^[ \t]*\\\r?\n)*[ \t]*\z/n].then { |text| location.start_offset - text.bytesize }
        previous = location

        missing = source.byteslice(start, location.start_offset - start).lines.map do |line|
          start += line.bytesize
          location.copy(start_offset: start - line.bytesize, length: line.bytesize)
        end
        missing << location.copy(length: 0) if missing.empty? && location.start_column == 0 && !text
        missing << (text ? location : node)
      end
    end

    # Visit a string that is expressed using a <<~ heredoc.
    def visit_heredoc_node(parts, base, raw, &)
      common_whitespace = heredoc_common_whitespace(parts)
      parts.reject! { |part| part.is_a?(Syntax::Location) && part.length == 0 }
      result = base

      if common_whitespace == 0
        # CRuby has one token for adjacent lines, except after a `\` at the end of one.
        parts.chunk_while { |a, b| a.is_a?(Syntax::Location) && b.is_a?(Syntax::Location) }.each do |chunk|
          first = chunk.first
          result =
            if first.is_a?(Syntax::Location)
              add_tstring_content(result, first, chunk.map(&:slice).join, raw: raw, lines: true, &)
            else
              yield result, visit(first)
            end
        end

        result
      else
        parts.each do |part|
          result = part.is_a?(Syntax::Location) ? add_tstring_content(result, part, raw: raw, &) : yield(result, visit(part))
        end

        on_heredoc_dedent(result, common_whitespace)
      end
    end

    # Visit a heredoc node that is representing a string.
    def visit_heredoc_string_node(node)
      bounds(node.location)
      visit_heredoc_node(heredoc_parts(node), on_string_content, node.opening.end_with?("'")) do |parts, part|
        on_string_add(parts, part)
      end
    end

    # Visit a heredoc node that is representing an xstring.
    def visit_heredoc_x_string_node(node)
      bounds(node.location)
      visit_heredoc_node(heredoc_parts(node), on_xstring_new, node.opening.end_with?("'")) do |parts, part|
        on_xstring_add(parts, part)
      end
    end

    # super(foo)
    # ^^^^^^^^^^
    def visit_super_node(node)
      bounds(node.keyword_loc)
      on_kw("super")

      if node.lparen_loc
        bounds(node.lparen_loc)
        on_lparen("(")
      end

      arguments, block_node = visit_call_node_arguments(node.arguments, node.block, trailing_comma?(node.arguments&.location || node.location, node.rparen_loc || node.location))

      if node.rparen_loc
        bounds(node.rparen_loc)
        on_rparen(")")
      end

      if !node.lparen_loc.nil?
        bounds(node.lparen_loc)
        arguments = on_arg_paren(arguments)
      end

      bounds(node.location)
      call = on_super(arguments)

      if block_node
        on_method_add_block(call, visit(block_node))
      else
        call
      end
    end

    # :foo
    # ^^^^
    def visit_symbol_node(node)
      with_string_bounds(node) do
        if (opening = node.opening)&.match?(/^%s|['"]:?$/)
          bounds(node.value_loc)
          content = on_string_content

          if !node.value.empty?
            raw = opening.match?(/\A(?:%s|:?')/)
            content = add_tstring_content(content, node.value_loc, raw: raw) { |parts, part| on_string_add(parts, part) }
          end

          close_string(node)
          bounds(node.location)
          on_dyna_symbol(content)
        elsif (closing = node.closing) == ":"
          bounds(node.location)
          on_label("#{node.value}:")
        elsif opening.nil? && node.closing_loc.nil?
          bounds(node.value_loc)
          on_symbol_literal(visit_token(node.value))
        else
          bounds(node.value_loc)
          on_symbol_literal(on_symbol(visit_token(node.value)))
        end
      end
    end

    # true
    # ^^^^
    def visit_true_node(node)
      bounds(node.location)
      on_var_ref(on_kw("true"))
    end

    # undef foo
    # ^^^^^^^^^
    def visit_undef_node(node)
      bounds(node.keyword_loc)
      on_kw("undef")

      names = visit_all(node.names)

      bounds(node.location)
      on_undef(names)
    end

    # unless foo; bar end
    # ^^^^^^^^^^^^^^^^^^^
    #
    # bar unless foo
    # ^^^^^^^^^^^^^^
    def visit_unless_node(node)
      if node.statements.nil? || (node.predicate.location.start_offset < node.statements.location.start_offset)
        bounds(node.keyword_loc)
        on_kw("unless")
        predicate = visit(node.predicate)
        if node.then_keyword_loc
          bounds(node.then_keyword_loc)
          on_kw("then")
        end
        statements =
          if node.statements.nil?
            bounds(node.location)
            no_statements(terminator: true)
          else
            visit_statements_after_header(node.statements, node.then_keyword_loc)
          end
        else_clause = visit(node.else_clause)

        if node.end_keyword_loc && !node.else_clause
          bounds(node.end_keyword_loc)
          on_kw("end")
        end

        bounds(node.location)
        on_unless(predicate, statements, else_clause)
      else
        statements = visit(node.statements.body.first)
        bounds(node.keyword_loc)
        on_kw("unless")
        predicate = visit(node.predicate)

        bounds(node.location)
        on_unless_mod(predicate, statements)
      end
    end

    # until foo; bar end
    # ^^^^^^^^^^^^^^^^^
    #
    # bar until foo
    # ^^^^^^^^^^^^^
    def visit_until_node(node)
      bounds(node.keyword_loc)
      on_kw("until")

      if node.statements.nil? || (node.predicate.location.start_offset < node.statements.location.start_offset)
        predicate = visit(node.predicate)
        if node.do_keyword_loc
          bounds(node.do_keyword_loc)
          on_kw("do")
        end
        statements =
          if node.statements.nil?
            bounds(node.location)
            no_statements(terminator: true)
          else
            visit_statements_after_header(node.statements, node.do_keyword_loc)
          end

        if node.closing_loc
          bounds(node.closing_loc)
          on_kw("end")
        end

        bounds(node.location)
        on_until(predicate, statements)
      else
        statements = visit(node.statements.body.first)
        predicate = visit(node.predicate)

        bounds(node.location)
        on_until_mod(predicate, statements)
      end
    end

    # case foo; when bar; end
    #           ^^^^^^^^^^^^^
    def visit_when_node(node)
      # This is a special case where we're not going to call on_when directly
      # because we don't have access to the subsequent. Instead, we'll return
      # the component parts and let the parent node handle it.
      bounds(node.keyword_loc)
      on_kw("when")

      conditions = visit_arguments(node.conditions)
      if node.then_keyword_loc
        bounds(node.then_keyword_loc)
        on_kw("then")
      end
      statements =
        if node.statements.nil?
          bounds(node.location)
          no_statements(terminator: true)
        else
          visit_statements_after_header(node.statements, node.then_keyword_loc)
        end

      [conditions, statements]
    end

    # while foo; bar end
    # ^^^^^^^^^^^^^^^^^^
    #
    # bar while foo
    # ^^^^^^^^^^^^^
    def visit_while_node(node)
      if node.statements.nil? || (node.predicate.location.start_offset < node.statements.location.start_offset)
        bounds(node.keyword_loc)
        on_kw("while")
        predicate = visit(node.predicate)
        if node.do_keyword_loc
          bounds(node.do_keyword_loc)
          on_kw("do")
        end
        statements =
          if node.statements.nil?
            bounds(node.location)
            no_statements(terminator: true)
          else
            visit_statements_after_header(node.statements, node.do_keyword_loc)
          end

        if node.closing_loc
          bounds(node.closing_loc)
          on_kw("end")
        end

        bounds(node.location)
        on_while(predicate, statements)
      else
        statements = visit(node.statements.body.first)
        bounds(node.keyword_loc)
        on_kw("while")
        predicate = visit(node.predicate)

        bounds(node.location)
        on_while_mod(predicate, statements)
      end
    end

    # `foo`
    # ^^^^^
    def visit_x_string_node(node)
      with_string_bounds(node) do
        if node.unescaped.empty? && !node.opening.start_with?("<<~")
          content = on_xstring_new
          close_string(node)
          bounds(node.location)
          on_xstring_literal(content)
        elsif node.opening.start_with?("<<~")
          heredoc = visit_heredoc_x_string_node(node)

          close_string(node)
          bounds(node.location)
          on_xstring_literal(heredoc)
        else
          raw = node.opening.match?(/\A<<-?'/)
          content = add_tstring_content(on_xstring_new, node.content_loc, raw: raw, lines: node.opening.start_with?("<<-")) { |parts, part| on_xstring_add(parts, part) }

          close_string(node)
          bounds(node.location)
          on_xstring_literal(content)
        end
      end
    end

    # yield
    # ^^^^^
    #
    # yield 1
    # ^^^^^^^
    def visit_yield_node(node)
      bounds(node.keyword_loc)
      on_kw("yield")

      if node.arguments.nil? && node.lparen_loc.nil?
        bounds(node.location)
        on_yield0
      else
        if node.lparen_loc
          bounds(node.lparen_loc)
          on_lparen("(")
        end

        arguments =
          if node.arguments.nil?
            bounds(node.location)
            on_args_new
          else
            visit(node.arguments)
          end

        unless node.lparen_loc.nil?
          bounds(node.rparen_loc)
          on_rparen(")")
          bounds(node.lparen_loc)
          arguments = on_paren(arguments)
        end

        bounds(node.location)
        on_yield(arguments)
      end
    end

    ##########################################################################
    # Helpers
    ##########################################################################

    # Returns true if there is a comma between the two locations.
    def trailing_comma?(left, right)
      source.byteslice(left.end_offset...right.start_offset).include?(",")
    end

    # Visit the string content of a particular node. This method is used to
    # split into the various token types.
    def visit_token(token, allow_keywords = true)
      if token == "."
        on_period(token)
      elsif token == "`"
        on_backtick(token)
      elsif allow_keywords && KEYWORDS.include?(token)
        on_kw(token)
      elsif token.start_with?("_")
        on_ident(token)
      elsif token.match?(/\A[[:upper:]][^?!=]*\z/)
        on_const(token)
      elsif token.start_with?("@@")
        on_cvar(token)
      elsif token.start_with?("@")
        on_ivar(token)
      elsif token.start_with?("$")
        on_gvar(token)
      elsif token.match?(/^[[:punct:]]/)
        on_op(token)
      else
        on_ident(token)
      end
    end

    # Visit either `.`, `&.`, or `::`.
    def visit_call_operator(token)
      token == "." ? on_period(token) : on_op(token)
    end

    # Visit a node that represents a number. We need to explicitly handle the
    # unary - operator.
    def visit_number_node(node)
      slice = node.slice
      location = node.location

      if slice[0] == "-"
        bounds(location.copy(length: 1))
        on_op("-")

        bounds(location.copy(start_offset: location.start_offset + 1))
        value = yield slice[1..-1]

        bounds(node.location)
        on_unary(:-@, value)
      else
        bounds(location)
        yield slice
      end
    end

    # Visit a node that represents a write value. This is used to handle the
    # special case of an implicit array that is generated without brackets.
    def visit_write_value(node)
      if node.is_a?(Syntax::ArrayNode) && node.opening_loc.nil?
        elements = node.elements
        length = elements.length

        bounds(elements.first.location)
        elements.each_with_index.inject((elements.first.is_a?(Syntax::SplatNode) && length == 1) ? on_mrhs_new : on_args_new) do |args, (element, index)|
          arg = visit(element)
          bounds(element.location)

          if index == length - 1
            if element.is_a?(Syntax::SplatNode)
              mrhs = index == 0 ? args : on_mrhs_new_from_args(args)
              on_mrhs_add_star(mrhs, arg)
            else
              on_mrhs_add(on_mrhs_new_from_args(args), arg)
            end
          else
            case element
            when Syntax::BlockArgumentNode
              on_args_add_block(args, arg)
            when Syntax::SplatNode
              on_args_add_star(args, arg)
            else
              on_args_add(args, arg)
            end
          end
        end
      elsif node.is_a?(Syntax::RescueModifierNode)
        visit_rescue_modifier_node(node, !command?(node.expression))
      else
        visit(node)
      end
    end
  end
  private_constant :Walker
end
