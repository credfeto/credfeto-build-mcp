using System;
using System.Collections.Generic;
using System.Diagnostics;
using Credfeto.Build.Core.Coverage;

namespace Credfeto.Build.Core.Jobs;

[DebuggerDisplay("Kind={Kind}, Steps={Steps.Count}, Timeout={Timeout}")]
public sealed record JobDefinition(
    string Kind,
    IReadOnlyList<ProcessStep> Steps,
    TimeSpan Timeout,
    bool ContinueOnFailure,
    ITestOutputParser? TestParser,
    IReadOnlyList<string> CoverageFiles,
    string? HeadSha
)
{
    public IChangedFilesProbe? ChangedFiles { get; init; }

    // Told to the caller with the job's result, for what the tool knew when it started the job but could not act on
    public string? Note { get; init; }

    // Where a coverage run of every project or package writes its section; null for a job that writes no report
    public string? CoverageReportPath { get; init; }

    // When set, the one project or package a coverage run measured: its figures are only reported with the job's
    // result, because a single component's run cannot stand for the whole section of COVERAGE.md
    public string? CoverageMeasuredOnly { get; init; }

    // The COVERAGE.md section a coverage report replaces
    public CoverageLanguage CoverageLanguage { get; init; } = CoverageLanguage.Dotnet;

    // When set, the component a coverage file's figures are reported as, keyed by the file's path; a file it does
    // not name keeps its own Cobertura package names
    public IReadOnlyDictionary<string, string>? CoverageComponents { get; init; }

    // When set, the directory (relative to the report's own root) a coverage file's lines are limited to, keyed by the
    // file's path: a root script run for one workspace also reports the other workspaces' files it loaded
    public IReadOnlyDictionary<string, string>? CoverageComponentDirectories { get; init; }

    // When set, how a coverage file's lines are split into components by directory, keyed by the file's path: an
    // install root's script reports every file its configuration covers, workspaces and shared directories alike.
    // Takes the place of the file's component and directory
    public IReadOnlyDictionary<string, IReadOnlyList<CoverageRoute>>? CoverageComponentRoutes { get; init; }

    // The memory limit and worker count the tool chose the job's arguments by, reported with its result
    public ResourceNote? Resources { get; init; }
}
