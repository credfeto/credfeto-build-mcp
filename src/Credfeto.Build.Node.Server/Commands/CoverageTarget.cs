using System.Collections.Generic;
using System.Diagnostics;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Jobs;

namespace Credfeto.Build.Node.Server.Commands;

// One coverage measurement: the run that measures it, the report its rows are read from, and for a run of an install
// root's script, where that script writes its report (moved to ReportPath once the run ends, before the next run
// overwrites it). A run for one workspace or shared directory alone has its lines limited to Directory; a run that is
// part of measuring everything has its lines split by Routes into a row per workspace and shared directory instead
[DebuggerDisplay("Component={Component}, ReportPath={ReportPath}, Directory={Directory}")]
public sealed record CoverageTarget(string Component, ScriptRun Run, string ReportPath)
{
    public StepFileMove? Move { get; init; }

    public string? Directory { get; init; }

    public IReadOnlyList<CoverageRoute>? Routes { get; init; }

    // The job step's name, when the run's own would not say what it measures
    public string? StepName { get; init; }
}
