using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;

namespace Credfeto.Build.Core.Jobs.Services;

internal sealed class RunningJob : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly List<StepResult> _steps = [];
    private readonly TimeProvider _timeProvider;
    private readonly long _started;
    private long? _finished;
    private int _currentStep = -1;
    private JobState _state = JobState.Running;
    private CoverageSummary? _coverage;
    private IReadOnlyList<string> _coverageErrors = [];
    private string? _message;
    private IReadOnlyList<string>? _changedFiles;
    private string? _coverageReportPath;
    private string? _coverageReportNote;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RunningJob(
        string id,
        long sequence,
        JobDefinition definition,
        string logPath,
        JobOutputCapture capture,
        CancellationTokenSource timeout,
        CancellationTokenSource cancellation,
        TimeProvider timeProvider
    )
    {
        this.Id = id;
        this.Sequence = sequence;
        this.Definition = definition;
        this.LogPath = logPath;
        this.Capture = capture;
        this.Timeout = timeout;
        this.Cancellation = cancellation;
        this._timeProvider = timeProvider;
        this._started = timeProvider.GetTimestamp();
        this.StartedAt = timeProvider.GetUtcNow();
    }

    public string Id { get; }

    public DateTimeOffset StartedAt { get; }

    public long Sequence { get; }

    public JobDefinition Definition { get; }

    public string LogPath { get; }

    public JobOutputCapture Capture { get; }

    public CancellationTokenSource Timeout { get; }

    public CancellationTokenSource Cancellation { get; }

    public Task Completion { get; set; } = Task.CompletedTask;

    public bool IsRunning
    {
        get
        {
            lock (this._lock)
            {
                return this._state == JobState.Running;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        this.Timeout.Dispose();
        this.Cancellation.Dispose();

        return this.Capture.DisposeAsync();
    }

    public Task WaitAsync(TimeSpan timeout)
    {
        // Used only while shutting down, where the bound is the timeout itself
        return this.Completion.WaitAsync(timeout: timeout, cancellationToken: CancellationToken.None);
    }

    // Completes as soon as the job has moved on from what the caller last saw: a step finished or the job ended
    public Task WaitForChangeAsync(int stepsCompleted)
    {
        lock (this._lock)
        {
            return this._state != JobState.Running || this._steps.Count != stepsCompleted
                ? Task.CompletedTask
                : this._changed.Task;
        }
    }

    public void BeginStep(int index)
    {
        lock (this._lock)
        {
            this._currentStep = index;
            this.SignalChange();
        }
    }

    public void CompleteStep(StepResult result)
    {
        lock (this._lock)
        {
            this._steps.Add(result);
            this.SignalChange();
        }
    }

    public bool AnyStepExitedWith(int exitCode)
    {
        lock (this._lock)
        {
            return this._steps.Exists(step => step.ExitCode == exitCode);
        }
    }

    public void SetCoverage(CoverageSummary? coverage, IReadOnlyList<string> errors)
    {
        lock (this._lock)
        {
            this._coverage = coverage;
            this._coverageErrors = errors;
        }
    }

    public void AddCoverageError(string error)
    {
        lock (this._lock)
        {
            this._coverageErrors = [.. this._coverageErrors, error];
        }
    }

    public void SetCoverageReport(string path, string? note)
    {
        lock (this._lock)
        {
            this._coverageReportPath = path;
            this._coverageReportNote = note;
        }
    }

    public void SetChangedFiles(IReadOnlyList<string> changedFiles)
    {
        lock (this._lock)
        {
            this._changedFiles = changedFiles;
        }
    }

    public async ValueTask FinishAsync(JobState state, string? message)
    {
        try
        {
            // Closed before the job reads as finished, so whoever sees it finish finds the whole log and no handle on it
            await this.Capture.CloseAsync();
        }
        finally
        {
            // Even a log that fails to close still ends the job, so it can never block the next one
            this.RecordEnd(state: state, message: message);
        }
    }

    public JobStatus Status()
    {
        lock (this._lock)
        {
            string? current =
                this._state == JobState.Running && this._currentStep >= 0
                    ? this.Definition.Steps[this._currentStep].Name
                    : null;

            return new(
                Id: this.Id,
                Kind: this.Definition.Kind,
                State: this._state,
                DurationSeconds: this.Elapsed(),
                StepsCompleted: this._steps.Count,
                StepCount: this.Definition.Steps.Count,
                CurrentStep: current,
                LogPath: this.LogPath
            );
        }
    }

    public JobResult Result(int maxFailedTests)
    {
        ITestOutputParser? parser = this.Definition.TestParser;
        IReadOnlyList<string> tail = this.Capture.Tail();

        lock (this._lock)
        {
            IReadOnlyList<string> failed = parser is null ? [] : Limit(values: parser.FailedTests, max: maxFailedTests);

            return new(
                Id: this.Id,
                Kind: this.Definition.Kind,
                State: this._state,
                DurationSeconds: this.Elapsed(),
                LogPath: this.LogPath,
                Steps: [.. this._steps],
                Tests: parser?.Counts,
                FailedTests: failed,
                OutputTail: tail,
                Coverage: this._coverage,
                CoverageMarkdown: this._coverage is null
                    ? null
                    : CoverageMarkdown.Format(summary: this._coverage, headSha: this.Definition.HeadSha),
                CoverageErrors: this._coverageErrors,
                HeadSha: this.Definition.HeadSha,
                Message: this._message,
                ChangedFiles: this._changedFiles,
                CoverageReportPath: this._coverageReportPath,
                CoverageReportNote: this._coverageReportNote
            )
            {
                Note = this.Definition.Note,
                Resources = this.Definition.Resources,
            };
        }
    }

    private static IReadOnlyList<string> Limit(IReadOnlyList<string> values, int max)
    {
        return values.Count <= max ? [.. values] : [.. values.Take(max)];
    }

    private double Elapsed()
    {
        TimeSpan elapsed = this._finished is { } finished
            ? this._timeProvider.GetElapsedTime(startingTimestamp: this._started, endingTimestamp: finished)
            : this._timeProvider.GetElapsedTime(this._started);

        return Math.Round(value: elapsed.TotalSeconds, digits: 1);
    }

    private void RecordEnd(JobState state, string? message)
    {
        lock (this._lock)
        {
            if (this._state != JobState.Running)
            {
                return;
            }

            this._state = state;
            this._message = message;
            this._finished = this._timeProvider.GetTimestamp();
            this.SignalChange();
        }
    }

    // Called under the lock; each waiter holds the signal it was handed, so a fresh one is in place before the old one fires
    private void SignalChange()
    {
        TaskCompletionSource changed = this._changed;
        this._changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.SetResult();
    }
}
