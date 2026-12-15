using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Jobs;
using Credfeto.Build.Node.Server.Commands;
using Credfeto.Build.Node.Server.Detection;
using Credfeto.Build.Node.Server.Tests.Helpers;
using Credfeto.Build.Node.Server.Tools;
using Credfeto.Build.Server.Tools;
using Credfeto.Build.Testing;
using FunFair.Test.Common;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;

namespace Credfeto.Build.Node.Server.Tests.Tools;

public sealed class CoverageToolTests : TestBase, IDisposable
{
    private const string ROOT = "example-root";
    private const string WEB = "@example/web";
    private const string CORE = "@example/core";

    private readonly TemporaryDirectory _repository = new();
    private readonly RecordingJobRunner _runner = new();

    public void Dispose()
    {
        this._repository.Dispose();
    }

    [Fact]
    public void NoCoverageScriptMeansNoCoverageTool()
    {
        IReadOnlyList<McpServerTool> tools = this.Tools(SampleWorkspace.Create(this._repository.Path));

        Assert.DoesNotContain(
            expected: ToolNames.COVERAGE,
            collection: tools.Select(static tool => tool.ProtocolTool.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public void ATestCoverageScriptOffersTheCoverageTool()
    {
        IReadOnlyList<McpServerTool> tools = this.Tools(this.Workspace(coverageScript: null, coverageFile: null));

        Assert.Contains(
            expected: ToolNames.COVERAGE,
            collection: tools.Select(static tool => tool.ProtocolTool.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public void AnOverrideScriptOnlyCountsWhereAPackageHasIt()
    {
        IReadOnlyList<McpServerTool> missing = this.Tools(
            this.Workspace(coverageScript: "coverage:ci", coverageFile: null, rootScripts: [NodeScripts.TEST])
        );
        IReadOnlyList<McpServerTool> present = this.Tools(
            this.Workspace(coverageScript: "coverage:ci", coverageFile: null, rootScripts: ["coverage:ci"])
        );

        Assert.DoesNotContain(
            expected: ToolNames.COVERAGE,
            collection: missing.Select(static tool => tool.ProtocolTool.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Contains(
            expected: ToolNames.COVERAGE,
            collection: present.Select(static tool => tool.ProtocolTool.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task CoverageRunsEachPackagesScriptAndNamesItsReportAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null, rootScripts: []),
            arguments: Arguments()
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(expected: ToolNames.COVERAGE, actual: definition.Kind);
        Assert.Equal(
            expected: ["restore .", "test:coverage " + WEB, "test:coverage " + CORE],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Same(expected: CoverageLanguage.Node, actual: definition.CoverageLanguage);
        Assert.Equal(expected: this.InRepository(CoverageFile.FILE_NAME), actual: definition.CoverageReportPath);

        string webReport = this.InRepository("packages/web/coverage/cobertura-coverage.xml");
        string coreReport = this.InRepository("packages/core/coverage/cobertura-coverage.xml");
        Assert.Equal(
            expected: [webReport, coreReport],
            actual: definition.CoverageFiles,
            comparer: StringComparer.Ordinal
        );
        Assert.NotNull(definition.CoverageComponents);
        Assert.Equal(expected: WEB, actual: definition.CoverageComponents[webReport]);
        Assert.Equal(expected: CORE, actual: definition.CoverageComponents[coreReport]);
    }

    [Fact]
    public async Task WorkspacesRunTheirOwnScriptsEvenWhenTheRootHasOneAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null),
            arguments: Arguments()
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected: ["restore .", "test:coverage " + WEB, "test:coverage " + CORE],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected:
            [
                this.InRepository("packages/web/coverage/cobertura-coverage.xml"),
                this.InRepository("packages/core/coverage/cobertura-coverage.xml"),
            ],
            actual: definition.CoverageFiles,
            comparer: StringComparer.Ordinal
        );
        Assert.Empty(definition.CoverageComponentDirectories ?? new Dictionary<string, string>(StringComparer.Ordinal));
        Assert.All(collection: definition.Steps, action: static step => Assert.Null(step.MoveFileAfter));
    }

    [Fact]
    public async Task TheRootScriptMeasuresEachWorkspaceWithoutAScriptOfItsOwnAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.ScopedWorkspace(NodeTestRunner.Vitest),
            arguments: Arguments()
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected:
            [
                "restore .",
                "test:coverage " + ROOT + " packages/web",
                "test:coverage " + ROOT + " packages/core",
            ],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: ["run", "test:coverage", "--", "--maxWorkers=2", "packages/web"],
            actual: definition.Steps[1].Arguments,
            comparer: StringComparer.Ordinal
        );

        string rootReport = this.InRepository("coverage/cobertura-coverage.xml");
        string webReport = this.InRepository("packages/web/coverage/cobertura-coverage.xml");
        string coreReport = this.InRepository("packages/core/coverage/cobertura-coverage.xml");
        Assert.Equal(
            expected: new StepFileMove(Source: rootReport, Destination: webReport),
            actual: definition.Steps[1].MoveFileAfter
        );
        Assert.Equal(
            expected: new StepFileMove(Source: rootReport, Destination: coreReport),
            actual: definition.Steps[2].MoveFileAfter
        );
        Assert.Equal(
            expected: [webReport, coreReport],
            actual: definition.CoverageFiles,
            comparer: StringComparer.Ordinal
        );
        Assert.NotNull(definition.CoverageComponents);
        Assert.Equal(expected: WEB, actual: definition.CoverageComponents[webReport]);
        Assert.Equal(expected: CORE, actual: definition.CoverageComponents[coreReport]);
        Assert.NotNull(definition.CoverageComponentDirectories);
        Assert.Empty(definition.CoverageComponentDirectories);
        Assert.NotNull(definition.CoverageComponentRoutes);
        IReadOnlyList<CoverageRoute> routes =
        [
            new(Directory: "packages/web", Component: WEB),
            new(Directory: "packages/core", Component: CORE),
        ];
        Assert.Equal(expected: routes, actual: definition.CoverageComponentRoutes[webReport]);
        Assert.Equal(expected: routes, actual: definition.CoverageComponentRoutes[coreReport]);
        Assert.Null(definition.Note);
    }

    [Fact]
    public async Task SharedDirectoriesAreRowsOfTheirOwnAndTheirTestsRunLastAsync()
    {
        CallToolResult result = await this.CallAsync(repository: this.SharedWorkspace(), arguments: Arguments());

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected:
            [
                "restore .",
                "test:coverage " + ROOT + " packages/web",
                "test:coverage " + ROOT + " packages/core",
                "test:coverage " + ROOT + " shared directories",
            ],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected:
            [
                "run",
                "test:coverage",
                "--",
                "--maxWorkers=2",
                "--passWithNoTests",
                "build_scripts/",
                "src/shared/",
            ],
            actual: definition.Steps[3].Arguments,
            comparer: StringComparer.Ordinal
        );
        Assert.Null(definition.Steps[3].MoveFileAfter);

        string rootReport = this.InRepository("coverage/cobertura-coverage.xml");
        string webReport = this.InRepository("packages/web/coverage/cobertura-coverage.xml");
        Assert.Equal(expected: rootReport, actual: definition.CoverageFiles[^1]);

        // The install root's own directory takes the files directly in it; a walked directory is a row only for its
        // own files; the workspaces keep their rows
        IReadOnlyList<CoverageRoute> routes =
        [
            new(Directory: ".", Component: "."),
            new(Directory: "build_scripts", Component: "build_scripts"),
            new(Directory: "src", Component: "src"),
            new(Directory: "src/shared", Component: "src/shared"),
            new(Directory: "packages/web", Component: WEB),
            new(Directory: "packages/core", Component: CORE),
        ];
        Assert.NotNull(definition.CoverageComponentRoutes);
        Assert.Equal(expected: routes, actual: definition.CoverageComponentRoutes[webReport]);
        Assert.Equal(expected: routes, actual: definition.CoverageComponentRoutes[rootReport]);
    }

    [Fact]
    public async Task AWorkspaceWithItsOwnScriptIsLeftOutOfTheInstallRootsReportsAsync()
    {
        NodeRepository shared = this.SharedWorkspace();
        NodeRepository repository = shared with
        {
            Packages =
            [
                shared.Packages[0],
                shared.Packages[1],
                shared.Packages[2] with
                {
                    Scripts = [NodeScripts.TEST_COVERAGE],
                    ScriptNames = [NodeScripts.TEST_COVERAGE],
                },
            ],
        };

        CallToolResult result = await this.CallAsync(repository: repository, arguments: Arguments());

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        string rootReport = this.InRepository("coverage/cobertura-coverage.xml");
        string coreReport = this.InRepository("packages/core/coverage/cobertura-coverage.xml");
        Assert.NotNull(definition.CoverageComponentRoutes);
        Assert.Contains(
            expected: new CoverageRoute(Directory: "packages/core", Component: null),
            collection: definition.CoverageComponentRoutes[rootReport]
        );
        Assert.False(
            condition: definition.CoverageComponentRoutes.ContainsKey(coreReport),
            userMessage: "its own script's report is its own row"
        );
    }

    [Fact]
    public void SharedDirectoriesThatAreNotWalkedAreChoices()
    {
        Assert.Equal(
            expected: [ScriptTargets.ALL, CORE, WEB, "build_scripts", "src/shared"],
            actual: PackageChoices(this.Tools(this.SharedWorkspace())),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task CoverageOfOneSharedDirectoryRunsTheInstallRootsScriptLimitedToItAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.SharedWorkspace(),
            arguments: Arguments(("package", "src/shared"))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        string rootReport = this.InRepository("coverage/cobertura-coverage.xml");
        Assert.Equal(
            expected: ["restore .", "test:coverage " + ROOT + " src/shared/"],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: ["run", "test:coverage", "--", "--maxWorkers=2", "--passWithNoTests", "src/shared/"],
            actual: definition.Steps[1].Arguments,
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(expected: "src/shared", actual: definition.CoverageReportComponent);
        Assert.Empty(definition.CoverageReportRemovedComponents);
        Assert.Equal(expected: [rootReport], actual: definition.CoverageFiles, comparer: StringComparer.Ordinal);
        Assert.NotNull(definition.CoverageComponentDirectories);
        Assert.Equal(expected: "src/shared", actual: definition.CoverageComponentDirectories[rootReport]);
    }

    [Fact]
    public async Task AWorkspaceTheRootCannotLimitItsRunToIsNamedInTheNoteAsync()
    {
        NodeRepository scoped = this.Workspace(
            coverageScript: null,
            coverageFile: null,
            rootScripts: [NodeScripts.TEST_COVERAGE],
            rootRunner: NodeTestRunner.Unknown,
            packageScripts: [NodeScripts.TEST]
        );
        NodeRepository repository = scoped with
        {
            Packages =
            [
                scoped.Packages[0],
                scoped.Packages[1] with
                {
                    Scripts = [NodeScripts.TEST, NodeScripts.TEST_COVERAGE],
                    ScriptNames = [NodeScripts.TEST, NodeScripts.TEST_COVERAGE],
                },
                scoped.Packages[2],
            ],
        };

        CallToolResult result = await this.CallAsync(repository: repository, arguments: Arguments());

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected: ["restore .", "test:coverage " + WEB],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.NotNull(definition.Note);
        Assert.Contains(
            expectedSubstring: CORE,
            actualString: definition.Note,
            comparisonType: StringComparison.Ordinal
        );
        Assert.Contains(
            expectedSubstring: "node.coverageExclude",
            actualString: definition.Note,
            comparisonType: StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            expectedSubstring: WEB,
            actualString: definition.Note,
            comparisonType: StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(CORE)]
    [InlineData("packages/core")]
    public async Task AnExcludedWorkspaceIsNeitherMeasuredNorNamedAsync(string exclusion)
    {
        NodeRepository repository = this.ScopedWorkspace(NodeTestRunner.Vitest) with { CoverageExclude = [exclusion] };

        CallToolResult result = await this.CallAsync(repository: repository, arguments: Arguments());

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected: ["restore .", "test:coverage " + ROOT + " packages/web"],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Null(definition.Note);
        Assert.DoesNotContain(
            expected: CORE,
            collection: PackageChoices(this.Tools(repository)),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task ARepositoryWithoutWorkspacesRunsItsRootScriptAsync()
    {
        NodeRepository repository = new(
            RepositoryRoot: this._repository.Path,
            InstallRoots: [new NodeInstallRoot(RelativeDirectory: ".", LockFile: "package-lock.json")],
            Packages:
            [
                new NodePackage(Name: ROOT, RelativeDirectory: ".", Scripts: [NodeScripts.TEST_COVERAGE])
                {
                    ScriptNames = [NodeScripts.TEST_COVERAGE],
                    TestRunner = NodeTestRunner.Vitest,
                },
            ],
            Timeout: TimeSpan.FromMinutes(30)
        );

        CallToolResult result = await this.CallAsync(repository: repository, arguments: Arguments());

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected: ["restore .", "test:coverage " + ROOT],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: [this.InRepository("coverage/cobertura-coverage.xml")],
            actual: definition.CoverageFiles,
            comparer: StringComparer.Ordinal
        );
        Assert.Empty(definition.CoverageReportRemovedComponents);
    }

    [Fact]
    public async Task CoverageOfOneWorkspaceRemovesItsInstallRootsRowAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.ScopedWorkspace(NodeTestRunner.Jest),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(expected: WEB, actual: definition.CoverageReportComponent);
        Assert.Equal(
            expected: [ROOT],
            actual: definition.CoverageReportRemovedComponents,
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: ["restore .", "test:coverage " + ROOT + " packages/web"],
            actual: definition.Steps.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public void AnInstallRootWithWorkspacesIsNotAChoice()
    {
        Assert.Equal(
            expected: [ScriptTargets.ALL, CORE, WEB],
            actual: PackageChoices(this.Tools(this.Workspace(coverageScript: null, coverageFile: null))),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task AStaleInstallRootReportIsDeletedBeforeAScopedRunAsync()
    {
        string stale = this.InRepository("coverage/cobertura-coverage.xml");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllTextAsync(
            path: stale,
            contents: "<coverage />",
            cancellationToken: this.CancellationToken()
        );

        CallToolResult result = await this.CallAsync(
            repository: this.ScopedWorkspace(NodeTestRunner.Vitest),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        Assert.False(
            condition: File.Exists(stale),
            userMessage: "an earlier run's report must not be moved in as this run's"
        );
    }

    [Fact]
    public async Task TheCoverageFileOverrideIsReadInsideEachPackageAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: "reports/cobertura.xml", rootScripts: []),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        Assert.Equal(
            expected: [this.InRepository("packages/web/reports/cobertura.xml")],
            actual: Assert.Single(this._runner.Started).CoverageFiles,
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public void TheCoverageSchemaHasNoWayToSkipTheReport()
    {
        BuildTool tool = TestTools.Find(
            tools: this.Tools(this.Workspace(coverageScript: null, coverageFile: null)),
            name: ToolNames.COVERAGE
        );

        Assert.Equal(
            expected: ["package"],
            actual: tool.ProtocolTool.InputSchema.GetProperty("properties")
                .EnumerateObject()
                .Select(static property => property.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task CoverageOfAllPackagesAlwaysWritesCoverageMarkdownAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null),
            arguments: Arguments(("package", "all"))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(expected: this.InRepository(CoverageFile.FILE_NAME), actual: definition.CoverageReportPath);
        Assert.Null(definition.CoverageReportComponent);
    }

    [Fact]
    public async Task CoverageOfOnePackageUpdatesOnlyItsRowAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null, rootScripts: []),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(expected: this.InRepository(CoverageFile.FILE_NAME), actual: definition.CoverageReportPath);
        Assert.Equal(expected: WEB, actual: definition.CoverageReportComponent);
    }

    [Fact]
    public async Task CoverageInAFourGigabyteContainerRunsTwoWorkersAsync()
    {
        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null, rootScripts: []),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        JobDefinition definition = Assert.Single(this._runner.Started);
        Assert.Equal(
            expected: ["run", "test:coverage", "--workspace=packages/web", "--", "--maxWorkers=2"],
            actual: definition.Steps[^1].Arguments,
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: new ResourceNote(
                Workers: 2,
                MemoryPerWorkerMb: 1536,
                MemoryLimitMb: 4096,
                MemoryLimitSource: "cgroup v2"
            ),
            actual: definition.Resources
        );
    }

    [Fact]
    public async Task AStaleReportIsDeletedBeforeTheRunAsync()
    {
        string stale = this.InRepository("packages/web/coverage/cobertura-coverage.xml");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllTextAsync(
            path: stale,
            contents: "<coverage />",
            cancellationToken: this.CancellationToken()
        );

        CallToolResult result = await this.CallAsync(
            repository: this.Workspace(coverageScript: null, coverageFile: null, rootScripts: []),
            arguments: Arguments(("package", WEB))
        );

        Assert.False(condition: result.IsError, userMessage: Text(result));
        Assert.False(condition: File.Exists(stale), userMessage: "an earlier run's report must not be read");
    }

    [Fact]
    public async Task ARepositoryThatLostItsCoverageScriptsSinceTheToolWasOfferedStartsNoJobAsync()
    {
        NodeRepository unmeasurable = this.Workspace(
            coverageScript: null,
            coverageFile: null,
            rootScripts: [],
            rootRunner: NodeTestRunner.Vitest,
            packageScripts: [NodeScripts.TEST]
        );
        CoverageTool tool = new(
            repository: this.Workspace(coverageScript: null, coverageFile: null),
            context: TestTools.Context(
                detection: TestTools.Detected(unmeasurable),
                runner: this._runner,
                npm: TestTools.FakeNpm
            )
        );

        CallToolResult result = await tool.CallAsync(
            arguments: Arguments(("package", ScriptTargets.ALL)),
            cancellationToken: this.CancellationToken()
        );

        Assert.True(condition: result.IsError, userMessage: Text(result));
        Assert.Contains(
            expectedSubstring: "No package has the script this tool runs any more",
            actualString: Text(result),
            comparisonType: StringComparison.Ordinal
        );
        Assert.Empty(this._runner.Started);
    }

    private NodeRepository Workspace(string? coverageScript, string? coverageFile)
    {
        return this.Workspace(
            coverageScript: coverageScript,
            coverageFile: coverageFile,
            rootScripts: [NodeScripts.TEST_COVERAGE]
        );
    }

    private NodeRepository Workspace(string? coverageScript, string? coverageFile, string[] rootScripts)
    {
        return this.Workspace(
            coverageScript: coverageScript,
            coverageFile: coverageFile,
            rootScripts: rootScripts,
            rootRunner: NodeTestRunner.Vitest,
            packageScripts: [NodeScripts.TEST, NodeScripts.TEST_COVERAGE]
        );
    }

    // A workspace whose packages have no coverage script of their own, so the install root's script measures them
    private NodeRepository ScopedWorkspace(NodeTestRunner rootRunner)
    {
        return this.Workspace(
            coverageScript: null,
            coverageFile: null,
            rootScripts: [NodeScripts.TEST_COVERAGE],
            rootRunner: rootRunner,
            packageScripts: [NodeScripts.TEST]
        );
    }

    // The scoped workspace with a shared source directory and build scripts beside its workspaces
    private NodeRepository SharedWorkspace()
    {
        return this.ScopedWorkspace(NodeTestRunner.Vitest) with
        {
            SharedDirectories =
            [
                new NodeSharedDirectory(RelativeDirectory: ".", InstallRoot: ".", Walked: true),
                new NodeSharedDirectory(RelativeDirectory: "build_scripts", InstallRoot: ".", Walked: false),
                new NodeSharedDirectory(RelativeDirectory: "src", InstallRoot: ".", Walked: true),
                new NodeSharedDirectory(RelativeDirectory: "src/shared", InstallRoot: ".", Walked: false),
            ],
        };
    }

    private NodeRepository Workspace(
        string? coverageScript,
        string? coverageFile,
        string[] rootScripts,
        NodeTestRunner rootRunner,
        string[] packageScripts
    )
    {
        return new(
            RepositoryRoot: this._repository.Path,
            InstallRoots: [new NodeInstallRoot(RelativeDirectory: ".", LockFile: "package-lock.json")],
            Packages:
            [
                new NodePackage(Name: ROOT, RelativeDirectory: ".", Scripts: rootScripts)
                {
                    ScriptNames = rootScripts,
                    TestRunner = rootRunner,
                },
                new NodePackage(Name: WEB, RelativeDirectory: "packages/web", Scripts: packageScripts)
                {
                    ScriptNames = packageScripts,
                    TestRunner = NodeTestRunner.Vitest,
                },
                new NodePackage(Name: CORE, RelativeDirectory: "packages/core", Scripts: packageScripts)
                {
                    ScriptNames = packageScripts,
                    TestRunner = NodeTestRunner.Vitest,
                },
            ],
            Timeout: TimeSpan.FromMinutes(30)
        )
        {
            CoverageScript = coverageScript,
            CoverageFile = coverageFile,
        };
    }

    private string InRepository(string relative)
    {
        return Path.Combine(
            path1: this._repository.Path,
            path2: relative.Replace(oldChar: '/', newChar: Path.DirectorySeparatorChar)
        );
    }

    private IReadOnlyList<McpServerTool> Tools(NodeRepository repository)
    {
        return TestTools.Catalog(
            detection: TestTools.Detected(repository),
            runner: this._runner,
            npm: TestTools.FakeNpm
        );
    }

    private static IReadOnlyList<string> PackageChoices(IReadOnlyList<McpServerTool> tools)
    {
        return
        [
            .. TestTools
                .Find(tools: tools, name: ToolNames.COVERAGE)
                .ProtocolTool.InputSchema.GetProperty("properties")
                .GetProperty("package")
                .GetProperty("enum")
                .EnumerateArray()
                .Select(static choice => choice.GetString() ?? string.Empty),
        ];
    }

    private ValueTask<CallToolResult> CallAsync(NodeRepository repository, Dictionary<string, JsonElement> arguments)
    {
        BuildTool tool = TestTools.Find(tools: this.Tools(repository), name: ToolNames.COVERAGE);

        return tool.CallAsync(arguments: arguments, cancellationToken: this.CancellationToken());
    }

    private static Dictionary<string, JsonElement> Arguments(params (string Name, string Value)[] values)
    {
        Dictionary<string, JsonElement> arguments = [with(StringComparer.Ordinal)];

        foreach ((string name, string value) in values)
        {
            arguments[name] = JsonSerializer.SerializeToElement(
                value: value,
                jsonTypeInfo: TestJsonContext.Default.String
            );
        }

        return arguments;
    }

    private static string Text(CallToolResult result)
    {
        return string.Concat(result.Content.OfType<TextContentBlock>().Select(static block => block.Text));
    }
}
