using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Coverage.Exceptions;
using Credfeto.Build.Core.Jobs.Exceptions;
using Credfeto.Build.Core.Overrides;

namespace Credfeto.Build.Core.Jobs.Services;

public sealed class JobRunner : IJobRunner, IAsyncDisposable
{
    private const int KILLED_EXIT_CODE = 137;

    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, RunningJob> _jobs = [with(StringComparer.Ordinal)];
    private readonly IProcessLauncher _launcher;
    private readonly Lock _lock = new();
    private readonly IOutputMasker _masker;
    private readonly JobRunnerSettings _settings;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TimeProvider _timeProvider;
    private long _sequence;

    public JobRunner(
        IProcessLauncher launcher,
        IOutputMasker masker,
        JobRunnerSettings settings,
        TimeProvider timeProvider
    )
    {
        this._launcher = launcher;
        this._masker = masker;
        this._settings = settings;
        this._timeProvider = timeProvider;
    }

    public async ValueTask DisposeAsync()
    {
        await this._shutdown.CancelAsync();

        foreach (RunningJob job in this.Snapshot())
        {
            // Every job records its own end state, so a fault or a slow kill here has nothing left to report
            await job.WaitAsync(ShutdownWait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await job.DisposeAsync();
        }

        this._shutdown.Dispose();
    }

    public async ValueTask<JobStatus> StartAsync(JobDefinition definition)
    {
        RunningJob job;
        RunningJob[] evicted;

        lock (this._lock)
        {
            RunningJob? running = this._jobs.Values.FirstOrDefault(static existing => existing.IsRunning);

            if (running is not null)
            {
                throw new JobAlreadyRunningException(Refusal(running));
            }

            evicted = this.EvictFinishedJobs();
            job = this.CreateJob(definition);
            this._jobs.Add(key: job.Id, value: job);
            job.Completion = this.ExecuteAsync(job);
        }

        foreach (RunningJob old in evicted)
        {
            await old.DisposeAsync();
        }

        return job.Status();
    }

    private static string Refusal(RunningJob running)
    {
        string started = running.StartedAt.UtcDateTime.ToString(
            format: "yyyy-MM-dd'T'HH:mm:ss'Z'",
            provider: CultureInfo.InvariantCulture
        );

        return "Job "
            + running.Id
            + " ("
            + running.Definition.Kind
            + ", started "
            + started
            + ") is still running; call job_result with id "
            + running.Id
            + " and wait_seconds to wait for it, then start this one.";
    }

    public JobStatus? FindStatus(string id)
    {
        return this.Find(id)?.Status();
    }

    public JobResult? FindResult(string id)
    {
        return this.Find(id)?.Result(this._settings.MaxFailedTests);
    }

    public async ValueTask<bool> WaitForCompletionAsync(
        string id,
        TimeSpan maxWait,
        CancellationToken cancellationToken
    )
    {
        RunningJob? job = this.Find(id);

        if (job is null)
        {
            return false;
        }

        await this.WaitBoundedAsync(signal: job.Completion, maxWait: maxWait, cancellationToken: cancellationToken);

        return job.Completion.IsCompleted;
    }

    public async ValueTask<bool> WaitForChangeAsync(
        string id,
        int stepsCompleted,
        TimeSpan maxWait,
        CancellationToken cancellationToken
    )
    {
        RunningJob? job = this.Find(id);

        if (job is null)
        {
            return false;
        }

        await this.WaitBoundedAsync(
            signal: job.WaitForChangeAsync(stepsCompleted),
            maxWait: maxWait,
            cancellationToken: cancellationToken
        );

        return !job.IsRunning || this._shutdown.IsCancellationRequested;
    }

    private async ValueTask WaitBoundedAsync(Task signal, TimeSpan maxWait, CancellationToken cancellationToken)
    {
        if (this._shutdown.IsCancellationRequested)
        {
            // Nothing more will happen worth waiting for, and the shutdown token may already be disposed
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
            token1: cancellationToken,
            token2: this._shutdown.Token
        );

        // Running out of time or the server shutting down just ends the wait; only the caller giving up is an error.
        // Abandoning the wait never touches the job itself
        await signal
            .WaitAsync(timeout: maxWait, timeProvider: this._timeProvider, cancellationToken: linked.Token)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private RunningJob? Find(string id)
    {
        lock (this._lock)
        {
            return this._jobs.GetValueOrDefault(id);
        }
    }

    private RunningJob[] Snapshot()
    {
        lock (this._lock)
        {
            return [.. this._jobs.Values];
        }
    }

    private RunningJob CreateJob(JobDefinition definition)
    {
        string id = Guid.NewGuid().ToString(format: "N", provider: CultureInfo.InvariantCulture);
        string logPath = Path.Combine(path1: this._settings.LogDirectory, path2: id + ".log");
        CreateLogDirectory(this._settings.LogDirectory);

        JobOutputCapture capture = new(
            logPath: logPath,
            masker: this._masker,
            parser: definition.TestParser,
            settings: this._settings
        );

        // Created before the job starts, so the timeout runs from the moment the job is accepted
        CancellationTokenSource timeout = new(delay: definition.Timeout, timeProvider: this._timeProvider);
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            token1: timeout.Token,
            token2: this._shutdown.Token
        );

        this._sequence++;

        return new(
            id: id,
            sequence: this._sequence,
            definition: definition,
            logPath: logPath,
            capture: capture,
            timeout: timeout,
            cancellation: cancellation,
            timeProvider: this._timeProvider
        );
    }

    private async Task ExecuteAsync(RunningJob job)
    {
        // Leave the caller's lock before any step runs
        await Task.Yield();

        try
        {
            bool failed = await this.RunStepsAsync(job);
            CoverageSummary? measured = await CollectCoverageAsync(job: job, cancellationToken: job.Cancellation.Token);
            await this.WriteCoverageReportAsync(
                job: job,
                failed: failed,
                measured: measured,
                cancellationToken: job.Cancellation.Token
            );
            await CollectChangedFilesAsync(job: job, cancellationToken: job.Cancellation.Token);
            await job.FinishAsync(
                state: failed ? JobState.Failed : JobState.Succeeded,
                message: failed ? FailureMessage(job) : null
            );
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            await EndCancelledAsync(job);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            await job.Capture.WriteHeaderAsync("[job failed to run: " + exception.Message + "]");
            await job.FinishAsync(
                state: JobState.Failed,
                message: "A process could not be started: " + exception.Message
            );
        }
        finally
        {
            // Anything unexpected still ends the job, so it can never block the next one
            await job.FinishAsync(state: JobState.Failed, message: "The job ended unexpectedly");
        }
    }

    // 137 is 128 + SIGKILL, which is what the kernel's out-of-memory killer sends; nothing else in a test run sends it
    private static string? FailureMessage(RunningJob job)
    {
        if (!job.AnyStepExitedWith(KILLED_EXIT_CODE))
        {
            return null;
        }

        const string killed = "A step exited with code 137, so it was most likely killed for running out of memory";

        if (job.Definition.Resources is not { } resources)
        {
            return killed;
        }

        string limit = resources.MemoryLimitMb is { } megabytes
            ? "the memory limit was "
                + megabytes.ToString(CultureInfo.InvariantCulture)
                + " MB (from "
                + resources.MemoryLimitSource
                + ")"
            : "no memory limit could be read";
        string workers = resources.Workers.ToString(CultureInfo.InvariantCulture);
        string budget = resources.MemoryPerWorkerMb.ToString(CultureInfo.InvariantCulture);

        return killed
            + ": "
            + limit
            + " and it ran "
            + workers
            + " worker(s) at "
            + budget
            + " MB each; a larger memoryPerWorkerMb in "
            + OverridesLoader.RELATIVE_PATH
            + " runs fewer workers";
    }

    private static async ValueTask EndCancelledAsync(RunningJob job)
    {
        if (job.Timeout.IsCancellationRequested)
        {
            string minutes = job.Definition.Timeout.TotalMinutes.ToString(provider: CultureInfo.InvariantCulture);
            await job.Capture.WriteHeaderAsync("[job timed out]");
            await job.FinishAsync(
                state: JobState.TimedOut,
                message: "The job exceeded its timeout of " + minutes + " minutes and was killed"
            );

            return;
        }

        await job.Capture.WriteHeaderAsync("[job cancelled]");
        await job.FinishAsync(state: JobState.Cancelled, message: "The server shut down while the job was running");
    }

    private async ValueTask<bool> RunStepsAsync(RunningJob job)
    {
        bool failed = false;
        bool stopped = false;
        CancellationToken cancellationToken = job.Cancellation.Token;

        for (int index = 0; index < job.Definition.Steps.Count; index++)
        {
            if (stopped)
            {
                break;
            }

            ProcessStep step = job.Definition.Steps[index];
            job.BeginStep(index);
            await job.Capture.WriteHeaderAsync("$ " + step.CommandLine);

            long started = this._timeProvider.GetTimestamp();
            int exitCode = await this._launcher.RunAsync(
                step: step,
                onOutputLine: job.Capture.WriteLineAsync,
                cancellationToken: cancellationToken
            );
            double duration = Math.Round(value: this._timeProvider.GetElapsedTime(started).TotalSeconds, digits: 1);

            await job.Capture.WriteHeaderAsync("[exit code " + exitCode.ToString(CultureInfo.InvariantCulture) + "]");
            job.CompleteStep(
                new(Name: step.Name, CommandLine: step.CommandLine, ExitCode: exitCode, DurationSeconds: duration)
            );

            if (step.MoveFileAfter is { } move)
            {
                await MoveFileAsync(job: job, move: move);
            }

            bool stepFailed = exitCode != 0;
            failed |= stepFailed;

            // A failed prerequisite (restore, build) ends even a job that continues on failure, so a later
            // step never runs against stale outputs
            stopped = stepFailed && (step.StopJobOnFailure || !job.Definition.ContinueOnFailure);
        }

        return failed;
    }

    // A step that wrote nothing (killed, or failed before reporting) leaves nothing to move, and the missing file is
    // reported when coverage is read
    private static async ValueTask MoveFileAsync(RunningJob job, StepFileMove move)
    {
        if (!File.Exists(move.Source))
        {
            return;
        }

        try
        {
            if (Path.GetDirectoryName(move.Destination) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            File.Move(sourceFileName: move.Source, destFileName: move.Destination, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await job.Capture.WriteHeaderAsync(
                "[could not move " + move.Source + " to " + move.Destination + ": " + exception.Message + "]"
            );
        }
    }

    private static async ValueTask<CoverageSummary?> CollectCoverageAsync(
        RunningJob job,
        CancellationToken cancellationToken
    )
    {
        if (job.Definition.CoverageFiles.Count == 0)
        {
            return null;
        }

        List<CoberturaReport> reports = [];
        List<string> errors = [];

        foreach (string file in job.Definition.CoverageFiles)
        {
            if (!File.Exists(file))
            {
                errors.Add("No coverage file was produced: " + Describe(definition: job.Definition, file: file));

                continue;
            }

            try
            {
                CoberturaReport report = await CoberturaParser.ParseFileAsync(
                    path: file,
                    cancellationToken: cancellationToken
                );
                reports.Add(Component(definition: job.Definition, file: file, report: report));
            }
            catch (Exception exception) when (exception is InvalidCoberturaException or IOException)
            {
                errors.Add(Describe(definition: job.Definition, file: file) + ": " + exception.Message);
            }
        }

        CoverageSummary? coverage = reports.Count == 0 ? null : CoverageAggregator.Combine(reports);
        job.SetCoverage(coverage: coverage, errors: errors);

        // Only a measurement of every project is complete; a partial one would understate the overall figure
        return errors.Count == 0 ? coverage : null;
    }

    // Every Node package's report has the same file name, so a file a component is named for is described by that
    private static string Describe(JobDefinition definition, string file)
    {
        return
            definition.CoverageComponents is { } components
            && components.TryGetValue(key: file, value: out string? component)
            ? component + " (" + Path.GetFileName(file) + ")"
            : Path.GetFileName(file);
    }

    private static CoberturaReport Component(JobDefinition definition, string file, CoberturaReport report)
    {
        if (
            definition.CoverageComponentRoutes is { } routes
            && routes.TryGetValue(key: file, value: out IReadOnlyList<CoverageRoute>? fileRoutes)
        )
        {
            return report.Routed(fileRoutes);
        }

        CoberturaReport limited =
            definition.CoverageComponentDirectories is { } directories
            && directories.TryGetValue(key: file, value: out string? directory)
                ? report.Within(directory)
                : report;

        return
            definition.CoverageComponents is { } components
            && components.TryGetValue(key: file, value: out string? component)
            ? limited.AsComponent(component)
            : limited;
    }

    private async ValueTask WriteCoverageReportAsync(
        RunningJob job,
        bool failed,
        CoverageSummary? measured,
        CancellationToken cancellationToken
    )
    {
        if (job.Definition.CoverageReportPath is not { } path)
        {
            return;
        }

        if (failed)
        {
            NotWritten(job: job, reason: "a test run failed");

            return;
        }

        if (measured is null)
        {
            NotWritten(job: job, reason: "the coverage measurement is incomplete");

            return;
        }

        if (job.Definition.HeadSha is not { } headSha)
        {
            NotWritten(job: job, reason: "the commit being measured could not be read");

            return;
        }

        try
        {
            if (job.Definition.CoverageReportComponent is { } component)
            {
                await this.UpdateCoverageRowAsync(
                    job: job,
                    path: path,
                    component: component,
                    measured: measured,
                    headSha: headSha,
                    cancellationToken: cancellationToken
                );

                return;
            }

            CoverageLanguage language = job.Definition.CoverageLanguage;
            await CoverageFile.WriteSectionAsync(
                path: path,
                language: language,
                section: CoverageMarkdown.FormatSection(summary: measured, language: language),
                headSha: headSha,
                capturedOn: this.CapturedOn(),
                timeProvider: this._timeProvider,
                cancellationToken: cancellationToken
            );
            job.SetCoverageReport(path: path, note: null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            job.AddCoverageError(CoverageFile.FILE_NAME + " could not be written: " + exception.Message);
        }
    }

    // A run of one project or package replaces only its own row, and sums Overall again only when every row has its
    // line counts; the job result says what was done and why
    private async ValueTask UpdateCoverageRowAsync(
        RunningJob job,
        string path,
        string component,
        CoverageSummary measured,
        string headSha,
        CancellationToken cancellationToken
    )
    {
        CoverageLanguage language = job.Definition.CoverageLanguage;
        AssemblyCoverage? row = measured.Assemblies.FirstOrDefault(assembly =>
            StringComparer.Ordinal.Equals(x: assembly.Name, y: component)
        );

        if (row is null)
        {
            NotWritten(job: job, reason: "the run measured no lines of " + component);

            return;
        }

        CoverageRowUpdate update = await CoverageFile.UpdateRowAsync(
            path: path,
            language: language,
            row: CoverageRow.Measured(name: row.Name, covered: row.LinesCovered, coverable: row.LinesValid),
            removed: job.Definition.CoverageReportRemovedComponents,
            headSha: headSha,
            capturedOn: this.CapturedOn(),
            timeProvider: this._timeProvider,
            cancellationToken: cancellationToken
        );

        if (RowNote(update: update, component: component, language: language) is { } note)
        {
            job.SetCoverageReport(path: path, note: note);

            return;
        }

        NotWritten(
            job: job,
            reason: "it has no "
                + language.Heading
                + " coverage table to update a row of; a full coverage run writes the whole section"
        );
    }

    // What a row update did, or null when it wrote nothing
    private static string? RowNote(CoverageRowUpdate update, string component, CoverageLanguage language)
    {
        return update.Outcome switch
        {
            CoverageRowOutcome.OverallRecomputed => "Updated the "
                + component
                + " row and recomputed "
                + language.OverallLabel
                + " from the line counts of every row",
            CoverageRowOutcome.OverallUnchanged => "Updated the "
                + component
                + " row but left "
                + language.OverallLabel
                + " unchanged, because these rows have no line counts to sum (they were written before "
                + CoverageFile.FILE_NAME
                + " recorded them): "
                + string.Join(separator: ", ", values: update.RowsWithoutCounts)
                + ". The next full coverage run fills them in",
            _ => null,
        };
    }

    private DateOnly CapturedOn()
    {
        return DateOnly.FromDateTime(this._timeProvider.GetUtcNow().UtcDateTime);
    }

    private static void NotWritten(RunningJob job, string reason)
    {
        job.AddCoverageError(CoverageFile.FILE_NAME + " was not written because " + reason);
    }

    private static async ValueTask CollectChangedFilesAsync(RunningJob job, CancellationToken cancellationToken)
    {
        if (job.Definition.ChangedFiles is not { } probe)
        {
            return;
        }

        job.SetChangedFiles(await probe.CollectAsync(cancellationToken));
    }

    private RunningJob[] EvictFinishedJobs()
    {
        int excess = this._jobs.Count - this._settings.MaxRetainedJobs + 1;

        if (excess <= 0)
        {
            return [];
        }

        // Oldest finished jobs go first; a running job is never evicted. Their log files stay on disk
        RunningJob[] evicted =
        [
            .. this._jobs.Values.Where(static job => !job.IsRunning).OrderBy(static job => job.Sequence).Take(excess),
        ];

        foreach (RunningJob job in evicted)
        {
            _ = this._jobs.Remove(job.Id);
        }

        return evicted;
    }

    private static void CreateLogDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(directory);

            return;
        }

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        _ = Directory.CreateDirectory(path: directory, unixCreateMode: ownerOnly);

        // The create mode only applies to a folder that did not exist, so one left behind by an older, more
        // permissive version is tightened here
        try
        {
            File.SetUnixFileMode(path: directory, mode: ownerOnly);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Only the owner can change a folder's mode, so a configured log folder owned by another account (a shared
            // or root-owned one) keeps the permissions it has rather than stopping every job from starting
        }
    }
}
