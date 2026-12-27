# frozen_string_literal: true
# :markup: markdown

# What everybody can use, and the handlers that a subclass can replace. Events calls them.
class Ripper
  # Parses the given Ruby program read from +src+.
  # +src+ must be a String or an IO or a object with a #gets method.
  def self.parse(src, filename = "(ripper)", lineno = 1)
    new(src, filename, lineno).parse
  end

  # Tokenizes the Ruby program and returns an array of an array,
  # which is formatted like
  # <code>[[lineno, column], type, token, state]</code>.
  # The +filename+ argument is mostly ignored.
  # By default, this method does not handle syntax errors in +src+,
  # use the +raise_errors+ keyword to raise a SyntaxError for an error in +src+.
  #
  #     require "ripper"
  #     require "pp"
  #
  #     pp Ripper.lex("def m(a) nil end")
  #     #=> [[[1,  0], :on_kw,     "def", FNAME    ],
  #          [[1,  3], :on_sp,     " ",   FNAME    ],
  #          [[1,  4], :on_ident,  "m",   ENDFN    ],
  #          [[1,  5], :on_lparen, "(",   BEG|LABEL],
  #          [[1,  6], :on_ident,  "a",   ARG      ],
  #          [[1,  7], :on_rparen, ")",   ENDFN    ],
  #          [[1,  8], :on_sp,     " ",   BEG      ],
  #          [[1,  9], :on_kw,     "nil", END      ],
  #          [[1, 12], :on_sp,     " ",   END      ],
  #          [[1, 13], :on_kw,     "end", END      ]]
  #
  def self.lex(src, filename = "-", lineno = 1, raise_errors: false)
    coerced = coerce_source(src)
    String.new(filename) if filename # raises a TypeError if it is not a String
    result = LexCompat.new(coerced, lineno).result

    if !result.errors.empty? && raise_errors
      raise SyntaxError, result.errors.first.message
    else
      result.value
    end
  end

  # Tokenizes the Ruby program and returns an array of strings.
  # The +filename+ and +lineno+ arguments are mostly ignored, since the
  # return value is just the tokenized input.
  # By default, this method does not handle syntax errors in +src+,
  # use the +raise_errors+ keyword to raise a SyntaxError for an error in +src+.
  #
  #   p Ripper.tokenize("def m(a) nil end")
  #      # => ["def", " ", "m", "(", "a", ")", " ", "nil", " ", "end"]
  #
  def self.tokenize(...)
    lex(...).map { |token| token[2] }
  end

  # Mirros the various lex_types that ripper supports
  def self.coerce_source(source) # :nodoc:
    if source.is_a?(IO)
      source.read
    elsif source.respond_to?(:gets)
      src = +""
      while line = source.gets
        src << line
      end
      src
    else
      String.new(source) # raises a TypeError if it is not a String
    end
  end

  private_class_method :coerce_source

  # This contains a table of all of the parser events and their
  # corresponding arity.
  PARSER_EVENT_TABLE = {
    BEGIN: 1,
    END: 1,
    alias: 2,
    alias_error: 2,
    aref: 2,
    aref_field: 2,
    arg_ambiguous: 1,
    arg_paren: 1,
    args_add: 2,
    args_add_block: 2,
    args_add_star: 2,
    args_forward: 0,
    args_new: 0,
    array: 1,
    aryptn: 4,
    assign: 2,
    assign_error: 2,
    assoc_new: 2,
    assoc_splat: 1,
    assoclist_from_args: 1,
    bare_assoc_hash: 1,
    begin: 1,
    binary: 3,
    block_var: 2,
    blockarg: 1,
    bodystmt: 4,
    brace_block: 2,
    break: 1,
    call: 3,
    case: 2,
    class: 3,
    class_name_error: 2,
    command: 2,
    command_call: 4,
    const_path_field: 2,
    const_path_ref: 2,
    const_ref: 1,
    def: 3,
    defined: 1,
    defs: 5,
    do_block: 2,
    dot2: 2,
    dot3: 2,
    dyna_symbol: 1,
    else: 1,
    elsif: 3,
    ensure: 1,
    excessed_comma: 0,
    fcall: 1,
    field: 3,
    fndptn: 4,
    for: 3,
    hash: 1,
    heredoc_dedent: 2,
    hshptn: 3,
    if: 3,
    if_mod: 2,
    ifop: 3,
    in: 3,
    kwrest_param: 1,
    lambda: 2,
    magic_comment: 2,
    massign: 2,
    method_add_arg: 2,
    method_add_block: 2,
    mlhs_add: 2,
    mlhs_add_post: 2,
    mlhs_add_star: 2,
    mlhs_new: 0,
    mlhs_paren: 1,
    module: 2,
    mrhs_add: 2,
    mrhs_add_star: 2,
    mrhs_new: 0,
    mrhs_new_from_args: 1,
    next: 1,
    nokw_param: 1,
    opassign: 3,
    operator_ambiguous: 2,
    param_error: 2,
    params: 7,
    paren: 1,
    parse_error: 1,
    program: 1,
    qsymbols_add: 2,
    qsymbols_new: 0,
    qwords_add: 2,
    qwords_new: 0,
    redo: 0,
    regexp_add: 2,
    regexp_literal: 2,
    regexp_new: 0,
    rescue: 4,
    rescue_mod: 2,
    rest_param: 1,
    retry: 0,
    return: 1,
    return0: 0,
    sclass: 2,
    stmts_add: 2,
    stmts_new: 0,
    string_add: 2,
    string_concat: 2,
    string_content: 0,
    string_dvar: 1,
    string_embexpr: 1,
    string_literal: 1,
    super: 1,
    symbol: 1,
    symbol_literal: 1,
    symbols_add: 2,
    symbols_new: 0,
    top_const_field: 1,
    top_const_ref: 1,
    unary: 2,
    undef: 1,
    unless: 3,
    unless_mod: 2,
    until: 2,
    until_mod: 2,
    var_alias: 2,
    var_field: 1,
    var_ref: 1,
    vcall: 1,
    void_stmt: 0,
    when: 3,
    while: 2,
    while_mod: 2,
    word_add: 2,
    word_new: 0,
    words_add: 2,
    words_new: 0,
    xstring_add: 2,
    xstring_literal: 1,
    xstring_new: 0,
    yield: 1,
    yield0: 0,
    zsuper: 0
  }

  # This contains a table of all of the scanner events and their
  # corresponding arity.
  SCANNER_EVENT_TABLE = {
    CHAR: 1,
    __end__: 1,
    backref: 1,
    backtick: 1,
    comma: 1,
    comment: 1,
    const: 1,
    cvar: 1,
    embdoc: 1,
    embdoc_beg: 1,
    embdoc_end: 1,
    embexpr_beg: 1,
    embexpr_end: 1,
    embvar: 1,
    float: 1,
    gvar: 1,
    heredoc_beg: 1,
    heredoc_end: 1,
    ident: 1,
    ignored_nl: 1,
    imaginary: 1,
    int: 1,
    ivar: 1,
    kw: 1,
    label: 1,
    label_end: 1,
    lbrace: 1,
    lbracket: 1,
    lparen: 1,
    nl: 1,
    op: 1,
    period: 1,
    qsymbols_beg: 1,
    qwords_beg: 1,
    rational: 1,
    rbrace: 1,
    rbracket: 1,
    regexp_beg: 1,
    regexp_end: 1,
    rparen: 1,
    semicolon: 1,
    sp: 1,
    symbeg: 1,
    symbols_beg: 1,
    tlambda: 1,
    tlambeg: 1,
    tstring_beg: 1,
    tstring_content: 1,
    tstring_end: 1,
    words_beg: 1,
    words_sep: 1,
    ignored_sp: 1
  }

  # This array contains name of parser events.
  PARSER_EVENTS = PARSER_EVENT_TABLE.keys

  # This array contains name of scanner events.
  SCANNER_EVENTS = SCANNER_EVENT_TABLE.keys

  # This array contains name of all ripper events.
  EVENTS = PARSER_EVENTS + SCANNER_EVENTS

  # A list of all of the Ruby keywords.
  KEYWORDS = [
    "alias",
    "and",
    "begin",
    "BEGIN",
    "break",
    "case",
    "class",
    "def",
    "defined?",
    "do",
    "else",
    "elsif",
    "end",
    "END",
    "ensure",
    "false",
    "for",
    "if",
    "in",
    "module",
    "next",
    "nil",
    "not",
    "or",
    "redo",
    "rescue",
    "retry",
    "return",
    "self",
    "super",
    "then",
    "true",
    "undef",
    "unless",
    "until",
    "when",
    "while",
    "yield",
    "__ENCODING__",
    "__FILE__",
    "__LINE__"
  ].to_set

  # A list of all of the Ruby binary operators.
  BINARY_OPERATORS = [
    :!=,
    :!~,
    :=~,
    :==,
    :===,
    :<=>,
    :>,
    :>=,
    :<,
    :<=,
    :&,
    :|,
    :^,
    :>>,
    :<<,
    :-,
    :+,
    :%,
    :/,
    :*,
    :**
  ].to_set

  private_constant :KEYWORDS, :BINARY_OPERATORS

  # Parses +src+ and create S-exp tree.
  # Returns more readable tree rather than Ripper.sexp_raw.
  # This method is mainly for developer use.
  # The +filename+ argument is mostly ignored.
  # By default, this method does not handle syntax errors in +src+,
  # returning +nil+ in such cases. Use the +raise_errors+ keyword
  # to raise a SyntaxError for an error in +src+.
  #
  #     require "ripper"
  #     require "pp"
  #
  #     pp Ripper.sexp("def m(a) nil end")
  #       #=> [:program,
  #            [[:def,
  #             [:@ident, "m", [1, 4]],
  #             [:paren, [:params, [[:@ident, "a", [1, 6]]], nil, nil, nil, nil, nil, nil]],
  #             [:bodystmt, [[:var_ref, [:@kw, "nil", [1, 9]]]], nil, nil, nil]]]]
  #
  def self.sexp(src, filename = "-", lineno = 1, raise_errors: false)
    builder = SexpBuilderPP.new(src, filename, lineno)
    sexp = builder.parse
    if builder.error?
      if raise_errors
        raise SyntaxError, builder.error
      end
    else
      sexp
    end
  end

  # Parses +src+ and create S-exp tree.
  # This method is mainly for developer use.
  # The +filename+ argument is mostly ignored.
  # By default, this method does not handle syntax errors in +src+,
  # returning +nil+ in such cases. Use the +raise_errors+ keyword
  # to raise a SyntaxError for an error in +src+.
  #
  #     require "ripper"
  #     require "pp"
  #
  #     pp Ripper.sexp_raw("def m(a) nil end")
  #       #=> [:program,
  #            [:stmts_add,
  #             [:stmts_new],
  #             [:def,
  #              [:@ident, "m", [1, 4]],
  #              [:paren, [:params, [[:@ident, "a", [1, 6]]], nil, nil, nil]],
  #              [:bodystmt,
  #               [:stmts_add, [:stmts_new], [:var_ref, [:@kw, "nil", [1, 9]]]],
  #               nil,
  #               nil,
  #               nil]]]]
  #
  def self.sexp_raw(src, filename = "-", lineno = 1, raise_errors: false)
    builder = SexpBuilder.new(src, filename, lineno)
    sexp = builder.parse
    if builder.error?
      if raise_errors
        raise SyntaxError, builder.error
      end
    else
      sexp
    end
  end

  # The version of CRuby's extension.
  Version = "0.1.0"

  # Provides optimized access to line and column information.
  # Ripper bounds are mostly accessed in a linear fashion, so
  # we can try a linear scan first and fall back to binary search.
  class LineAndColumnCache # :nodoc:
    # How many should it look ahead/behind before falling back to binary searching.
    WINDOW = 8
    private_constant :WINDOW

    def initialize(source)
      @source = source
      @offsets = source.offsets
      @hint = 0
    end

    def line_and_column(byte_offset)
      @hint = new_hint(byte_offset) || (@source.line(byte_offset) - @source.start_line)
      return [@hint + @source.start_line, byte_offset - @offsets[@hint]]
    end

    private

    def new_hint(byte_offset)
      if @offsets[@hint] <= byte_offset
        # Same line?
        if (@hint + 1 >= @offsets.size || @offsets[@hint + 1] > byte_offset)
          return @hint
        end

        # Scan forwards
        limit = [@hint + WINDOW + 1, @offsets.size].min
        idx = @hint + 1
        while idx < limit
          if @offsets[idx] > byte_offset
            return idx - 1
          end
          if @offsets[idx] == byte_offset
            return idx
          end
          idx += 1
        end
      else
        # Scan backwards
        limit = @hint > WINDOW ? @hint - WINDOW : 0
        idx = @hint
        while idx >= limit + 1
          if @offsets[idx - 1] <= byte_offset
            return idx - 1
          end
          idx -= 1
        end
      end

      nil
    end
  end

  # :stopdoc:
  # This is not part of the public API but used by some gems.

  # Ripper-internal bitflags.
  LEX_STATE_NAMES = %i[
    BEG END ENDARG ENDFN ARG CMDARG MID FNAME DOT CLASS LABEL LABELED FITEM
  ].map.with_index.to_h { |name, i| [2 ** i, name] }.freeze
  private_constant :LEX_STATE_NAMES

  LEX_STATE_NAMES.each do |value, key|
    const_set("EXPR_#{key}", value)
  end
  EXPR_NONE = 0
  EXPR_VALUE = EXPR_BEG
  EXPR_BEG_ANY = EXPR_BEG | EXPR_MID | EXPR_CLASS
  EXPR_ARG_ANY = EXPR_ARG | EXPR_CMDARG
  EXPR_END_ANY = EXPR_END | EXPR_ENDARG | EXPR_ENDFN

  def self.lex_state_name(state)
    LEX_STATE_NAMES.filter_map { |flag, name| name if state & flag != 0  }.join("|")
  end

  # :startdoc:

  # A subclass can have any method and any variable except @__events.

  # Create a new Ripper object with the given source.
  def initialize(source, filename = "(ripper)", lineno = 1)
    @__events = Events.new(self, Ripper.__send__(:coerce_source, source), filename.nil? ? "(ripper)" : String.new(filename), lineno)
  end

  # Parse the source and return the result.
  def parse = __events.run

  # The filename of the source being parsed.
  def filename = __events.filename

  # The current line number of the parser, or nil if it is not parsing.
  def lineno = __events.lineno

  # The current column in bytes of the parser, or nil if it is not parsing.
  def column = __events.column

  # The state of the lexer after the current token, or nil if it is not parsing.
  def state = __events.state

  # The current token, or nil if it is not parsing.
  def token = __events.token

  # CRuby can print what its parser does. Here the setting changes nothing.
  def yydebug = !!__events.yydebug
  def yydebug=(on)
    __events.yydebug = on
  end

  # Where CRuby prints it
  def debug_output = __events.debug_output
  def debug_output=(io)
    __events.debug_output = io
  end

  # True if the parser encountered an error during parsing.
  def error? = __events.error?

  # Return encoding of the source.
  def encoding = __events.encoding

  # Return true if parsed source ended by `__END__`.
  def end_seen? = __events.end_seen?

  private def __events = @__events || raise(ArgumentError, "method called for uninitialized object")

  ##########################################################################
  # Ripper interface
  ##########################################################################

  # :stopdoc:
  def _dispatch_0; end
  def _dispatch_1(arg); arg end
  def _dispatch_2(arg, _); arg end
  def _dispatch_3(arg, _, _); arg end
  def _dispatch_4(arg, _, _, _); arg end
  def _dispatch_5(arg, _, _, _, _); arg end
  def _dispatch_7(arg, _, _, _, _, _, _); arg end
  # :startdoc:

  #
  # Parser Events
  #

  PARSER_EVENT_TABLE.each do |id, arity|
    alias_method "on_#{id}", "_dispatch_#{arity}"
  end

  # This method is called when weak warning is produced by the parser.
  # +fmt+ and +args+ is printf style.
  def warn(fmt, *args)
  end

  # This method is called when strong warning is produced by the parser.
  # +fmt+ and +args+ is printf style.
  def warning(fmt, *args)
  end

  # This method is called when the parser found syntax error.
  def compile_error(msg)
  end

  #
  # Scanner Events
  #

  SCANNER_EVENTS.each do |id|
    alias_method "on_#{id}", :_dispatch_1
  end

  # This method is provided by the Ripper C extension. It is called when a
  # string needs to be dedented because of a tilde heredoc. It is expected
  # that it will modify the string in place and return the number of bytes
  # that were removed.
  def dedent_string(string, width)
    whitespace = 0
    cursor = 0

    while cursor < string.length && string[cursor].match?(/[ \t]/) && whitespace < width
      if string[cursor] == "\t"
        whitespace = ((whitespace / 8 + 1) * 8)
        break if whitespace > width
      else
        whitespace += 1
      end

      cursor += 1
    end

    string.replace(string[cursor..])
    cursor
  end

  private(*EVENTS.map { |event| :"on_#{event}" })
  private(*instance_methods(false).grep(/\A_dispatch_/))
  private_constant :LineAndColumnCache
  private :warn, :warning, :compile_error, :dedent_string

  def self.dedent_string(string, width) = allocate.__send__(:dedent_string, string, width)
end
