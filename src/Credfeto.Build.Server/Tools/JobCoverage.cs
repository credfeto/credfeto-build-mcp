using System.Collections.Generic;
using System.Diagnostics;
using Credfeto.Build.Core.Coverage;

namespace Credfeto.Build.Server.Tools;

// What a job measures: the Cobertura files it reads, where its report goes (null for none), which COVERAGE.md
// section that report replaces, and optionally the component each file's figures are reported as. ReportComponent,
// when set, limits the report to that component's row (a run of one project or package)
[DebuggerDisplay("Files={Files.Count}, ReportPath={ReportPath}, Language={Language.Heading}")]
public sealed record JobCoverage(
    IReadOnlyList<string> Files,
    string? ReportPath,
    CoverageLanguage Language,
    IReadOnlyDictionary<string, string>? Components
)
{
    public string? ReportComponent { get; init; }

    // The directory each named file's lines are limited to, for a report that also covers files outside its component
    public IReadOnlyDictionary<string, string>? ComponentDirectories { get; init; }

    // How each named file's lines are split into components by directory, in place of its component and directory
    public IReadOnlyDictionary<string, IReadOnlyList<CoverageRoute>>? ComponentRoutes { get; init; }

    // Rows a ReportComponent update removes, as the rows it replaces
    public IReadOnlyList<string> RemovedComponents { get; init; } = [];
}
