using System.ComponentModel;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.CompilerServices;

/// <summary>Called by the Main method of a program that was built from a Ruby project. Its members may get company, but never change.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RubyProgram
{
    /// <summary>Runs the project's main file as the main program, the way CRuby's `ruby` runs a file.</summary>
    /// <param name="generated">Any class of the DLL.</param>
    /// <param name="args">What the program got from .NET.</param>
    /// <returns>The exit status.</returns>
    [CompiledCode]
    public static int Run(Type generated, string[] args) =>
        RT.RunProgram(() =>
        {
            if (RubyLibrary.AllowsDaemon(generated.Assembly))
                OuterProcess.Start();
            OuterProcess.HowToAsk = "Allow it in the project: <RubyEntry Include=\"...\" AllowDaemon=\"true\" />";
            Bootstrap.Boot();
            Bootstrap.LoadPrelude();
            // RUBYOPT and RUBYLIB do not matter either
            RT.IgnoresInstalledGems = true;
            RT.UseMessageHelpers(_ => true);
            RT.SetArguments(RT.ArgumentsAsGiven(args));
            RT.CatchSignals();
            RT.SetHome();
            return RubyLibrary.Of(generated.Assembly).RunAsProgram();
        });
}
