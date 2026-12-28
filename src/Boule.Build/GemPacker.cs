using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using System.Text;
using Boule.CompilerServices;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Build;

/// <summary>Puts the gems of a Gemfile into the DLL of a Ruby project. Bundler has installed them, and Boule's own Bundler finds them.</summary>
sealed class GemPacker
{
    sealed record Found(string Name, string Version, string FullName, string Directory, string[] RequirePaths, bool Native, string Description, string[] Files);

    readonly string assembly;
    readonly List<Found> gems;
    readonly string gemfile;
    readonly string[] problems; // with the versions in Gemfile.lock
    readonly string root;

    public GemPacker(string assembly, string root, string gemfile, IEnumerable<string> without)
    {
        this.assembly = assembly;
        this.gemfile = gemfile;
        try
        {
            RT.Require(RT.Nil, null, [new RString("bundler/packing")]);
            var groups = new RArray([.. without.Select(g => (Value)new RString(g))]);
            var found = RT.Send(RT.ConstIn(RT.ConstIn(RT.CObject, "Bundler"), "Packing"), "gems", new RString(Path.GetFullPath(gemfile)), groups);
            var parts = ((RArray)found.O).ToArray();
            gems = [.. ((RArray)parts[0].O).ToArray().Select(Read)];
            problems = [.. ((RArray)parts[1].O).ToArray().Select(RT.Str)];
        }
        catch (RubyError e)
        {
            throw new BuildError(gemfile, 0, 0, RT.ExcMsg(e.Exc));
        }
        // the project may itself be a gem, whose Gemfile says `gemspec`. Its files are in the DLL anyway
        this.root = RT.RealPath(root);
        gems.RemoveAll(g => g.Directory == this.root);

        static Found Read(Value v)
        {
            var a = ((RArray)v.O).ToArray();
            string[] Strings(int i) => [.. ((RArray)a[i].O).ToArray().Select(RT.Str)];
            return new(RT.Str(a[0]), RT.Str(a[1]), RT.Str(a[2]), RT.Str(a[3]), Strings(4), RT.Truthy(a[5]), RT.Str(a[6]), Strings(7));
        }
    }

    /// <summary>Whether a file belongs to one of the gems, and so not to the project.</summary>
    public bool Contains(string file)
    {
        file = RT.RealPath(file);
        // a gem around the project, such as one whose examples it is part of, does not own the project's files
        return gems.Exists(g => IsIn(g.Directory, file) && !IsIn(g.Directory, root));

        static bool IsIn(string directory, string file) => file.StartsWith(directory + "/", StringComparison.Ordinal);
    }

    public void Pack(LibraryContents contents, List<(string Name, byte[] Bytes)> resources, List<BuildError> warnings)
    {
        warnings.AddRange(problems.Select(p => new BuildError(gemfile, 0, 0, p, "BOULE0007")));
        if (gems.Count == 0)
            return;
        var files = new List<(string Path, byte[] Bytes)>();
        foreach (var gem in gems)
        {
            if (gem.Native)
                warnings.Add(
                    new(null, 0, 0, $"the gem {gem.FullName} has a C extension, which is not packed. It only works if it can do without", "BOULE0005")
                );
            files.Add(($"specifications/{gem.FullName}.gemspec", Encoding.UTF8.GetBytes(gem.Description)));
            var ruby = new List<string>();
            foreach (var file in gem.Files)
            {
                var bytes = File.ReadAllBytes(Path.Combine(gem.Directory, file));
                files.Add(($"gems/{gem.FullName}/{file}", bytes));
                if (!file.EndsWith(".rb") || !gem.RequirePaths.Any(d => d == "." || file.StartsWith(d + "/")))
                    continue;
                if (Compile(contents, gem, file, bytes) is { } il)
                    resources.Add(($"{LibraryContents.GemIL}{gem.FullName}/{file}", il));
                ruby.Add(file);
            }
            contents.Gems.Add(new(gem.Name, gem.Version, gem.FullName, gem.RequirePaths, [.. ruby]));
        }
        var packed = PackedGems.Pack(files);
        contents.GemsKey = Convert.ToHexStringLower(SHA256.HashData(packed))[..16];
        resources.Add((LibraryContents.GemFiles, packed));
    }

    /// <summary>Null if the file is compiled when it is required, because it uses eval, or is not Ruby code but a template for it.</summary>
    byte[] Compile(LibraryContents contents, Found gem, string file, byte[] source)
    {
        var name = PackedGems.NameOf(assembly, gem.FullName, file);
        var il = new MemoryStream();
        try
        {
            var comments = new List<(int, int)>();
            var program = Loader.Parse(source, name, comments: comments);
            // who builds the project cannot do anything about wrong types in a gem
            if (contents.RbsChecks && !contents.UncheckedGems.Contains(gem.Name) && !WrongTypes.AreIn(gem.Name) && RbsComments.MayBeIn(source))
                MethodTypes.Attach(program, source, comments, (_, _) => { });
            Compiler.CompileTo(program, name, il, $"{assembly}/{gem.FullName}/{file}", pdb: true, sourcePath: name, exact: true);
            return PackedGems.Compress(il.ToArray());
        }
        catch (Exception e) when (e is RubyError or NotSupportedException or ImageFormatLimitationException)
        {
            return null;
        }
    }
}
