using System;
using System.IO;
using System.Linq;
using Credfeto.Build.Core.Repository;
using Credfeto.Build.Dotnet.Server.Commands;
using Credfeto.Build.Dotnet.Server.Detection;
using Credfeto.Build.Server.Tools.Exceptions;

namespace Credfeto.Build.Dotnet.Server.Quality;

public sealed class DotnetToolLocator
{
    public const string SHARED_TOOLS_DIRECTORY = "/opt/dotnet-tools";

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _getVariable;
    private readonly string? _sharedToolsDirectory;

    public DotnetToolLocator(
        Func<string, bool> fileExists,
        Func<string, string?> getVariable,
        string? sharedToolsDirectory
    )
    {
        this._fileExists = fileExists;
        this._getVariable = getVariable;
        this._sharedToolsDirectory = sharedToolsDirectory;
    }

    public static DotnetToolLocator FromProcess()
    {
        return new(
            fileExists: File.Exists,
            getVariable: Environment.GetEnvironmentVariable,
            sharedToolsDirectory: SHARED_TOOLS_DIRECTORY
        );
    }

    public DotnetToolLaunch Require(DotnetRepository repository, DotnetTool tool)
    {
        if (ToolManifest.Find(repositoryRoot: repository.RepositoryRoot, fileExists: this._fileExists) is not null)
        {
            return new(FileName: DotnetCommands.DOTNET, LeadingArguments: [tool.Command], FromManifest: true);
        }

        string? installed = ExecutableSearch.Find(name: tool.Command, searchPath: this.GlobalSearchPath());

        return installed is not null
            ? new(FileName: installed, LeadingArguments: [], FromManifest: false)
            : throw new ToolUnavailableException(NotInstalled(repository: repository, tool: tool));
    }

    // The home shim comes before PATH because the pre-commit hook's scripts directory, which can be on PATH,
    // has a buildcheck script of its own that ignores the arguments it is given
    private string GlobalSearchPath()
    {
        string? home = this._getVariable("HOME");
        string?[] directories =
        [
            string.IsNullOrWhiteSpace(home) ? null : Path.Combine(path1: home, path2: ".dotnet", path3: "tools"),
            this._sharedToolsDirectory,
            this._getVariable("PATH"),
        ];

        return string.Join(
            separator: Path.PathSeparator,
            values: directories.Where(directory => !string.IsNullOrEmpty(directory))
        );
    }

    private static string NotInstalled(DotnetRepository repository, DotnetTool tool)
    {
        string root = Path.GetFullPath(repository.RepositoryRoot);

        return "No .NET tool manifest (.config/dotnet-tools.json or dotnet-tools.json) was found in the repository root "
            + root
            + " or any parent directory up to "
            + Path.GetPathRoot(root)
            + ", and "
            + tool.Command
            + " is not installed as a global tool, so it cannot be run. Install it with 'dotnet tool install --global "
            + tool.Package
            + "', or create a manifest with 'dotnet new tool-manifest' and add it with 'dotnet tool install "
            + tool.Package
            + "'";
    }
}
