using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Jobs;
using Credfeto.Build.Core.Jobs.Services;
using Credfeto.Build.Core.Tests.Coverage;
using Credfeto.Build.Core.Tests.Helpers;
using Credfeto.Build.Testing;
using FunFair.Test.Common;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Credfeto.Build.Core.Tests.Jobs;

// An install root's coverage script run once per workspace: its report is moved aside after each run, limited to the
// workspace's directory, and a single workspace's run reports its figures without touching COVERAGE.md
public sealed class JobRunnerWorkspaceCoverageTests : TestBase, IDisposable
{
    private const string ROOT = "example-root";
    private const string WEB = "@example/web";
    private const string CORE = "@example/core";
    private const string TABLE = "| Package | Line Coverage | Covered | Coverable |\n| --- | --- | --- | --- |\n";

    private readonly ScriptedProcessLauncher _launcher = new();
    private readonly TemporaryDirectory _logs = new();
    private readonly FakeTimeProvider _time = new(
        new DateTimeOffset(year: 2026, month: 11, day: 24, hour: 9, minute: 0, second: 0, offset: TimeSpan.Zero)
    );

    public void Dispose()
    {
        this._logs.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(137)]
    public async Task TheReportIsMovedAfterTheStepWhateverItsExitCodeAsync(int exitCode)
    {
        string source = await this.WriteReportAsync("coverage/cobertura-coverage.xml");
        string destination = this._logs.Combine("packages/web/coverage/cobertura-coverage.xml");
        _ = this._launcher.Prints(step: "a", exitCode: exitCode);

        _ = await this.RunAsync(
            Definition() with
            {
                Steps = [Step("a") with { MoveFileAfter = new(Source: source, Destination: destination) }],
            }
        );

        Assert.False(condition: File.Exists(source), userMessage: "the next workspace's run must not overwrite it");
        Assert.Equal(
            expected: CoberturaSamples.WORKSPACES,
            actual: await File.ReadAllTextAsync(path: destination, cancellationToken: this.CancellationToken())
        );
    }

    [Fact]
    public async Task AStepThatWroteNoReportMovesNothingAsync()
    {
        string source = this._logs.Combine("coverage/cobertura-coverage.xml");
        string destination = this._logs.Combine("packages/web/coverage/cobertura-coverage.xml");

        JobResult result = await this.RunAsync(
            Definition() with
            {
                Steps = [Step("a") with { MoveFileAfter = new(Source: source, Destination: destination) }],
                CoverageFiles = [destination],
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal) { [destination] = WEB },
            }
        );

        Assert.False(condition: File.Exists(destination), userMessage: "there was nothing to move");
        Assert.Equal(
            expected: ["No coverage file was produced: " + WEB + " (cobertura-coverage.xml)"],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task AReportThatCannotBeMovedIsLoggedAndLeftWhereItIsAsync()
    {
        string source = await this.WriteReportAsync("coverage/cobertura-coverage.xml");
        string blocker = await this._logs.WriteAsync(
            relative: "blocked",
            content: "a file where a directory is needed",
            cancellationToken: this.CancellationToken()
        );
        string destination = Path.Combine(path1: blocker, path2: "coverage", path3: "cobertura-coverage.xml");

        JobResult result = await this.RunAsync(
            Definition() with
            {
                Steps = [Step("a") with { MoveFileAfter = new(Source: source, Destination: destination) }],
            }
        );

        Assert.True(condition: File.Exists(source), userMessage: "a failed move must leave the report in place");
        Assert.False(condition: File.Exists(destination), userMessage: "nothing could be written there");
        Assert.Contains(collection: result.OutputTail, filter: static line =>
            line.StartsWith(value: "[could not move ", comparisonType: StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task EachWorkspaceCountsOnlyTheLinesInItsDirectoryAsync()
    {
        string web = await this.WriteReportAsync("packages/web/coverage/cobertura-coverage.xml");
        string core = await this.WriteReportAsync("packages/core/coverage/cobertura-coverage.xml");

        JobResult result = await this.RunAsync(
            Definition() with
            {
                CoverageFiles = [web, core],
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = WEB,
                    [core] = CORE,
                },
                CoverageComponentDirectories = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = "packages/web",
                    [core] = "packages/core",
                },
            }
        );

        Assert.Empty(result.CoverageErrors);
        Assert.NotNull(result.Coverage);
        IReadOnlyList<AssemblyCoverage> expected =
        [
            new(Name: CORE, LinesCovered: 0, LinesValid: 1, LineCoverage: 0d),
            new(Name: WEB, LinesCovered: 2, LinesValid: 3, LineCoverage: 66.67d),
        ];
        Assert.Equal(expected: expected, actual: result.Coverage.Assemblies);
    }

    [Fact]
    public async Task RoutedReportsAreSplitByDirectoryAndALineHitInAnyRunCountsAsync()
    {
        string web = await this.WriteReportAsync("packages/web/coverage/cobertura-coverage.xml");
        string core = await this._logs.WriteAsync(
            relative: "packages/core/coverage/cobertura-coverage.xml",
            content: CoberturaSamples.WORKSPACES_OTHER_RUN,
            cancellationToken: this.CancellationToken()
        );
        IReadOnlyList<CoverageRoute> routes =
        [
            new(Directory: "packages/web", Component: WEB),
            new(Directory: "packages/core", Component: CORE),
            new(Directory: "packages/web-admin", Component: null),
        ];

        JobResult result = await this.RunAsync(
            Definition() with
            {
                CoverageFiles = [web, core],
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = WEB,
                    [core] = CORE,
                },
                CoverageComponentDirectories = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = "packages/web",
                    [core] = "packages/core",
                },
                CoverageComponentRoutes = new Dictionary<string, IReadOnlyList<CoverageRoute>>(StringComparer.Ordinal)
                {
                    [web] = routes,
                    [core] = routes,
                },
            }
        );

        // The routes take the place of the components and directories: packages/web/a.ts line 2 and
        // packages/core/d.ts were missed by the first run and hit by the second
        Assert.Empty(result.CoverageErrors);
        Assert.NotNull(result.Coverage);
        IReadOnlyList<AssemblyCoverage> expected =
        [
            new(Name: CORE, LinesCovered: 1, LinesValid: 1, LineCoverage: 100d),
            new(Name: WEB, LinesCovered: 3, LinesValid: 3, LineCoverage: 100d),
        ];
        Assert.Equal(expected: expected, actual: result.Coverage.Assemblies);
    }

    [Fact]
    public async Task AWorkspaceWithNoReportIsNamedAndTheOthersKeepTheirFiguresAsync()
    {
        string web = await this.WriteReportAsync("packages/web/coverage/cobertura-coverage.xml");
        string core = this._logs.Combine("packages/core/coverage/cobertura-coverage.xml");
        string report = this._logs.Combine(CoverageFile.FILE_NAME);

        JobResult result = await this.RunAsync(
            Definition() with
            {
                CoverageFiles = [web, core],
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = WEB,
                    [core] = CORE,
                },
                CoverageComponentDirectories = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = "packages/web",
                },
                CoverageReportPath = report,
            }
        );

        Assert.Equal(
            expected:
            [
                "No coverage file was produced: " + CORE + " (cobertura-coverage.xml)",
                CoverageFile.FILE_NAME + " was not written because the coverage measurement is incomplete",
            ],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
        Assert.NotNull(result.Coverage);
        Assert.Equal(
            expected: new AssemblyCoverage(Name: WEB, LinesCovered: 2, LinesValid: 3, LineCoverage: 66.67d),
            actual: Assert.Single(result.Coverage.Assemblies)
        );
        Assert.False(condition: File.Exists(report), userMessage: "a partial measurement must not be recorded");
    }

    [Fact]
    public async Task OneWorkspacesRunReportsItsFiguresAndLeavesCoverageMdUnchangedAsync()
    {
        string report = this._logs.Combine(CoverageFile.FILE_NAME);
        const string before =
            "# Coverage\n\n## Node\n\n"
            + TABLE
            + "| "
            + CORE
            + " | 50.0% | 1 | 2 |\n| "
            + ROOT
            + " | 10.0% | 1 | 10 |\n| **Overall (Node)** | **16.7%** | **2** | **12** |\n\n---\n\nCaptured at commit `old` on 2026-01-01.\n";
        await File.WriteAllTextAsync(path: report, contents: before, cancellationToken: this.CancellationToken());
        string web = await this.WriteReportAsync("packages/web/coverage/cobertura-coverage.xml");

        JobResult result = await this.RunAsync(
            Definition() with
            {
                CoverageFiles = [web],
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal) { [web] = WEB },
                CoverageComponentDirectories = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = "packages/web",
                },
                CoverageMeasuredOnly = WEB,
            }
        );

        Assert.Empty(result.CoverageErrors);
        Assert.NotNull(result.Coverage);
        Assert.Equal(
            expected: new AssemblyCoverage(Name: WEB, LinesCovered: 2, LinesValid: 3, LineCoverage: 66.67d),
            actual: Assert.Single(result.Coverage.Assemblies)
        );
        Assert.Null(result.CoverageReportPath);
        Assert.Equal(
            expected: CoverageFile.FILE_NAME
                + " was not written: this run measured only "
                + WEB
                + ", so its figures are reported here alone. Only a coverage run of all writes "
                + CoverageFile.FILE_NAME,
            actual: result.CoverageReportNote
        );
        Assert.Equal(
            expected: before,
            actual: await File.ReadAllTextAsync(path: report, cancellationToken: this.CancellationToken())
        );
    }

    private ValueTask<string> WriteReportAsync(string relative)
    {
        return this._logs.WriteAsync(
            relative: relative,
            content: CoberturaSamples.WORKSPACES,
            cancellationToken: this.CancellationToken()
        );
    }

    private async ValueTask<JobResult> RunAsync(JobDefinition definition)
    {
        await using JobRunner runner = new(
            launcher: this._launcher,
            masker: new OutputMasker(new Dictionary<string, string>(StringComparer.Ordinal)),
            settings: JobRunnerSettings.Create(this._logs.Path),
            timeProvider: this._time
        );

        JobStatus status = await runner.StartAsync(definition);
        bool finished = await runner.WaitForCompletionAsync(
            id: status.Id,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        Assert.True(condition: finished, userMessage: "An unbounded wait should only return once the job has finished");

        return runner.FindResult(status.Id) ?? throw new InvalidOperationException("The job vanished");
    }

    private static ProcessStep Step(string name)
    {
        return new(
            Name: name,
            FileName: "npm",
            Arguments: [name],
            WorkingDirectory: "/",
            Environment: new Dictionary<string, string>(StringComparer.Ordinal)
        );
    }

    private static JobDefinition Definition()
    {
        return new(
            Kind: "coverage",
            Steps: [Step("a")],
            Timeout: TimeSpan.FromMinutes(5),
            ContinueOnFailure: true,
            TestParser: null,
            CoverageFiles: [],
            HeadSha: "abc"
        )
        {
            CoverageLanguage = CoverageLanguage.Node,
        };
    }
}
