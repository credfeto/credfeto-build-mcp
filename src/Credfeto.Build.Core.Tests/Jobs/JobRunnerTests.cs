using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Jobs;
using Credfeto.Build.Core.Jobs.Exceptions;
using Credfeto.Build.Core.Jobs.Services;
using Credfeto.Build.Core.Json;
using Credfeto.Build.Core.Tests.Coverage;
using Credfeto.Build.Core.Tests.Helpers;
using Credfeto.Build.Testing;
using FunFair.Test.Common;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Credfeto.Build.Core.Tests.Jobs;

public sealed class JobRunnerTests : TestBase, IDisposable
{
    private const UnixFileMode OWNER_ONLY = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(5);

    private readonly ScriptedProcessLauncher _launcher = new();
    private readonly TemporaryDirectory _logs = new();
    private readonly FakeTimeProvider _time = new();

    public void Dispose()
    {
        this._logs.Dispose();
    }

    [Fact]
    public async Task SuccessfulJobRecordsStepsTestsTailAndLogAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 0, "pass one", "pass two")
            .Prints(step: "b", exitCode: 0, "fail three");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: true, parser: new LineCountingParser(), "a", "b")
        );

        // The state follows the exit codes; the parser only reports what the output said
        Assert.Equal(expected: JobState.Succeeded, actual: result.State);
        Assert.Equal(
            expected: ["a", "b"],
            actual: [result.Steps[0].Name, result.Steps[1].Name],
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(expected: new(Total: 3, Passed: 2, Failed: 1, Skipped: 0), actual: result.Tests);
        Assert.Equal(expected: ["three"], actual: result.FailedTests, comparer: StringComparer.Ordinal);
        Assert.Contains(expected: "pass two", collection: result.OutputTail, comparer: StringComparer.Ordinal);

        string log = await File.ReadAllTextAsync(path: result.LogPath, cancellationToken: this.CancellationToken());
        Assert.Contains(
            expectedSubstring: "$ dotnet a --flag",
            actualString: log,
            comparisonType: StringComparison.Ordinal
        );
        Assert.Contains(
            expectedSubstring: "[exit code 0]",
            actualString: log,
            comparisonType: StringComparison.Ordinal
        );
        Assert.StartsWith(
            expectedStartString: this._logs.Path,
            actualString: result.LogPath,
            comparisonType: StringComparison.Ordinal
        );
        await AssertLogClosedAsync(result.LogPath);
    }

    [Fact]
    public async Task StepsAreRunAsAFixedArgumentVectorAsync()
    {
        await using JobRunner runner = this.CreateRunner();
        _ = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        ProcessStep started = Assert.Single(this._launcher.Started);
        Assert.Equal(expected: "dotnet", actual: started.FileName);
        Assert.Equal(expected: ["a", "--flag"], actual: started.Arguments, comparer: StringComparer.Ordinal);
    }

    [Fact]
    public async Task FailedStepStopsTheJobUnlessItContinuesOnFailureAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a", "b")
        );

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        StepResult step = Assert.Single(result.Steps);
        Assert.Equal(expected: 1, actual: step.ExitCode);
        await AssertLogClosedAsync(result.LogPath);
    }

    [Fact]
    public async Task FailedStepDoesNotStopAJobThatContinuesOnFailureAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: true, parser: null, "a", "b")
        );

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Equal(expected: 2, actual: result.Steps.Count);
    }

    [Fact]
    public async Task FailedStopJobOnFailureStepStopsAJobThatContinuesOnFailureAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1);

        JobDefinition definition = Definition(continueOnFailure: true, parser: null, "a", "b");
        definition = definition with
        {
            Steps = [definition.Steps[0] with { StopJobOnFailure = true }, definition.Steps[1]],
        };

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, definition: definition);

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Equal(expected: "a", actual: Assert.Single(result.Steps).Name);
        Assert.Equal(
            expected: ["a"],
            actual: this._launcher.Started.Select(static step => step.Name),
            comparer: StringComparer.Ordinal
        );
    }

    [Fact]
    public async Task AllStepsSucceedingSucceedsAsync()
    {
        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a", "b")
        );

        Assert.Equal(expected: JobState.Succeeded, actual: result.State);
        Assert.Equal(expected: 2, actual: result.Steps.Count);
        Assert.Null(result.Tests);
    }

    [Fact]
    public async Task SecretsAreMaskedInTheLogAndTailAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 0, "using ghp_abcdefghijklmnopqrstuvwxyz0123");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        string log = await File.ReadAllTextAsync(path: result.LogPath, cancellationToken: this.CancellationToken());
        Assert.DoesNotContain(expectedSubstring: "ghp_", actualString: log, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expected: "using ***", collection: result.OutputTail, comparer: StringComparer.Ordinal);
    }

    [Fact]
    public async Task OutputIsCappedAndAnsiStrippedAsync()
    {
        this._launcher.Prints(
            step: "a",
            exitCode: 0,
            "\u001b[32mgreen\u001b[0m",
            "0123456789abcdefghijKLMNO",
            "x",
            "y",
            "z",
            "last"
        );

        await using JobRunner runner = this.CreateRunner(
            JobRunnerSettings.Create(this._logs.Path) with
            {
                MaxLogCharacters = 70,
                MaxLineLength = 20,
                TailLines = 3,
            }
        );
        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Equal(
            expected: ["z", "last", "[exit code 0]"],
            actual: result.OutputTail,
            comparer: StringComparer.Ordinal
        );

        string[] log = await File.ReadAllLinesAsync(path: result.LogPath, cancellationToken: this.CancellationToken());
        Assert.Equal(expected: "green", actual: log[1]);
        Assert.Equal(expected: "0123456789abcdefghij [line truncated]", actual: log[2]);
        Assert.StartsWith(
            expectedStartString: "[log truncated",
            actualString: log[^1],
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task TimeoutKillsTheJobAsync()
    {
        this._launcher.Hangs("a");

        await using JobRunner runner = this.CreateRunner();
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a", "b"));
        await this._launcher.WaitForHangAsync(this.CancellationToken());
        AssertLogOpen(started.LogPath);

        this._time.Advance(JobTimeout + TimeSpan.FromSeconds(1));
        bool finished = await runner.WaitForCompletionAsync(
            id: started.Id,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        Assert.True(condition: finished, userMessage: "The killed job should have finished");

        JobResult? result = runner.FindResult(started.Id);
        Assert.NotNull(result);
        Assert.Equal(expected: JobState.TimedOut, actual: result.State);
        Assert.Contains(
            expectedSubstring: "timeout",
            actualString: result.Message,
            comparisonType: StringComparison.Ordinal
        );
        Assert.Single(this._launcher.Started);
        await AssertLogClosedAsync(result.LogPath);

        string[] log = await File.ReadAllLinesAsync(path: result.LogPath, cancellationToken: this.CancellationToken());
        Assert.Equal(expected: "[job timed out]", actual: log[^1]);
    }

    [Fact]
    public async Task OnlyOneJobRunsAtATimeAndShutdownCancelsItAsync()
    {
        this._launcher.Hangs("a");

        JobRunner runner = this.CreateRunner();
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a"));
        await this._launcher.WaitForHangAsync(this.CancellationToken());

        Assert.Equal(expected: JobState.Running, actual: runner.FindStatus(started.Id)?.State);
        AssertLogOpen(started.LogPath);
        Assert.Equal(expected: "a", actual: runner.FindStatus(started.Id)?.CurrentStep);
        await Assert.ThrowsAsync<JobAlreadyRunningException>(() =>
            runner.StartAsync(Definition(continueOnFailure: false, parser: null, "b")).AsTask()
        );

        await runner.DisposeAsync();

        Assert.Equal(expected: JobState.Cancelled, actual: runner.FindStatus(started.Id)?.State);
        await AssertLogClosedAsync(started.LogPath);
    }

    [Fact]
    public async Task RefusalNamesTheRunningJobAndHowToWaitForItAsync()
    {
        this._time.SetUtcNow(
            new(year: 2026, month: 11, day: 16, hour: 9, minute: 30, second: 0, offset: TimeSpan.Zero)
        );
        this._launcher.Hangs("a");

        await using JobRunner runner = this.CreateRunner();
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a"));
        await this._launcher.WaitForHangAsync(this.CancellationToken());

        JobAlreadyRunningException refused = await Assert.ThrowsAsync<JobAlreadyRunningException>(() =>
            runner.StartAsync(Definition(continueOnFailure: false, parser: null, "b")).AsTask()
        );

        Assert.Equal(
            expected: "Job "
                + started.Id
                + " (test, started 2026-11-16T09:30:00Z) is still running; call job_result with id "
                + started.Id
                + " and wait_seconds to wait for it, then start this one.",
            actual: refused.Message
        );
        Assert.Equal(expected: JobState.Running, actual: runner.FindStatus(started.Id)?.State);
    }

    [Fact]
    public async Task UnknownJobIsNotFoundAsync()
    {
        await using JobRunner runner = this.CreateRunner();

        Assert.Null(runner.FindStatus("0123456789abcdef0123456789abcdef"));
        Assert.Null(runner.FindResult("0123456789abcdef0123456789abcdef"));
    }

    [Fact]
    public async Task ProcessThatCannotStartFailsTheJobAsync()
    {
        await using JobRunner runner = new(
            launcher: new ThrowingLauncher(),
            masker: new OutputMasker(new Dictionary<string, string>(StringComparer.Ordinal)),
            settings: JobRunnerSettings.Create(this._logs.Path),
            timeProvider: this._time
        );

        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Contains(
            expectedSubstring: "could not be started",
            actualString: result.Message,
            comparisonType: StringComparison.Ordinal
        );
        await AssertLogClosedAsync(result.LogPath);
    }

    [Fact]
    public async Task OutputArrivingAfterTheJobFinishedIsNotWrittenToTheClosedLogAsync()
    {
        LateOutputLauncher launcher = new();

        await using JobRunner runner = new(
            launcher: launcher,
            masker: new OutputMasker(new Dictionary<string, string>(StringComparer.Ordinal)),
            settings: JobRunnerSettings.Create(this._logs.Path),
            timeProvider: this._time
        );

        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        // A child process can still hold the output pipes after the step exited, so its lines arrive late
        await launcher.WriteLateAsync("late line");

        Assert.Equal(expected: JobState.Succeeded, actual: result.State);
        await AssertLogClosedAsync(result.LogPath);

        string[] log = await File.ReadAllLinesAsync(path: result.LogPath, cancellationToken: this.CancellationToken());
        Assert.Equal(expected: ["$ dotnet a --flag", "[exit code 0]"], actual: log, comparer: StringComparer.Ordinal);
    }

    [Fact]
    public async Task CoverageFilesAreParsedAndMissingOnesReportedAsync()
    {
        string present = await this._logs.WriteAsync(
            relative: "coverage/Example.Core.coverage.cobertura.xml",
            content: CoberturaSamples.ONE_PACKAGE,
            cancellationToken: this.CancellationToken()
        );
        string missing = this._logs.Combine("coverage/Example.Other.coverage.cobertura.xml");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: true, parser: null, "a") with
            {
                CoverageFiles = [present, missing],
                HeadSha = "abc",
            }
        );

        Assert.NotNull(result.Coverage);
        Assert.Equal(expected: 60d, actual: result.Coverage.Overall.LineCoverage);
        Assert.Equal(
            expected: ["No coverage file was produced: Example.Other.coverage.cobertura.xml"],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
        Assert.Contains(
            expectedSubstring: "Captured at commit `abc`",
            actualString: result.CoverageMarkdown,
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ASuccessfulCoverageRunWritesTheReportAsync()
    {
        this._time.SetUtcNow(
            new(year: 2026, month: 11, day: 15, hour: 9, minute: 30, second: 0, offset: TimeSpan.Zero)
        );
        string report = this._logs.Combine("COVERAGE.md");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, definition: await this.ReportDefinitionAsync(report));

        Assert.Equal(expected: JobState.Succeeded, actual: result.State);
        Assert.Empty(result.CoverageErrors);
        Assert.Equal(expected: report, actual: result.CoverageReportPath);
        Assert.Equal(
            expected: "COVERAGE.md was written: this run's figures replaced its .NET section",
            actual: result.CoverageReportNote
        );
        Assert.Equal(
            expected: "# Coverage\n\nGenerated by the AI Coverage phase. Do not edit by hand.\n\n## .NET\n\n| Project | Line Coverage | Covered | Coverable |\n| --- | --- | --- | --- |\n| Example.Core | 60.0% | 3 | 5 |\n| **Overall (.NET)** | **60.0%** | **3** | **5** |\n\n---\n\nCaptured at commit `abc` on 2026-11-15.\n",
            actual: await File.ReadAllTextAsync(path: report, cancellationToken: this.CancellationToken())
        );
    }

    [Fact]
    public async Task AFailedCoverageRunLeavesTheReportAloneAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1, "a test failed");
        string report = await this._logs.WriteAsync(
            relative: "COVERAGE.md",
            content: "unchanged",
            cancellationToken: this.CancellationToken()
        );

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, definition: await this.ReportDefinitionAsync(report));

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Null(result.CoverageReportPath);
        Assert.Equal(
            expected: ["COVERAGE.md was not written because a test run failed"],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
        Assert.Equal(
            expected: "unchanged",
            actual: await File.ReadAllTextAsync(path: report, cancellationToken: this.CancellationToken())
        );
    }

    [Fact]
    public async Task AnIncompleteMeasurementIsNotWrittenAsync()
    {
        string report = this._logs.Combine("COVERAGE.md");
        JobDefinition definition = await this.ReportDefinitionAsync(report);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            definition: definition with
            {
                CoverageFiles =
                [
                    .. definition.CoverageFiles,
                    this._logs.Combine("coverage/Missing.coverage.cobertura.xml"),
                ],
            }
        );

        Assert.Null(result.CoverageReportPath);
        Assert.Contains(
            expected: "COVERAGE.md was not written because the coverage measurement is incomplete",
            collection: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
        Assert.False(condition: File.Exists(report), userMessage: "a partial measurement is never recorded");
    }

    [Fact]
    public async Task NoCoverageFilesMeansNoReportAsync()
    {
        string report = this._logs.Combine("COVERAGE.md");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            definition: await this.ReportDefinitionAsync(report) with
            {
                CoverageFiles = [],
            }
        );

        Assert.Null(result.CoverageReportPath);
        Assert.False(condition: File.Exists(report), userMessage: "nothing was measured");
    }

    [Fact]
    public async Task AnUnknownHeadIsNotWrittenAsync()
    {
        string report = this._logs.Combine("COVERAGE.md");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            definition: await this.ReportDefinitionAsync(report) with
            {
                HeadSha = null,
            }
        );

        Assert.Null(result.CoverageReportPath);
        Assert.Equal(
            expected: ["COVERAGE.md was not written because the commit being measured could not be read"],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
        Assert.False(condition: File.Exists(report), userMessage: "a report must name its commit");
    }

    [Fact]
    public async Task AReportThatCannotBeWrittenIsAnErrorNotAFailureAsync()
    {
        string report = this._logs.Combine("COVERAGE.md");
        _ = Directory.CreateDirectory(report);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, definition: await this.ReportDefinitionAsync(report));

        Assert.Equal(expected: JobState.Succeeded, actual: result.State);
        Assert.Null(result.CoverageReportPath);
        Assert.StartsWith(
            expectedStartString: "COVERAGE.md could not be written: ",
            actualString: Assert.Single(result.CoverageErrors),
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ChangedFilesAreCollectedAfterTheStepsAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1, "formatting failed");
        FixedChangedFilesProbe probe = new("src/A.cs");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                ChangedFiles = probe,
            }
        );

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Equal(expected: ["src/A.cs"], actual: result.ChangedFiles, comparer: StringComparer.Ordinal);
    }

    [Fact]
    public async Task WithoutAProbeThereAreNoChangedFilesAsync()
    {
        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Null(result.ChangedFiles);
        Assert.Null(result.Note);
    }

    [Fact]
    public async Task TheDefinitionsNoteIsInTheResultAsync()
    {
        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                Note = "the filter may have been ignored",
            }
        );

        Assert.Equal(expected: "the filter may have been ignored", actual: result.Note);
        Assert.Contains(
            expectedSubstring: "\"note\":\"the filter may have been ignored\"",
            actualString: JsonSerializer.Serialize(value: result, jsonTypeInfo: CoreJsonContext.Default.JobResult),
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AStepKilledWithCode137IsReportedAsOutOfMemoryWithTheBudgetAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 137);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                Resources = new(
                    Workers: 2,
                    MemoryPerWorkerMb: 1536,
                    MemoryLimitMb: 4096,
                    MemoryLimitSource: "cgroup v2"
                ),
            }
        );

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Equal(
            expected: "A step exited with code 137, so it was most likely killed for running out of memory: the memory limit was 4096 MB (from cgroup v2) and it ran 2 worker(s) at 1536 MB each; a larger memoryPerWorkerMb in .ai/commands.json runs fewer workers",
            actual: result.Message
        );
    }

    [Fact]
    public async Task AStepKilledWithCode137WithNoReadableLimitSaysSoAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 137);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                Resources = new(Workers: 8, MemoryPerWorkerMb: 1024, MemoryLimitMb: null, MemoryLimitSource: null),
            }
        );

        Assert.Equal(
            expected: "A step exited with code 137, so it was most likely killed for running out of memory: no memory limit could be read and it ran 8 worker(s) at 1024 MB each; a larger memoryPerWorkerMb in .ai/commands.json runs fewer workers",
            actual: result.Message
        );
    }

    [Fact]
    public async Task AStepKilledWithCode137WithoutABudgetGetsTheGenericMessageAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 137);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Equal(
            expected: "A step exited with code 137, so it was most likely killed for running out of memory",
            actual: result.Message
        );
        Assert.Null(result.Resources);
    }

    [Fact]
    public async Task AnOrdinaryFailureHasNoOutOfMemoryMessageAsync()
    {
        this._launcher.Prints(step: "a", exitCode: 1);

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                Resources = new(
                    Workers: 2,
                    MemoryPerWorkerMb: 1536,
                    MemoryLimitMb: 4096,
                    MemoryLimitSource: "cgroup v2"
                ),
            }
        );

        Assert.Equal(expected: JobState.Failed, actual: result.State);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task TheDefinitionsResourcesAreInTheResultAsync()
    {
        ResourceNote resources = new(
            Workers: 2,
            MemoryPerWorkerMb: 1536,
            MemoryLimitMb: 4096,
            MemoryLimitSource: "cgroup v2"
        );

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            Definition(continueOnFailure: false, parser: null, "a") with
            {
                Resources = resources,
            }
        );

        Assert.Equal(expected: resources, actual: result.Resources);
        Assert.Contains(
            expectedSubstring: "\"resources\":{\"workers\":2,\"memoryPerWorkerMb\":1536,\"memoryLimitMb\":4096,\"memoryLimitSource\":\"cgroup v2\"}",
            actualString: JsonSerializer.Serialize(value: result, jsonTypeInfo: CoreJsonContext.Default.JobResult),
            comparisonType: StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task OldestFinishedJobsAreEvictedAsync()
    {
        await using JobRunner runner = this.CreateRunner(
            JobRunnerSettings.Create(this._logs.Path) with
            {
                MaxRetainedJobs = 2,
            }
        );

        JobResult first = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));
        JobResult second = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));
        JobResult third = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Null(runner.FindStatus(first.Id));
        Assert.NotNull(runner.FindStatus(second.Id));
        Assert.NotNull(runner.FindStatus(third.Id));
        await AssertLogClosedAsync(first.LogPath);
        await AssertLogClosedAsync(third.LogPath);
    }

    [Fact]
    public async Task ANewLogDirectoryIsOwnerOnlyAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = this._logs.Combine("new/logs");

        await using JobRunner runner = this.CreateRunner(JobRunnerSettings.Create(directory));
        _ = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Equal(expected: OWNER_ONLY, actual: File.GetUnixFileMode(directory));
    }

    [Fact]
    public async Task AnExistingLogDirectoryIsTightenedToOwnerOnlyAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = this._logs.Combine("existing");
        _ = Directory.CreateDirectory(
            path: directory,
            unixCreateMode: OWNER_ONLY
                | UnixFileMode.GroupRead
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead
                | UnixFileMode.OtherExecute
        );

        await using JobRunner runner = this.CreateRunner(JobRunnerSettings.Create(directory));
        _ = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        Assert.Equal(expected: OWNER_ONLY, actual: File.GetUnixFileMode(directory));
    }

    [Fact]
    public async Task ALogDirectoryOwnedByAnotherAccountStillRunsTheJobAsync()
    {
        const string sharedDirectory = "/tmp";

        if (OperatingSystem.IsWindows() || !Directory.Exists(sharedDirectory))
        {
            return;
        }

        UnixFileMode before = File.GetUnixFileMode(sharedDirectory);

        try
        {
            // Setting the mode it already has changes nothing, and only fails when this account does not own it
            File.SetUnixFileMode(path: sharedDirectory, mode: before);

            return;
        }
        catch (UnauthorizedAccessException)
        {
            // Not the owner, so the runner cannot tighten it either
        }

        await using JobRunner runner = this.CreateRunner(JobRunnerSettings.Create(sharedDirectory));
        JobResult result = await this.RunAsync(runner: runner, Definition(continueOnFailure: false, parser: null, "a"));

        try
        {
            Assert.Equal(expected: JobState.Succeeded, actual: result.State);
            Assert.Equal(expected: before, actual: File.GetUnixFileMode(sharedDirectory));
        }
        finally
        {
            File.Delete(result.LogPath);
        }
    }

    [Fact]
    public async Task AWaitThatRunsOutLeavesTheJobRunningAsync()
    {
        BlockingProcessLauncher launcher = new();
        await using JobRunner runner = this.CreateRunner(launcher: launcher);
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a"));
        _ = await launcher.WaitForStepAsync(this.CancellationToken());

        Task<bool> wait = runner
            .WaitForCompletionAsync(
                id: started.Id,
                maxWait: TimeSpan.FromSeconds(10),
                cancellationToken: this.CancellationToken()
            )
            .AsTask();
        Assert.False(condition: wait.IsCompleted, userMessage: "The wait should last until its deadline");

        this._time.Advance(TimeSpan.FromSeconds(10));

        Assert.False(condition: await wait, userMessage: "The job was still running when the wait ran out");
        Assert.Equal(expected: JobState.Running, actual: runner.FindStatus(started.Id)?.State);

        launcher.Release();
        Assert.True(
            condition: await runner.WaitForCompletionAsync(
                id: started.Id,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            ),
            userMessage: "The job should finish once released"
        );
        Assert.Equal(expected: JobState.Succeeded, actual: runner.FindStatus(started.Id)?.State);
    }

    [Fact]
    public async Task WaitingForAnUnknownJobReturnsAtOnceAsync()
    {
        await using JobRunner runner = this.CreateRunner();

        bool completed = await runner.WaitForCompletionAsync(
            id: "missing",
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        bool changed = await runner.WaitForChangeAsync(
            id: "missing",
            stepsCompleted: 0,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );

        Assert.False(condition: completed, userMessage: "An unknown job never finishes");
        Assert.False(condition: changed, userMessage: "An unknown job never finishes");
    }

    [Fact]
    public async Task ACancelledWaitThrowsAndLeavesTheJobRunningAsync()
    {
        BlockingProcessLauncher launcher = new();
        await using JobRunner runner = this.CreateRunner(launcher: launcher);
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a"));
        _ = await launcher.WaitForStepAsync(this.CancellationToken());

        using CancellationTokenSource caller = new();

        // Cancelled after the wait has begun, as when a client gives up on a job_result that is still waiting
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            Task<bool> wait = runner
                .WaitForChangeAsync(
                    id: started.Id,
                    stepsCompleted: 0,
                    maxWait: Timeout.InfiniteTimeSpan,
                    cancellationToken: caller.Token
                )
                .AsTask();
            await caller.CancelAsync();
            _ = await wait;
        });
        Assert.Equal(expected: JobState.Running, actual: runner.FindStatus(started.Id)?.State);

        launcher.Release();
        Assert.True(
            condition: await runner.WaitForCompletionAsync(
                id: started.Id,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            ),
            userMessage: "The job should still finish after a caller gave up waiting for it"
        );
        Assert.Equal(expected: JobState.Succeeded, actual: runner.FindStatus(started.Id)?.State);
    }

    [Fact]
    public async Task ShuttingDownEndsAnOpenWaitAsync()
    {
        BlockingProcessLauncher launcher = new();
        JobRunner runner = this.CreateRunner(launcher: launcher);
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a"));
        _ = await launcher.WaitForStepAsync(this.CancellationToken());

        Task<bool> wait = runner
            .WaitForChangeAsync(
                id: started.Id,
                stepsCompleted: 0,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            )
            .AsTask();
        Assert.False(condition: wait.IsCompleted, userMessage: "The wait should be open while the step runs");

        await runner.DisposeAsync();

        // Shutting down is not the caller giving up, so the wait ends without an error
        _ = await wait;

        // A wait that starts after shutdown has nothing left to wait for, so it answers at once
        Assert.True(
            condition: await runner.WaitForChangeAsync(
                id: started.Id,
                stepsCompleted: 0,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            ),
            userMessage: "A wait after shutdown should answer at once"
        );
    }

    [Fact]
    public async Task AFinishedStepEndsAWaitForChangeAsync()
    {
        BlockingProcessLauncher launcher = new();
        await using JobRunner runner = this.CreateRunner(launcher: launcher);
        JobStatus started = await runner.StartAsync(Definition(continueOnFailure: false, parser: null, "a", "b"));
        Assert.Equal(expected: "a", actual: await launcher.WaitForStepAsync(this.CancellationToken()));

        Task<bool> wait = runner
            .WaitForChangeAsync(
                id: started.Id,
                stepsCompleted: 0,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            )
            .AsTask();
        Assert.False(condition: wait.IsCompleted, userMessage: "Nothing has changed while the first step runs");

        launcher.Release();

        Assert.False(condition: await wait, userMessage: "The job is still running its second step");
        Assert.Equal(expected: 1, actual: runner.FindStatus(started.Id)?.StepsCompleted);
        Assert.Equal(expected: "b", actual: await launcher.WaitForStepAsync(this.CancellationToken()));

        bool stale = await runner.WaitForChangeAsync(
            id: started.Id,
            stepsCompleted: 0,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        Assert.False(condition: stale, userMessage: "A caller behind the job returns at once while it still runs");

        launcher.Release();
        Assert.True(
            condition: await runner.WaitForCompletionAsync(
                id: started.Id,
                maxWait: Timeout.InfiniteTimeSpan,
                cancellationToken: this.CancellationToken()
            ),
            userMessage: "The job should finish once both steps are released"
        );

        bool finished = await runner.WaitForChangeAsync(
            id: started.Id,
            stepsCompleted: 2,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        Assert.True(condition: finished, userMessage: "A finished job returns at once");
    }

    private static async ValueTask AssertLogClosedAsync(string logPath)
    {
        // While the server holds the log open it keeps a shared lock on it, so only a closed log opens exclusively
        await using FileStream exclusive = OpenExclusively(logPath);
        Assert.True(condition: exclusive.CanWrite, userMessage: "The closed log should open exclusively for writing");
    }

    private static void AssertLogOpen(string logPath)
    {
        Assert.Throws<IOException>(() => OpenExclusively(logPath));
    }

    private static FileStream OpenExclusively(string logPath)
    {
        return new(
            path: logPath,
            options: new()
            {
                Mode = FileMode.Open,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            }
        );
    }

    private JobRunner CreateRunner(JobRunnerSettings? settings = null, IProcessLauncher? launcher = null)
    {
        return new(
            launcher: launcher ?? this._launcher,
            masker: new OutputMasker(new Dictionary<string, string>(StringComparer.Ordinal)),
            settings: settings ?? JobRunnerSettings.Create(this._logs.Path),
            timeProvider: this._time
        );
    }

    private async ValueTask<JobResult> RunAsync(JobRunner runner, JobDefinition definition)
    {
        JobStatus status = await runner.StartAsync(definition);
        bool finished = await runner.WaitForCompletionAsync(
            id: status.Id,
            maxWait: Timeout.InfiniteTimeSpan,
            cancellationToken: this.CancellationToken()
        );
        Assert.True(condition: finished, userMessage: "An unbounded wait should only return once the job has finished");

        return runner.FindResult(status.Id) ?? throw new InvalidOperationException("The job vanished");
    }

    [Fact]
    public async Task ANodeCoverageRunWritesTheNodeSectionAndKeepsDotnetAsync()
    {
        this._time.SetUtcNow(
            new(year: 2026, month: 11, day: 16, hour: 9, minute: 30, second: 0, offset: TimeSpan.Zero)
        );
        string report = await this._logs.WriteAsync(
            relative: "COVERAGE.md",
            content: "# Coverage\n\n## .NET\n\nkept\n\n---\n\nCaptured at commit `old` on 2026-01-01.\n",
            cancellationToken: this.CancellationToken()
        );

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            definition: await this.ReportDefinitionAsync(report) with
            {
                CoverageLanguage = CoverageLanguage.Node,
            }
        );

        Assert.Empty(result.CoverageErrors);
        Assert.Equal(
            expected: "# Coverage\n\n## .NET\n\nkept\n\n## Node\n\n| Package | Line Coverage | Covered | Coverable |\n| --- | --- | --- | --- |\n| Example.Core | 60.0% | 3 | 5 |\n| **Overall (Node)** | **60.0%** | **3** | **5** |\n\n---\n\nCaptured at commit `abc` on 2026-11-16.\n",
            actual: await File.ReadAllTextAsync(path: report, cancellationToken: this.CancellationToken())
        );
    }

    [Fact]
    public async Task ANamedCoverageFileIsReportedAsItsComponentAsync()
    {
        string web = await this._logs.WriteAsync(
            relative: "packages/web/coverage/cobertura-coverage.xml",
            content: CoberturaSamples.VITEST,
            cancellationToken: this.CancellationToken()
        );
        string missing = Path.Combine(path1: this._logs.Path, path2: "packages/core/coverage/cobertura-coverage.xml");

        await using JobRunner runner = this.CreateRunner();
        JobResult result = await this.RunAsync(
            runner: runner,
            definition: Definition(continueOnFailure: true, parser: null, "a") with
            {
                CoverageFiles = [web, missing],
                HeadSha = "abc",
                CoverageComponents = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [web] = "@example/web",
                    [missing] = "@example/core",
                },
            }
        );

        Assert.NotNull(result.Coverage);
        Assert.Equal(expected: new("@example/web", 4, 5, 80d), actual: Assert.Single(result.Coverage.Assemblies));
        Assert.Equal(
            expected: ["No coverage file was produced: @example/core (cobertura-coverage.xml)"],
            actual: result.CoverageErrors,
            comparer: StringComparer.Ordinal
        );
    }

    private async ValueTask<JobDefinition> ReportDefinitionAsync(string report)
    {
        string coverage = await this._logs.WriteAsync(
            relative: "coverage/Example.Core.coverage.cobertura.xml",
            content: CoberturaSamples.ONE_PACKAGE,
            cancellationToken: this.CancellationToken()
        );

        return Definition(continueOnFailure: true, parser: null, "a") with
        {
            CoverageFiles = [coverage],
            HeadSha = "abc",
            CoverageReportPath = report,
        };
    }

    private static JobDefinition Definition(bool continueOnFailure, ITestOutputParser? parser, params string[] steps)
    {
        List<ProcessStep> processSteps = [];

        foreach (string step in steps)
        {
            processSteps.Add(
                new(
                    Name: step,
                    FileName: "dotnet",
                    Arguments: [step, "--flag"],
                    WorkingDirectory: "/",
                    Environment: new Dictionary<string, string>(StringComparer.Ordinal)
                )
            );
        }

        return new(
            Kind: "test",
            Steps: processSteps,
            Timeout: JobTimeout,
            ContinueOnFailure: continueOnFailure,
            TestParser: parser,
            CoverageFiles: [],
            HeadSha: null
        );
    }

    private sealed class LateOutputLauncher : IProcessLauncher
    {
        private Func<string, ValueTask>? _onOutputLine;

        public ValueTask<int> RunAsync(
            ProcessStep step,
            Func<string, ValueTask> onOutputLine,
            CancellationToken cancellationToken
        )
        {
            this._onOutputLine = onOutputLine;

            return ValueTask.FromResult(0);
        }

        public ValueTask WriteLateAsync(string line)
        {
            Func<string, ValueTask> onOutputLine = this._onOutputLine
                ?? throw new InvalidOperationException("The step never ran");

            return onOutputLine(line);
        }
    }

    private sealed class ThrowingLauncher : IProcessLauncher
    {
        public ValueTask<int> RunAsync(
            ProcessStep step,
            Func<string, ValueTask> onOutputLine,
            CancellationToken cancellationToken
        )
        {
            throw new Win32Exception("No such file or directory");
        }
    }
}
