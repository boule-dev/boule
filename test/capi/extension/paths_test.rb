# Uses paths_test.c. The output has to be the same in CRuby and Boule: see run.py, which gives the directory of the extension.
require "#{ARGV[0]}/paths_test"
T = PathsTest

def t(name = nil)
  puts "#{name.inspect} #{yield.inspect}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message}"
end
def all(s) = [s, s.bytes, s.encoding, s.frozen?, s.class]

class Path
  def initialize(path) = @path = path
  def to_path = @path
end
class Text
  def initialize(text) = @text = text
  def to_str = @text
end
class Both < Path
  def to_str = "to_str"
end
class Hidden
  private def to_path = "hidden"
end
class Missing
  def respond_to_missing?(name, all) = name == :to_path
  def method_missing(name, *) = name == :to_path ? "missing" : super
end
class Fails
  def to_path = raise("no path")
end
class OwnString < String
  def to_path = "never called"
end

paths = {
  string: "a/b", empty: "", frozen: "a".freeze, own: OwnString.new("own"), path: Path.new("p"), text: Text.new("t"), both: Both.new("to_path"),
  path_to_text: Path.new(Text.new("t")), path_to_path: Path.new(Path.new("p")), path_nil: Path.new(nil), path_number: Path.new(1), text_number: Text.new(1),
  hidden: Hidden.new, missing: Missing.new, fails: Fails.new, nil: nil, number: 1, float: 1.5, symbol: :a, array: ["a"], true: true, object: Object,
  zero: "a\0b", zero_at_end: "a\0", zero_in_path: Path.new("\0"), utf16: "a".encode("UTF-16LE"), utf32: Path.new("é".encode("UTF-32BE")), utf16_empty: "".encode("UTF-16BE"),
  accent: "é", binary: "\xE9".b, ascii: "a".dup.force_encoding("US-ASCII"), latin: "\xE9".dup.force_encoding("ISO-8859-1"), broken: "\xE9", sjis: "\u3042".encode("Shift_JIS"),
}
look = -> { paths.each { |name, v| t(name) { all(T.path(v)) } } }
look.()
paths.each { |name, v| t(name) { T.old_path(v) } }
t { T.path(File.new(__FILE__)) == __FILE__ }
t { T.path(Dir.new(ARGV[0])) == ARGV[0] }
t { T.text(Path.new("text")) }
t { a = +"a"; b = T.path(a); a << "b"; [a, b, a.frozen?, b.equal?(a)] }
t { [T.same("a".freeze), T.same(+"a")] }
t { T.encodings }
t { T.strings.map { |s| all(s) } }
t { ["a", "é", "\xE9".b].map { |s| T.os_path(s).equal?(s) } }

# only then are paths converted
$VERBOSE = nil
Encoding.default_internal = "UTF-8"
look.()
["é".encode("UTF-16LE"), "é".encode("ISO-8859-1"), "é"].each { |s| t { [File.join("a", s), File.join("a", s).encoding] }; t { File.basename("b.é", s) } }
Encoding.default_external = "ISO-8859-1"
look.()
t { T.encodings[0] == Encoding.find("filesystem") }
t { T.strings.map { |s| all(s) } }
Encoding.default_external = "UTF-8"
Encoding.default_internal = nil

# names that the system gives, as ASCII whatever their encoding is
def names(name)
  puts "#{name.inspect} #{yield.inspect.b.dump}"
rescue Exception => e
  puts "#{name.inspect} #{e.class}: #{e.message.b.sub(/\/.*(?=\/)/n, "").dump}"
end
require "tmpdir"
Dir.mktmpdir do |dir|
  dir = Dir.glob(File.realpath(dir))[0] # on Windows, TEMP can have a short name, which patterns replace by the long one
  Dir.mkdir("#{dir}/é")
  File.symlink("é", "#{dir}/link")
  short = -> s { [s.b.delete_prefix(dir.b).dump, s.encoding] }
  %w[UTF-8 ISO-8859-1 US-ASCII BINARY].product([nil, "UTF-8", "ISO-8859-1", "BINARY"]) do |external, internal|
    Encoding.default_external = external
    Encoding.default_internal = internal
    name = [external, internal]
    names(name) { Dir.children(dir).map(&short).sort_by(&:first) }
    names(name) { Dir.open("#{dir}/é") { |d| [short.(d.path), d.each_child.to_a] } }
    [dir, dir.encode("US-ASCII"), dir.encode("ISO-8859-1")].each { |d| names(name) { Dir.glob("#{d}/*".force_encoding(d.encoding)).map(&short).sort_by(&:first) } }
    ["é", "é".encode("ISO-8859-1"), "é".b, "é".dup.force_encoding("US-ASCII"), "あ".encode("EUC-JP")].each do |s|
      file = File.join(dir, s)
      names(name) { short.(T.path(file)) }
      names(name) { File.open(file) { |f| short.(f.path) } }
      names(name) { Dir.open(file) { |d| short.(d.path) } }
      names(name) { File.open(file + "x") }
      names(name) { Dir.children(file + "x") }
      names(name) { File.size(file + "x") }
      names(name) { File.stat(file + "x") }
      names(name) { Dir.glob(file + "*").map(&short) }
    end
    names(name) { Dir.glob("*", base: dir).map(&short).sort_by(&:first) }
    names(name) { short.(File.readlink("#{dir}/link")) }
    names(name) { short.(File.realpath("#{dir}/link")) }
    Dir.chdir("#{dir}/é".b) { names(name) { short.(Dir.pwd) }; names(name) { short.(File.expand_path("a")) } }
  end
ensure
  Encoding.default_external = "UTF-8"
  Encoding.default_internal = nil
end

# on Windows and macOS, patterns find files by other upper and lower case, on Windows also by short names, and give the names on the disk
if RUBY_PLATFORM.match?(/mingw|darwin/)
  Dir.mktmpdir do |dir|
    dir = Dir.glob(dir)[0]
    Dir.mkdir("#{dir}/Long Directory")
    File.write("#{dir}/Long Directory/Some File.text", "")
    File.symlink("Long Directory", "#{dir}/Link")
    ["Cafe\u0301 A", "\u00C9", "Caf\u00E9 B", "\u212B \u2126"].each { |name| File.write("#{dir}/#{name}", "") }
    Dir.chdir(dir) do
      ["long directory", "long directory/", "LONG DIRECTORY/some file.text", "LONG~1/SOMEFI~1.TEX", "LONG~1/*", "./long directory/../LONG~1", "./long directory/../LONG DIRECTORY",
       "**/some file.text", "long directory/**/*", "{long directory,LONG~1}/some*", "long directory./some file.text", "long directory//*", "long directory/none", "none/*",
       "LON? dir*", "LON? dir*/SOME*", "[l]ong*", "[kl]ong*", "[^l]ong*", "[a-l]ONG*", "\\l\\o\\n\\g\\ \\d\\i\\r\\e\\c\\t\\o\\r\\y", "\\long directory", "link", "link/", "link/some file.text", "link/*", "cafe\u0301 a", "caf\u00E9 a", "CAFE\u0301 b", "caf\u00E9 b", "CAF\u00C9 b", "caf*", "\u00C9",
       "\u00E9", "E\u0301", "\u212B \u2126", "\u00C5 \u03A9", "*"].each do |pattern|
        t(pattern) { Dir.glob(pattern) }
        t(pattern) { Dir.glob(pattern, base: dir.upcase) }
        t(pattern) { Dir.glob("#{dir.swapcase}/#{pattern}").map { |f| f[2..].delete_prefix(dir[2..]) } }
      end
      if RUBY_PLATFORM.include?("mingw")
        t { Dir.glob(dir[0, 2]) }
        t { Dir.glob(dir[0, 2].swapcase + "/").map { |f| f.casecmp?(dir[0, 3]) && f != dir[0, 3] } }
        t { Dir.glob("#{dir[0, 2]}long directory").map { |f| f.delete_prefix(dir[0, 2]) } }
      else
        t { Dir.glob(["/users", "/USERS/", "/user?", "/USR/BIN/ENV", "/TMP", "/TMP/", "/"]) }
      end
    end
  end
end

here = __dir__
t { T.files("#{here}/paths_*.{c,rb}").map { |f| File.basename(f) }.sort }
t { T.files("#{here}/no such file*") }

class Wraps
  def initialize(io) = @io = io
  def to_io = @io
end
[$stdout, Wraps.new($stdout), Wraps.new(nil), Wraps.new(1), nil, 1, "a"].each_with_index do |v, i|
  t(i) { T.get_io(v).equal?($stdout) }
  t(i) { T.check_io(v)&.equal?($stdout) }
end
t { f = File.open(__FILE__); [T.close_io(f), f.closed?, T.close_io(f)] }
