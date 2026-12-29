// Puts the files of the gems that come with Boule into a directory. Downloads those that are not in the cache, checks them against gems.json
// and applies the patches. Does nothing if the directory is up to date.
//
// usage: Gems <directory of gems.json> <cache> <output>
using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

const string Server = "https://rubygems.org/downloads/";
string source = args[0], cache = args[1], output = args[2];
string list = Path.Combine(source, "gems.json"), patches = Path.Combine(source, "patches"), stampFile = Path.Combine(output, "stamp");
Directory.CreateDirectory(cache);
// a build for two platforms runs this twice at the same time
using var alone = await Lock(Path.Combine(cache, "lock"));
try
{
    var gems = JsonSerializer.Deserialize<Gem[]>(File.ReadAllBytes(list), JsonSerializerOptions.Web);
    string stamp = Stamp();
    if (File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
        return 0;
    if (gems.FirstOrDefault(g => g.Kind is not ("default" or "bundled" or "installed" or "extra" or "tool")) is { } unknown)
        throw new BadGemException($"{unknown.Name} is of an unknown kind: {unknown.Kind}");
    var packed = gems.Where(g => g.Sha256 != null).ToList();
    var missing = new ConcurrentDictionary<string, string>(); // and why
    await Parallel.ForEachAsync(packed, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (gem, _) => await Download(gem, missing));
    if (!missing.IsEmpty)
        throw new BadGemException($"cannot download from {Server} ({missing.Values.First()}). Without a network, put these files into {cache}: "
            + string.Join(" ", missing.Keys.Order(StringComparer.Ordinal)));
    if (Directory.Exists(output))
        Directory.Delete(output, true);
    foreach (var gem in packed)
        Unpack(gem);
    foreach (var patch in Directory.EnumerateFiles(patches, "*.patch"))
        if (!packed.Any(g => g.Name == Path.GetFileNameWithoutExtension(patch)))
            throw new BadGemException($"{patch} is for a gem that is not in gems.json");
    WriteList(gems);
    File.WriteAllText(stampFile, stamp); // last, so that a build that was stopped starts again
    return 0;
}
catch (BadGemException e)
{
    Console.Error.WriteLine($"{list} : error BOULEGEMS: {e.Message}"); // the form that MSBuild knows
    return 1;
}

static async Task<FileStream> Lock(string file)
{
    while (true)
    {
        try
        {
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(file))
        {
            await Task.Delay(100);
        }
    }
}

// changes with everything that the output depends on: this program, the list and the patches
string Stamp()
{
    var all = new StringBuilder(Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString());
    foreach (var file in Directory.EnumerateFiles(patches).Order(StringComparer.Ordinal).Prepend(list))
        all.Append('\n').Append(Path.GetFileName(file)).Append(' ').Append(Hash(File.ReadAllBytes(file)));
    return all.ToString();
}

static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

async Task Download(Gem gem, ConcurrentDictionary<string, string> missing)
{
    string file = Path.Combine(cache, gem.File), url = Server + gem.File;
    if (File.Exists(file) && Hash(File.ReadAllBytes(file)) == gem.Sha256)
        return;
    byte[] bytes = null;
    for (int attempt = 1; bytes == null; attempt++)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            bytes = await http.GetByteArrayAsync(url);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
        {
            if (attempt == 3 || e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
            {
                missing[gem.File] = e.Message;
                return;
            }
            await Task.Delay(attempt * 1000);
        }
    }
    if (Hash(bytes) != gem.Sha256)
        throw new BadGemException($"{url} has the SHA-256 {Hash(bytes)}, not the one in the list");
    File.WriteAllBytes(file, bytes);
}

void Unpack(Gem gem)
{
    var files = Files(Path.Combine(cache, gem.File));
    var without = gem.Without == null ? null : new Regex(gem.Without);
    if (without != null && !files.Keys.Any(f => f.StartsWith("lib/") && without.IsMatch(f[4..])))
        throw new BadGemException($"{gem.File} has nothing that matches \"without\"");
    string patch = Path.Combine(patches, gem.Name + ".patch");
    if (File.Exists(patch))
        Patch.Apply(File.ReadAllText(patch), files, "lib/", gem.File);
    foreach (var (file, bytes) in files)
    {
        // also those of the libraries in directories named vendor
        if (Regex.IsMatch(file, @"^(?!ext/)(.*/)?(LICEN[CS]E|COPYING|BSDL|LEGAL|MIT|PSFL)\b[^/]*(?<!\.tt)$"))
            Write($"licenses/{gem.Name}/{file}", bytes);
        else if (gem.Kind == "tool")
            WriteRubyGems(file, bytes);
        else if (gem.Kind == "installed")
        {
            if (Regex.IsMatch(file, "^(lib|exe)/") && !(file.StartsWith("lib/") && without?.IsMatch(file[4..]) == true) || gem.Programs?.Any(p => file == "bin/" + p) == true
                || gem.Directories?.Any(d => file.StartsWith(d + "/")) == true)
                Write($"bundled/gems/{gem.Name}-{gem.Version}/{file}", bytes);
        }
        else if (file.StartsWith("lib/") && Path.GetExtension(file) is ".rb" or ".conf" && without?.IsMatch(file[4..]) != true)
            Write("rubylib/" + file[4..], bytes);
    }
}

// The gem rubygems-update is RubyGems and Bundler. The commands gem and bundle use all of it, other programs only what computes with versions.
void WriteRubyGems(string file, byte[] bytes)
{
    if (Path.GetFileName(file) == ".document" || file.EndsWith(".ronn"))
        return;
    if (file is "bundler/bundler.gemspec")
        Write("rubygems/lib/bundler/bundler.gemspec", bytes);
    else if (Regex.Match(file, "^(bundler/)?lib/(.+)") is { Success: true } match)
        Write("rubygems/lib/" + match.Groups[2].Value, bytes);
    if (Regex.IsMatch(file, @"^lib/rubygems/(dependency|deprecate|errors|platform|requirement|version)\.rb$"))
        Write("rubylib/" + file[4..], bytes);
}

// The files get the current time, not that in the gem: the build copies only what is newer than its last copy.
void Write(string file, byte[] bytes)
{
    file = Path.Combine(output, file);
    Directory.CreateDirectory(Path.GetDirectoryName(file));
    File.WriteAllBytes(file, bytes);
}

// what lib/boule/own_gems.rb has to know
void WriteList(Gem[] gems)
{
    string versions = string.Join(", ", gems.Where(g => g.Kind is not ("tool" or "installed")).Select(g => $"\"{g.Name}\" => \"{g.Version}\""));
    string bundled = string.Join(" ", gems.Where(g => g.Kind == "bundled").Select(g => g.Name));
    Write("rubylib/boule/gem_versions.rb", Encoding.UTF8.GetBytes(
        $"# made by the build from eng/gems/gems.json\nmodule Boule\n  GEM_VERSIONS = {{ {versions} }}.freeze\n  BUNDLED_GEMS = %w[{bundled}].freeze\nend\n"));
}

// A gem is a tar file, with the files in another one.
static SortedDictionary<string, byte[]> Files(string gem)
{
    var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
    using var outer = new TarReader(File.OpenRead(gem));
    while (outer.GetNextEntry() is { } part)
    {
        if (part.Name != "data.tar.gz")
            continue;
        using var data = new TarReader(new GZipStream(part.DataStream, CompressionMode.Decompress));
        while (data.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;
            if (Path.IsPathRooted(entry.Name) || entry.Name.Split('/', '\\').Contains(".."))
                throw new BadGemException($"{gem} has a file outside its directory: {entry.Name}");
            var bytes = new MemoryStream();
            entry.DataStream?.CopyTo(bytes); // null for an empty file
            files[entry.Name] = bytes.ToArray();
        }
    }
    return files;
}

/// <summary>A line of gems.json; docs/architecture.md describes it.</summary>
record Gem(string Name, string Version, string Kind, string Sha256, string Without, string[] Programs, string[] Directories)
{
    public string File => $"{Name}-{Version}.gem";
}

class BadGemException(string message) : Exception(message);
