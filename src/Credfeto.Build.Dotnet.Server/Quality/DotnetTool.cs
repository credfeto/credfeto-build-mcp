using System.Diagnostics;

namespace Credfeto.Build.Dotnet.Server.Quality;

[DebuggerDisplay("Command={Command}, Package={Package}")]
public sealed record DotnetTool(string Command, string Package)
{
    public static readonly DotnetTool BuildCheck = new(Command: "buildcheck", Package: "FunFair.BuildCheck");

    public static readonly DotnetTool Cleanup = new(Command: "cscleanup", Package: "Credfeto.DotNet.Repo.Formatter");
}
