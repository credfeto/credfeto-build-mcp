using System.Collections.Generic;
using System.Diagnostics;
using Credfeto.Build.Core.Coverage;

namespace Credfeto.Build.Server.Tools;

// What a job measures: the Cobertura files it reads, where its report goes (null for none: only a run of every project
// or package writes COVERAGE.md), which COVERAGE.md section that report replaces, and optionally the component each
// file's figures are reported as. MeasuredOnly names the one project or package a single run measured, so the job's
// result can say why COVERAGE.md was left alone
[DebuggerDisplay("Files={Files.Count}, ReportPath={ReportPath}, Language={Language.Heading}")]
public sealed record JobCoverage(
    IReadOnlyList<string> Files,
    string? ReportPath,
    CoverageLanguage Language,
    IReadOnlyDictionary<string, string>? Components
)
{
    public string? MeasuredOnly { get; init; }

    // The directory each named file's lines are limited to, for a report that also covers files outside its component
    public IReadOnlyDictionary<string, string>? ComponentDirectories { get; init; }

    // How each named file's lines are split into components by directory, in place of its component and directory
    public IReadOnlyDictionary<string, IReadOnlyList<CoverageRoute>>? ComponentRoutes { get; init; }
}
