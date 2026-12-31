using System.Text.RegularExpressions;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Types in gems that are known to be wrong. A gem that does not do its work because of them either gets the right ones for these methods, while everything else in it is
/// checked, or if they are too many, its methods do not check any, whatever the options say. All other gems are checked.
/// </summary>
static partial class WrongTypes
{
    static readonly string[] gems =
    [
        // Seen in 2.3.0: for a program with a syntax error, any node can have an ErrorRecoveryNode below it, which the types of the nodes leave out, so rubocop
        // does not get the errors. And irb gives a visitor's method a node of another class, which works, but does not fit its type.
        "prism",
    ];

    /// <param name="Wrong">Everything behind the #, with one space for each line break. If a version of the gem has another one, that counts.</param>
    readonly record struct Correction(string Gem, string Method, string Wrong, string Right);

    static readonly Correction[] corrections =
    [
        // All versions from 2.7.3, the first with types that Boule reads, to 2.8.4. The right ones are those of https://github.com/fxn/zeitwerk/pull/347, which comes after 2.8.4. Rails needs `actual_roots` to start.
        new("zeitwerk", "actual_roots", ": () -> Array[String]", ": () -> Hash[String, Module]"),
        new("zeitwerk", "require", ": (String) -> bool", ": (String | Pathname) -> bool"),
        new("zeitwerk", "registered?", ": (String) -> Zeitwerk::Loader?", ": (String | Pathname) -> Zeitwerk::Loader?"),
        new("zeitwerk", "run_on_unload_callbacks", ": (String, top, String) -> void", ": (Zeitwerk::Cref, top, String) -> void"),
        new("zeitwerk", "expand_paths", ": (String | Pathname | Array[String | Pathname]) -> Array[String]", ": (Array[String | Pathname | Array[String | Pathname]]) -> Array[String]"),
        new("zeitwerk", "expand_glob_patterns", ": (Array[String]) -> Array[String]", ": (Array[String] | Set[String]) -> Array[String]"),
        new("zeitwerk", "relevant_dir_entries", ": (String) -> [[String, String, Symbol]]", ": (String) -> Array[[String, String, Symbol]]"),
        new("zeitwerk", "camelize", ": (String, String) -> String", ": (String, String?) -> String"), // tests of a program call it without a file
        // What is no RBS at all
        new("zeitwerk", "on_load", ": (String) { (top, String) -> void } -> void { (String, top, String) -> void } -> void", "@rbs (String) { (top, String) -> void } -> void | () { (String, top, String) -> void } -> void"),
        new("zeitwerk", "on_unload", ": (String) { (top, String) -> void } -> void { (String, top, String) -> void } -> void", "@rbs (String) { (top, String) -> void } -> void | () { (String, top, String) -> void } -> void"),
        new("zeitwerk", "get_or_set", ": (Zeitwerk::Cref, { () -> Value }) -> Value", ": (Zeitwerk::Cref) { () -> untyped } -> untyped"),
        new("zeitwerk", "tag=", ": (to_s() -> String) -> void", ": (_ToS) -> void"),
        new("zeitwerk", "dirs", ": (?namespaces: boolish, ?ignored: boolish) -> Array[String] | Hash[String, Module]", ": (?namespaces: boolish, ?ignored: boolish) -> (Array[String] | Hash[String, Module])"),
        new("zeitwerk", "each", ": ({ (Zeitwerk::Loader) -> void }) -> void", ": () { (Zeitwerk::Loader) -> void } -> void"),

        // 2.6.17. A context is often a Hash, or nil if a program calls a type itself.
        new("graphql", "run_all", ": (singleton(GraphQL::Schema) schema, Array[untyped] query_options, ?context: Hash[Symbol, untyped], ?max_complexity: Integer?) -> Array[GraphQL::Query::Result]", ": (singleton(GraphQL::Schema) schema, Array[untyped] query_options, ?context: Hash[Symbol, untyped] | GraphQL::Query::Context, ?max_complexity: Integer?) -> Array[GraphQL::Query::Result]"),
        new("graphql", "visible?", ": (GraphQL::Query::Context context) -> bool", ": (GraphQL::Query::Context | Hash[Symbol, untyped] context) -> bool"),
        new("graphql", "authorizes?", ": (GraphQL::Query::Context context) -> bool", ": (GraphQL::Query::Context | Hash[Symbol, untyped] context) -> bool"),
        new("graphql", "authorizes?", ": (GraphQL::Query::Context _ctx) -> bool", ": (GraphQL::Query::Context | Hash[Symbol, untyped] _ctx) -> bool"),
        new("graphql", "visible?", ": (untyped _member, GraphQL::Query::Context _context) -> bool", ": (untyped _member, GraphQL::Query::Context | Hash[Symbol, untyped] _context) -> bool"),
        new("graphql", "static_include?", ": (Hash[Symbol, untyped] args, GraphQL::Query::Context ctx) -> bool", ": (Hash[Symbol, untyped] | GraphQL::Execution::Interpreter::Arguments args, GraphQL::Query::Context ctx) -> bool"),
        new("graphql", "resolve", ": (untyped object, Hash[Symbol, untyped] arguments, GraphQL::Query::Context context) { () -> untyped } -> nil", ": (untyped object, Hash[Symbol, untyped] | GraphQL::Execution::Interpreter::Arguments arguments, GraphQL::Query::Context context) { () -> untyped } -> nil"),
        new("graphql", "register_rescue_from", ": (singleton(Exception) error_class, Hash[singleton(Exception), handler_entry] error_handlers, Proc error_handler) -> void", ": (singleton(Exception) error_class, Hash[singleton(Exception), handler_entry] error_handlers, Proc? error_handler) -> void"),
        new("graphql", "initialize", ": (in: Array[untyped] | Proc, ?message: String | Proc, **untyped default_options) -> void", ": (in: Array[untyped] | Range[untyped] | Proc, ?message: String | Proc, **untyped default_options) -> void"),
        new("graphql", "parse", ": (String, ?trace: GraphQL::Tracing::Trace, ?filename: String?, ?max_tokens: Integer?) -> GraphQL::Language::Nodes::Document", ": (String?, ?trace: GraphQL::Tracing::Trace, ?filename: String?, ?max_tokens: Integer?) -> GraphQL::Language::Nodes::Document"), // nil gives a ParseError
        // Tests of a program call these themselves, without a context.
        new("graphql", "coerce_input", ": (untyped str_value, GraphQL::Query::Context _ctx) -> ::Time?", ": (untyped str_value, GraphQL::Query::Context? _ctx) -> ::Time?"),
        new("graphql", "coerce_input", ": (untyped val, GraphQL::Query::Context ctx) -> untyped", ": (untyped val, GraphQL::Query::Context? ctx) -> untyped"),
        new("graphql", "coerce_input", ": (untyped value, GraphQL::Query::Context _context) -> untyped", ": (untyped value, GraphQL::Query::Context? _context) -> untyped"),
        new("graphql", "coerce_input", ": (untyped value, GraphQL::Query::Context _ctx) -> (::Numeric | false | nil)", ": (untyped value, GraphQL::Query::Context? _ctx) -> (::Numeric | false | nil)"),
        new("graphql", "coerce_input", ": (untyped value, GraphQL::Query::Context _ctx) -> ::String?", ": (untyped value, GraphQL::Query::Context? _ctx) -> ::String?"),
        new("graphql", "coerce_input", ": (untyped value, GraphQL::Query::Context _ctx) -> bool?", ": (untyped value, GraphQL::Query::Context? _ctx) -> bool?"),
        new("graphql", "coerce_input", ": (untyped value, GraphQL::Query::Context ctx) -> untyped", ": (untyped value, GraphQL::Query::Context? ctx) -> untyped"),
        new("graphql", "coerce_result", ": (untyped val, GraphQL::Query::Context ctx) -> untyped", ": (untyped val, GraphQL::Query::Context? ctx) -> untyped"),
        new("graphql", "coerce_result", ": (untyped value, GraphQL::Query::Context _context) -> untyped", ": (untyped value, GraphQL::Query::Context? _context) -> untyped"),
        new("graphql", "coerce_result", ": (untyped value, GraphQL::Query::Context _ctx) -> ::String", ": (untyped value, GraphQL::Query::Context? _ctx) -> ::String"),
        new("graphql", "coerce_result", ": (untyped value, GraphQL::Query::Context _ctx) -> bool", ": (untyped value, GraphQL::Query::Context? _ctx) -> bool"),
        new("graphql", "coerce_result", ": (untyped value, GraphQL::Query::Context ctx) -> untyped", ": (untyped value, GraphQL::Query::Context? ctx) -> untyped"),
        // `String` is GraphQL::Types::String in that place.
        new("graphql", "get_relay_nodes", ": (GraphQL::Query::Context context, ids: Array[String]) -> untyped", ": (GraphQL::Query::Context context, ids: Array[::String]) -> untyped"),
        new("graphql", "get_relay_nodes", ": (ids: Array[String]) -> untyped", ": (ids: Array[::String]) -> untyped"),
        new("graphql", "get_relay_node", ": (GraphQL::Query::Context context, id: String) -> untyped", ": (GraphQL::Query::Context context, id: ::String) -> untyped"),
        new("graphql", "get_relay_node", ": (id: String) -> untyped", ": (id: ::String) -> untyped"),
        new("graphql", "default_global_id", ": -> String", ": -> ::String"),
        new("graphql", "default_global_id", ": (untyped object, GraphQL::Query::Context context) -> String", ": (untyped object, GraphQL::Query::Context context) -> ::String"),

        // 2.17.0. Middleware only has to have a method `call`, and need not include Faraday::App, as VCR's does not. An encoder needs `encode` and `decode`.
        new("faraday", "build", ": (?untyped app) -> (App & Object)", ": (?untyped app) -> untyped"),
        new("faraday", "app", ": -> (App & Object)", ": -> untyped"),
        new("faraday", "to_app", ": -> (App & Object)", ": -> untyped"),
        new("faraday", "params_encoder", ": -> (ParamsEncoder & Object)?", ": -> untyped"),
        new("faraday", "default_params_encoder", ": -> (ParamsEncoder & Object)", ": -> untyped"),
        new("faraday", "request=", ": (RequestOptions value) -> void", ": (untyped value) -> void"),

        // 2.16.0. A file that is not encrypted has nil, and a PDF can have true and false, which the types of its objects forget.
        new("pdf-reader", "parse_token", ": () -> ( PDF::Reader::Reference | PDF::Reader::Token | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": () -> ( PDF::Reader::Reference | PDF::Reader::Token | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "build", ": (Hash[Symbol, untyped], Array[untyped] | nil, String | nil) -> ( NullSecurityHandler | AesV2SecurityHandler | Rc4SecurityHandler | AesV3SecurityHandler | UnimplementedSecurityHandler )", ": (Hash[Symbol, untyped] | nil, Array[untyped] | nil, String | nil) -> ( NullSecurityHandler | AesV2SecurityHandler | Rc4SecurityHandler | AesV3SecurityHandler | UnimplementedSecurityHandler )"),
        new("pdf-reader", "<=>", ": (PDF::Reader::Point) -> Numeric", ": (PDF::Reader::TextRun) -> Numeric"),
        new("pdf-reader", "fetch_object", ": (PDF::Reader::Reference) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (PDF::Reader::Reference) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "fetch_object_stream", ": (PDF::Reader::Reference) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (PDF::Reader::Reference) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "deref_internal!", ": (untyped, Hash[Integer, untyped]) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (untyped, Hash[Integer, untyped]) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "decrypt", ": (PDF::Reader::Reference, untyped) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (PDF::Reader::Reference, untyped) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "object", ": (Integer, Integer) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (Integer, Integer) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "initialize", ": ( PDF::Reader::Buffer, ?operators: Hash[String | PDF::Reader::Token, Symbol], ?objects: PDF::Reader::ObjectHash?, ?relaxed_dictionaries: T::Boolean ) -> void", ": ( PDF::Reader::Buffer, ?operators: Hash[String | PDF::Reader::Token, Symbol], ?objects: PDF::Reader::ObjectHash?, ?relaxed_dictionaries: bool ) -> void"),
        new("pdf-reader", "initialize", ": (Hash[Symbol, untyped] | Symbol | nil) -> void", ": (Hash[Symbol, untyped] | Symbol | PDF::Reader::Stream | nil) -> void"),
        new("pdf-reader", "get_unpack", ": (Symbol) -> String", ": (Symbol?) -> String"),
        new("pdf-reader", "[]", ": ((Integer | PDF::Reader::Reference)) -> untyped", ": (untyped) -> untyped"),
        new("pdf-reader", "origin", ": () -> Array[Numeric]", ": () -> PDF::Reader::Point"),
        new("pdf-reader", "initialize", ": ((StringIO | Tempfile | IO), ?Hash[Symbol, untyped]) -> void", ": (untyped, ?Hash[Symbol, untyped]) -> void"),
        new("pdf-reader", "initialize", ": (IO | Tempfile | StringIO) -> void", ": (untyped) -> void"),
        new("pdf-reader", "get_mapping_file", ": (Symbol) -> String?", ": (Symbol?) -> String?"),
        new("pdf-reader", "calc_junk_offset", ": (IO | Tempfile | StringIO) -> Integer?", ": (untyped) -> Integer?"),
        new("pdf-reader", "decode", ": (Integer) -> Array[Integer]", ": (Integer?) -> Array[Integer]"),
        new("pdf-reader", "[]", ": (Integer) -> ( PDF::Reader::Reference | PDF::Reader::Token | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (Integer) -> ( PDF::Reader::Reference | PDF::Reader::Token | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        // 2.18.0
        new("pdf-reader", "fetch_object", ": (PDF::Reader::Reference, ?allow_stream: bool, ?allow_object_stream: bool) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (PDF::Reader::Reference, ?allow_stream: bool, ?allow_object_stream: bool) -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "object", ": (Integer, Integer, ?allow_stream: bool) ?{ (Hash[Symbol, untyped]) -> untyped } -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | nil )", ": (Integer, Integer, ?allow_stream: bool) ?{ (Hash[Symbol, untyped]) -> untyped } -> ( PDF::Reader::Reference | PDF::Reader::Token | PDF::Reader::Stream | Numeric | String | Symbol | Array[untyped] | Hash[untyped, untyped] | bool | nil )"),
        new("pdf-reader", "initialize", ": ( PDF::Reader::Buffer, ?operators: Hash[String | PDF::Reader::Token, Symbol], ?relaxed_dictionaries: T::Boolean, ?max_stream_bytes: Integer ) -> void", ": ( PDF::Reader::Buffer, ?operators: Hash[String | PDF::Reader::Token, Symbol], ?relaxed_dictionaries: bool, ?max_stream_bytes: Integer ) -> void"),
        new("pdf-reader", "initialize", ": (Hash[Symbol, untyped] | Symbol | nil, ?PDF::Reader::GlyphHash?) -> void", ": (Hash[Symbol, untyped] | Symbol | PDF::Reader::Stream | nil, ?PDF::Reader::GlyphHash?) -> void"),
        new("pdf-reader", "initialize", ": (IO | Tempfile | StringIO, ?Integer) -> void", ": (untyped, ?Integer) -> void"),

        // The main branch of Rails, the later 8.2, for every model.
        new("activemodel", "initialize", ": (Hash[String, untyped], AttributeSet, untyped) -> void", ": (Hash[String, untyped], AttributeSet | ActiveModel::ReadOnlyAttributeSet, untyped) -> void"),
        new("activerecord", "initialize", ": (?Hash[untyped, untyped]?) ?{ (self) -> void } -> void", ": (?untyped) ?{ (self) -> void } -> void"), // ActionController::Parameters
    ];

    /// <summary>Classes that many methods of a gem name, although other objects are as good for them</summary>
    static readonly (string Gem, string Type)[] tooNarrow =
    [
        ("faraday", "URI::Generic"), // `Faraday::Utils.default_uri_parser=` lets a program choose its own class of URIs, such as Addressable::URI
        ("activemodel", "(ActiveModel::)?Type::Value"), // the main branch of Rails: types that wrap another one (DelegateClass) are no Type::Value, as for `normalizes`
        ("activerecord", "ActiveModel::Type::Value"),
        ("herb", "Location"), // 0.11.3, which renders the templates of the main branch of Rails: a node can have none
    ];

    static readonly HashSet<string> corrected = [.. corrections.Select(c => c.Gem), .. tooNarrow.Select(t => t.Gem)];

    /// <summary>What replaces an annotation of a method in this gem, null if nothing in the gem has to be replaced.</summary>
    public static Func<string, string, string> CorrectionsFor(string gem) =>
        !corrected.Contains(gem) ? null : (method, text) => Correct(gem, method, text);

    static string Correct(string gem, string method, string text)
    {
        if (gem == "zeitwerk")
            text = Raised().Replace(text, "");
        foreach (var (_, type) in tooNarrow.Where(t => t.Gem == gem))
            text = Regex.Replace(text, $@"(?<![\w:]){type}(?![\w:])", "untyped");
        var line = Space().Replace(text, " ").TrimEnd();
        return corrections.FirstOrDefault(c => c.Gem == gem && c.Method == method && c.Wrong == line).Right ?? text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    /// <summary>zeitwerk writes behind a type what the method raises, as in <c>() -> void ! NameError</c>. RBS has nothing like that.</summary>
    [GeneratedRegex(@" ! [A-Z][\w:]*( ?[|,] [A-Z][\w:]*)*(?=\s*$|\n)")]
    private static partial Regex Raised();

    /// <summary>The same for the gem that a file is in.</summary>
    public static Func<string, string, string> CorrectionsIn(string file) =>
        corrected.Any(c => file.Contains(c, StringComparison.Ordinal)) && GemDirectories.NameOf(file) is { } gem ? CorrectionsFor(gem) : null;

    public static bool AreIn(string gem) => gems.Contains(gem);

    public static bool AreInGemOf(string file)
    {
        foreach (var gem in gems)
            if (file.Contains(gem, StringComparison.Ordinal) && GemDirectories.NameOf(file) == gem)
                return true;
        return false;
    }
}
