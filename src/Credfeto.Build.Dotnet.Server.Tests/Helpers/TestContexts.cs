using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Credfeto.Build.Core.Jobs;
using Credfeto.Build.Dotnet.Server.Detection;
using Credfeto.Build.Dotnet.Server.Quality;
using Credfeto.Build.Dotnet.Server.Tools;
using Credfeto.Build.Server.Commands;
using Credfeto.Build.Server.Tools;
using ModelContextProtocol.Server;

namespace Credfeto.Build.Dotnet.Server.Tests.Helpers;

internal static class TestContexts
{
    public static readonly BuildtestLocator NoBuildtest = new(static _ => null);

    // Sees no HOME, PATH or shared directory, so a tool installed on the machine running the tests never leaks in
    public static readonly DotnetToolLocator NoGlobalTools = new(
        fileExists: File.Exists,
        getVariable: static _ => null,
        sharedToolsDirectory: null
    );

    public static ToolContext Create(IJobRunner runner, DotnetDetection detection)
    {
        return Create(runner: runner, detection: detection, buildtest: NoBuildtest);
    }

    public static ToolContext Create(IJobRunner runner, DotnetDetection detection, BuildtestLocator buildtest)
    {
        return Create(runner: runner, commands: new FakeCommandRunner(), detection: detection, buildtest: buildtest);
    }

    public static ToolContext Create(
        IJobRunner runner,
        ICommandRunner commands,
        DotnetDetection detection,
        BuildtestLocator buildtest
    )
    {
        return Create(
            runner: runner,
            commands: commands,
            detection: detection,
            buildtest: buildtest,
            dotnetTools: NoGlobalTools
        );
    }

    public static ToolContext Create(
        IJobRunner runner,
        ICommandRunner commands,
        DotnetDetection detection,
        BuildtestLocator buildtest,
        DotnetToolLocator dotnetTools
    )
    {
        return new(
            runner: runner,
            commands: commands,
            detection: new FixedDetectionSource(detection),
            buildtest: buildtest,
            dotnetTools: dotnetTools
        );
    }

    public static IReadOnlyList<McpServerTool> Tools(IJobRunner runner, DotnetDetection detection)
    {
        return DotnetToolCatalog.Create(detection: detection, context: Create(runner: runner, detection: detection));
    }

    public static BuildTool Find(IEnumerable<McpServerTool> tools, string name)
    {
        return (BuildTool)
            tools.Single(candidate => StringComparer.Ordinal.Equals(x: candidate.ProtocolTool.Name, y: name));
    }
}
