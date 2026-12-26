// C# classes that Ruby can read as an Array or a Hash, but not change: dotnet run --project examples/readonly -c Release
using System.Collections;
using Boule;

var ruby = RubyEngine.Shared;
var playlist = new Playlist();
playlist.Add("Blue in Green");
playlist.Add("So What");
playlist.Add("Naima");
ruby.SetGlobal("$playlist", playlist);
ruby.SetGlobal("$settings", new Settings());

ruby.Eval(
    """
    # a class with IReadOnlyList<T> is an Array: all methods that only read work
    puts $playlist.is_a?(Array)
    puts $playlist[-1], $playlist.sort.join(", ")
    first, *others = $playlist
    puts "#{first}, then #{others.size} more"

    # one that changes it raises, a copy is an ordinary Array
    begin
      $playlist << "Freddie Freeloader"
    rescue DotNet::System::NotSupportedException => e
      puts e.message
    end
    p $playlist.dup << "Freddie Freeloader"

    # but the class can have methods of its own that change it, so it is not frozen
    $playlist.add("Blue Train")
    puts $playlist.size, $playlist.frozen?

    # a class with IReadOnlyDictionary<K, V> is a Hash
    puts $settings["volume"], $settings.fetch("bass", 0)
    puts $settings.map { |name, value| "#{name}=#{value}" }.join(" ")
    p $settings.merge("volume" => 11)
    """
);

public class Playlist : IReadOnlyList<string>
{
    readonly List<string> titles = [];

    public int Count => titles.Count;
    public string this[int i] => titles[i];

    public void Add(string title) => titles.Add(title);

    public IEnumerator<string> GetEnumerator() => titles.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public class Settings : IReadOnlyDictionary<string, int>
{
    readonly Dictionary<string, int> all = new() { ["volume"] = 7, ["treble"] = 3 };

    public int Count => all.Count;
    public int this[string name] => all[name];
    public IEnumerable<string> Keys => all.Keys;
    public IEnumerable<int> Values => all.Values;

    public bool ContainsKey(string name) => all.ContainsKey(name);

    public bool TryGetValue(string name, out int value) => all.TryGetValue(name, out value);

    public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => all.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
