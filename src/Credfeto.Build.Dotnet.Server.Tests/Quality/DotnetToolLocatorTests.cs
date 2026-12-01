using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Credfeto.Build.Dotnet.Server.Commands;
using Credfeto.Build.Dotnet.Server.Detection;
using Credfeto.Build.Dotnet.Server.Quality;
using Credfeto.Build.Dotnet.Server.Tests.Helpers;
using Credfeto.Build.Server.Tools.Exceptions;
using Credfeto.Build.Testing;
using FunFair.Test.Common;
using Xunit;

namespace Credfeto.Build.Dotnet.Server.Tests.Quality;

public sealed class DotnetToolLocatorTests : TestBase, IDisposable
{
    private const string MANIFEST = """{ "version": 1, "isRoot": true, "tools": {} }""";
    private const string REPOSITORY = "checkouts/repo";

    private readonly TemporaryDirectory _tree = new();

    public void Dispose()
    {
        this._tree.Dispose();
    }

    [Theory]
    [InlineData(REPOSITORY + "/.config/dotnet-tools.json")]
    [InlineData("dotnet-tools.json")]
    public async Task AManifestWinsOverAGlobalToolAsync(string manifest)
    {
        _ = await this._tree.WriteAsync(
            relative: manifest,
            content: MANIFEST,
            cancellationToken: this.CancellationToken()
        );
        _ = await this.ToolAsync("home/.dotnet/tools/buildcheck");

        DotnetToolLaunch launch = this.Require(
            variables: new(StringComparer.Ordinal) { ["HOME"] = this._tree.Combine("home") },
            sharedToolsDirectory: null
        );

        Assert.True(condition: launch.FromManifest, userMessage: "the manifest was not used");
        Assert.Equal(expected: DotnetCommands.DOTNET, actual: launch.FileName);
        Assert.Equal(expected: ["buildcheck"], actual: launch.LeadingArguments, comparer: StringComparer.Ordinal);
    }

    [Fact]
    public async Task WithoutAManifestTheToolInstalledForTheUserIsRunDirectlyAsync()
    {
        string installed = await this.ToolAsync("home/.dotnet/tools/buildcheck");

        DotnetToolLaunch launch = this.Require(
            variables: new(StringComparer.Ordinal) { ["HOME"] = this._tree.Combine("home") },
            sharedToolsDirectory: null
        );

        AssertGlobal(expected: installed, launch: launch);
    }

    [Fact]
    public async Task TheToolInstalledForTheUserWinsOverOneOnPathAsync()
    {
        string installed = await this.ToolAsync("home/.dotnet/tools/buildcheck");
        string onPath = await this.ToolAsync("bin/buildcheck");

        DotnetToolLaunch launch = this.Require(
            variables: new(StringComparer.Ordinal)
            {
                ["HOME"] = this._tree.Combine("home"),
                ["PATH"] = Path.GetDirectoryName(onPath),
            },
            sharedToolsDirectory: null
        );

        AssertGlobal(expected: installed, launch: launch);
    }

    [Fact]
    public async Task TheSharedToolsDirectoryComesBeforePathAsync()
    {
        string shared = await this.ToolAsync("shared/buildcheck");
        string onPath = await this.ToolAsync("bin/buildcheck");

        DotnetToolLaunch launch = this.Require(
            variables: new(StringComparer.Ordinal)
            {
                ["HOME"] = this._tree.Combine("home"),
                ["PATH"] = Path.GetDirectoryName(onPath),
            },
            sharedToolsDirectory: this._tree.Combine("shared")
        );

        AssertGlobal(expected: shared, launch: launch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/home")]
    public async Task OtherwiseTheToolIsFoundOnPathAsync(string? home)
    {
        string onPath = await this.ToolAsync("bin/buildcheck");

        DotnetToolLaunch launch = this.Require(
            variables: new(StringComparer.Ordinal)
            {
                ["HOME"] = home,
                ["PATH"] = "/no/such/dir" + Path.PathSeparator + Path.GetDirectoryName(onPath),
            },
            sharedToolsDirectory: this._tree.Combine("missing")
        );

        AssertGlobal(expected: onPath, launch: launch);
    }

    [Fact]
    public async Task AFileThatIsNotExecutableIsNotAGlobalToolAsync()
    {
        _ = await this._tree.WriteAsync(
            relative: "home/.dotnet/tools/buildcheck",
            content: "not a program",
            cancellationToken: this.CancellationToken()
        );

        ToolUnavailableException exception = Assert.Throws<ToolUnavailableException>(() =>
            this.Require(
                variables: new(StringComparer.Ordinal) { ["HOME"] = this._tree.Combine("home") },
                sharedToolsDirectory: null
            )
        );
        Assert.Contains(
            expectedSubstring: "buildcheck is not installed as a global tool",
            actualString: exception.Message,
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public void NeitherAManifestNorAGlobalToolIsAClearFailure()
    {
        _ = Directory.CreateDirectory(this._tree.Combine(REPOSITORY));
        DotnetToolLocator locator = this.Locator(
            variables: new(StringComparer.Ordinal)
            {
                ["HOME"] = this._tree.Combine("home"),
                ["PATH"] = this._tree.Combine("bin"),
            },
            sharedToolsDirectory: this._tree.Combine("shared")
        );

        ToolUnavailableException exception = Assert.Throws<ToolUnavailableException>(() =>
            locator.Require(repository: this.Repository(), tool: DotnetTool.Cleanup)
        );
        Assert.Equal(
            expected: "No .NET tool manifest (.config/dotnet-tools.json or dotnet-tools.json) was found in the repository root "
                + this._tree.Combine(REPOSITORY)
                + " or any parent directory up to "
                + Path.GetPathRoot(this._tree.Path)
                + ", and cscleanup is not installed as a global tool, so it cannot be run. Install it with "
                + "'dotnet tool install --global Credfeto.DotNet.Repo.Formatter', or create a manifest with "
                + "'dotnet new tool-manifest' and add it with 'dotnet tool install Credfeto.DotNet.Repo.Formatter'",
            actual: exception.Message
        );
    }

    private static void AssertGlobal(string expected, DotnetToolLaunch launch)
    {
        Assert.False(condition: launch.FromManifest, userMessage: "a manifest was used");
        Assert.Equal(expected: expected, actual: launch.FileName);
        Assert.Empty(launch.LeadingArguments);
    }

    private DotnetToolLaunch Require(Dictionary<string, string?> variables, string? sharedToolsDirectory)
    {
        DotnetToolLocator locator = this.Locator(variables: variables, sharedToolsDirectory: sharedToolsDirectory);

        return locator.Require(repository: this.Repository(), tool: DotnetTool.BuildCheck);
    }

    private DotnetToolLocator Locator(Dictionary<string, string?> variables, string? sharedToolsDirectory)
    {
        // Only files inside the temporary tree count, so a manifest above the temp directory can't leak in
        return new(
            fileExists: this.ExistsInTree,
            getVariable: name => variables.GetValueOrDefault(name),
            sharedToolsDirectory: sharedToolsDirectory
        );
    }

    private DotnetRepository Repository()
    {
        return TestRepositories.Create(root: this._tree.Combine(REPOSITORY));
    }

    private bool ExistsInTree(string path)
    {
        return path.StartsWith(this._tree.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && File.Exists(path);
    }

    private async ValueTask<string> ToolAsync(string relative)
    {
        string path = await this._tree.WriteAsync(
            relative: relative,
            content: "#!/bin/sh\nexit 0\n",
            cancellationToken: this.CancellationToken()
        );
        Executable.Mark(path);

        return path;
    }
}
